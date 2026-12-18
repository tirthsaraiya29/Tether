using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.EventBus;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Pairing;
using Tether.LinuxDaemon.Protocol;
using Tether.LinuxDaemon.Sessions;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Events;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.Transport;

public sealed class LinuxSession : IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly IHostIdentity _identity;
    private readonly LinuxDeviceManager _deviceManager;
    private readonly LinuxSessionManager _sessionManager;
    private readonly LinuxPairingManager _pairingManager;
    private readonly LinuxTrustStore _trustStore;
    private readonly Func<ReadOnlyMemory<byte>, LinuxSession, CancellationToken, Task> _rawFrameRouter;
    public string RemoteAddress { get; }

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private SslStream? _tls;
    private Stream? _testStream;
    private X509Certificate2? _clientCertificate;
    private long _lastFrameReceivedTicks;
    private int _disposed;

    public string SessionId { get; } = Guid.NewGuid().ToString("N")[..8];
    public LinuxDevice? Device { get; private set; }
    public string IpAddress { get; set; } = "";
    public SessionAttestationState Attestation { get; } = new();
    public bool HasPendingPairingCommit { get; private set; }
    public string PendingPairingRequestId { get; private set; } = "";
    public TrustedPhoneRecord? PendingPairingRecord { get; private set; }
    private readonly object _disposeLock = new();
    private bool _sessionRegistered;

    public bool CommitPendingPairing()
    {
        if (!HasPendingPairingCommit) return false;
        var record = PendingPairingRecord;
        if (record != null)
        {
            _trustStore.AddOrUpdate(
                deviceId: record.DeviceId,
                displayName: record.DisplayName,
                spkiBase64: record.PublicKeySpkiBase64,
                capabilities: record.Capabilities,
                protocolVersion: record.ProtocolVersion,
                pqcPublicKeyBase64: record.PqcPublicKeyBase64);
            _deviceManager.ReloadFromTrustStore();
            Device = _deviceManager.GetDevice(record.Fingerprint) ?? Device;
        }
        if (Device == null)
        {
            HasPendingPairingCommit = false;
            PendingPairingRequestId = "";
            PendingPairingRecord = null;
            return false;
        }

        HasPendingPairingCommit = false;
        PendingPairingRequestId = "";
        PendingPairingRecord = null;

        if (!_sessionRegistered)
        {
            _sessionRegistered = true;
            _sessionManager.RegisterSession(this);
        }
        _deviceManager.MarkConnected(Device.Fingerprint, SessionId);
        _eventBus.Publish(new TetherEvent
        {
            EventType = TetherEventType.PHONE_CONNECTED,
            Source = nameof(LinuxSession),
            PayloadJson = JsonSerializer.Serialize(new
            {
                deviceId = Device.DeviceId,
                displayName = Device.DisplayName,
                fingerprint = Device.Fingerprint
            })
        });
        return true;
    }

    public void CancelPendingPairing()
    {
        // Never touch persisted trust for an already-paired session: only roll back an
        // in-flight pairing that has not yet been committed.
        if (!HasPendingPairingCommit) return;
        HasPendingPairingCommit = false;
        PendingPairingRequestId = "";
        PendingPairingRecord = null;
        Device = null;
    }

    public LinuxSession(
        IEventBus eventBus,
        ITetherLogger logger,
        IHostIdentity identity,
        LinuxDeviceManager deviceManager,
        LinuxSessionManager sessionManager,
        LinuxPairingManager pairingManager,
        LinuxTrustStore trustStore,
        Func<ReadOnlyMemory<byte>, LinuxSession, CancellationToken, Task> rawFrameRouter,
        string? remoteAddress = null)
    {
        _eventBus = eventBus;
        _logger = logger;
        _identity = identity;
        _deviceManager = deviceManager;
        _sessionManager = sessionManager;
        _pairingManager = pairingManager;
        _trustStore = trustStore;
        _rawFrameRouter = rawFrameRouter;
        RemoteAddress = remoteAddress ?? string.Empty;
        _lastFrameReceivedTicks = DateTime.UtcNow.Ticks;
    }

    public LinuxSession(
        IEventBus eventBus,
        ITetherLogger logger,
        IHostIdentity identity,
        LinuxDeviceManager deviceManager,
        LinuxSessionManager sessionManager,
        LinuxPairingManager pairingManager,
        LinuxTrustStore trustStore,
        Func<JsonDocument, LinuxSession, LinuxDevice, Stream, CancellationToken, Task> legacyRouter,
        string? remoteAddress = null)
        : this(eventBus, logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            async (memory, sess, ct) =>
            {
                if (memory.Length > 0 && memory.Span[0] == (byte)'{' && sess.Device != null)
                {
                    using var doc = JsonDocument.Parse(memory);
                    var st = (Stream?)sess._tls ?? sess._testStream;
                    if (st != null)
                    {
                        await legacyRouter(doc, sess, sess.Device, st, ct);
                    }
                }
            }, remoteAddress)
    {
    }

    public void SetStreamForTesting(Stream stream) => _testStream = stream;
    public void SetDeviceForTesting(LinuxDevice? device) => Device = device;

    public void RecordPongReceived()
        => Interlocked.Exchange(ref _lastFrameReceivedTicks, DateTime.UtcNow.Ticks);

    private volatile HybridSessionCipher? _hybridCipher;

    public async Task WriteJsonFrameSafeAsync<T>(T payload, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var stream = (Stream?)_tls ?? _testStream;
        if (stream == null) return;
        CancellationTokenSource linked;
        try { linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token); }
        catch (ObjectDisposedException) { return; }
        using (linked)
        {
        try
        {
            await _writeLock.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            var cipher = _hybridCipher;
            if (cipher != null)
            {
                var plain = JsonSerializer.SerializeToUtf8Bytes(payload, FrameCodec.JsonOptions);
                try
                {
                    var enc = cipher.EncryptFrame(plain);
                    await FrameCodec.WriteFrameAsync(stream, enc, linked.Token);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            else
            {
                await FrameCodec.WriteJsonFrameAsync(stream, payload, linked.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        finally
        {
            try { _writeLock.Release(); } catch (ObjectDisposedException) { }
        }
        }
    }

    public async Task WriteRawFrameSafeAsync(byte[] payload, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var stream = (Stream?)_tls ?? _testStream;
        if (stream == null || payload == null || payload.Length == 0) return;
        CancellationTokenSource linked;
        try { linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token); }
        catch (ObjectDisposedException) { return; }
        using (linked)
        {
        try
        {
            await _writeLock.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            var cipher = _hybridCipher;
            var toSend = cipher != null ? cipher.EncryptFrame(payload) : payload;
            await FrameCodec.WriteFrameAsync(stream, toSend, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        finally
        {
            try { _writeLock.Release(); } catch (ObjectDisposedException) { }
        }
        }
    }

    public async Task RunAsync(TcpClient client, CancellationToken serviceCt)
    {
        var remote = (client.Client.RemoteEndPoint as System.Net.IPEndPoint)?.Address?.ToString() ?? "unknown";
        IpAddress = remote;
        _logger.Info($"LinuxSession [{SessionId}]: TCP connection accepted from {remote}.");

        try
        {
            var networkStream = client.GetStream();
            _tls = new SslStream(networkStream, leaveInnerStreamOpen: false);

            var sslOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = _identity.Certificate,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                // Self-signed device certificates are expected; the application handshake binds
                // the certificate's SPKI to the pinned identity.
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is not X509Certificate2 clientCert)
                    {
                        return false;
                    }

                    var now = DateTime.UtcNow;
                    if (now < clientCert.NotBefore.ToUniversalTime() || now > clientCert.NotAfter.ToUniversalTime())
                    {
                        return false;
                    }

                    _clientCertificate = clientCert;
                    return true;
                },
            };

            if (_identity.Certificate.HasPrivateKey)
            {
                sslOptions.ServerCertificateSelectionCallback = (_, _) => _identity.Certificate;
                sslOptions.ServerCertificate = null;
            }

            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(serviceCt);
            tlsCts.CancelAfter(TimeSpan.FromSeconds(10));

            await _tls.AuthenticateAsServerAsync(sslOptions, tlsCts.Token);
            _logger.Info($"LinuxSession [{SessionId}]: TLS established with {remote} ({_tls.NegotiatedCipherSuite}).");

            bool authenticated = await HandleHandshakeAsync(serviceCt);
            if (!authenticated || Device == null)
            {
                _logger.Warning($"LinuxSession [{SessionId}]: Closed without authentication.");
                return;
            }

            if (!HasPendingPairingCommit)
            {
                _sessionRegistered = true;
                _sessionManager.RegisterSession(this);
                _deviceManager.MarkConnected(Device.Fingerprint, SessionId);

                _eventBus.Publish(new TetherEvent
                {
                    EventType = TetherEventType.PHONE_CONNECTED,
                    Source = nameof(LinuxSession),
                    PayloadJson = JsonSerializer.Serialize(new
                    {
                        deviceId = Device.DeviceId,
                        displayName = Device.DisplayName,
                        fingerprint = Device.Fingerprint
                    })
                });
            }

            await RunFrameLoopAsync(serviceCt);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxSession [{SessionId}] ended with error: {ex.Message}");
        }
        finally
        {
            // Roll back any incomplete pairing on disconnect (no-op once committed).
            if (HasPendingPairingCommit) CancelPendingPairing();
            _sessionManager.UnregisterSession(SessionId);
            if (Device != null && !_sessionManager.HasActiveSessionForDevice(Device.Fingerprint, SessionId))
            {
                _deviceManager.MarkDisconnected(Device.Fingerprint, SessionId);
                _eventBus.Publish(new TetherEvent
                {
                    EventType = TetherEventType.PHONE_DISCONNECTED,
                    Source = nameof(LinuxSession),
                    PayloadJson = JsonSerializer.Serialize(new
                    {
                        deviceId = Device.DeviceId,
                        displayName = Device.DisplayName,
                        fingerprint = Device.Fingerprint
                    })
                });
            }
        }
    }

    private async Task<bool> HandleHandshakeAsync(CancellationToken ct)
    {
        var stream = (Stream?)_tls ?? _testStream;
        if (stream == null) return false;

        byte[]? initFrameBytes;
        using (var initCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            initCts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                initFrameBytes = await FrameCodec.ReadFrameAsync(stream, initCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _logger.Warning($"LinuxSession [{SessionId}]: Initial HANDSHAKE_INIT timed out after 10s.");
                return false;
            }
        }
        if (initFrameBytes == null) return false;

        HandshakeInit? init;
        try
        {
            init = JsonSerializer.Deserialize<HandshakeInit>(initFrameBytes);
        }
        catch (JsonException)
        {
            return false;
        }

        if (init == null || init.Type != "HANDSHAKE_INIT" || string.IsNullOrEmpty(init.PublicKey) ||
            string.IsNullOrWhiteSpace(init.PqcPublicKey) || string.IsNullOrWhiteSpace(init.Nonce))
            return false;

        byte[] phonePqcPublicKeyBytes;
        byte[] clientNonce;
        try
        {
            phonePqcPublicKeyBytes = Convert.FromBase64String(init.PqcPublicKey);
            clientNonce = Convert.FromBase64String(init.Nonce);
        }
        catch (FormatException) { return false; }
        if (!MlDsa87Signature.IsValidPublicKey(phonePqcPublicKeyBytes) || clientNonce.Length != 32)
        {
            _logger.Warning($"LinuxSession [{SessionId}]: Rejected invalid PQ identity key or client nonce.");
            return false;
        }

        string? phoneFp = LinuxTrustStore.ComputeFingerprintOrNull(init.PublicKey);
        if (phoneFp == null) return false;

        if (!Tether.Shared.Security.TlsClientCertificateBinding.IsValid(_clientCertificate, init.PublicKey))
        {
            _logger.Warning($"LinuxSession [{SessionId}]: Rejected TLS client certificate not bound to the advertised device identity.");
            return false;
        }

        string? serverX25519Pub = null;
        string? mlKemCt = null;
        HybridSessionCipher? pendingHybridCipher = null;
        if (string.IsNullOrWhiteSpace(init.HybridX25519Pub) || string.IsNullOrWhiteSpace(init.HybridMlKem1024Pub))
        {
            _logger.Warning($"LinuxSession [{SessionId}]: Rejected handshake without mandatory X25519 + ML-KEM-1024 hybrid key establishment.");
            return false;
        }
        try
        {
            (serverX25519Pub, mlKemCt, pendingHybridCipher) = HybridKemExchange.ServerEncapsulate(
                init.HybridX25519Pub, init.HybridMlKem1024Pub,
                _identity.GetPublicKeySpkiDer(), Convert.FromBase64String(init.PublicKey));
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxSession [{SessionId}]: Hybrid X25519+ML-KEM-1024 encapsulation failed: {ex.GetType().Name}. Handshake rejected.");
            return false;
        }

        try
        {
        var trusted = _trustStore.FindByFingerprint(phoneFp);
        bool isAlreadyPaired = trusted != null;

        if (isAlreadyPaired && !init.IsPairingRequested)
        {
            if (string.IsNullOrEmpty(trusted!.PublicKeySpkiBase64))
            {
                _logger.Warning($"LinuxSession [{SessionId}]: Paired device record for {phoneFp} missing stored SPKI. Denying.");
                await WriteJsonFrameSafeAsync(new HandshakeResponse
                {
                    DeviceId = _identity.DeviceId,
                    DeviceName = _identity.DeviceName,
                    PublicKey = _identity.GetPublicKeySpkiBase64(),
                    Status = HandshakeStatus.PairingDenied,
                    Capabilities = "",
                    Pqc = false,
                    Os = "linux"
                }, ct);
                return false;
            }

            _logger.Info($"LinuxSession [{SessionId}]: Recognized paired phone {phoneFp} ('{trusted.DisplayName}'). Issuing serverNonce challenge.");

            if (string.IsNullOrWhiteSpace(trusted.PqcPublicKeyBase64) ||
                !string.Equals(trusted.PqcPublicKeyBase64, init.PqcPublicKey, StringComparison.Ordinal))
                return false;
            byte[] serverNonce = RandomNumberGenerator.GetBytes(32);
            string serverNonceB64 = Convert.ToBase64String(serverNonce);
            byte[] hostPqcPublicKeyBytes = _identity.GetPqcPublicKeyBytes();
            byte[] pqcTranscript = PqcHandshakeTranscript.Build(
                "reconnect", clientNonce, serverNonce,
                hostPqcPublicKeyBytes, phonePqcPublicKeyBytes,
                Convert.FromBase64String(_identity.GetPublicKeySpkiBase64()), Convert.FromBase64String(init.PublicKey),
                Convert.FromBase64String(serverX25519Pub!), Convert.FromBase64String(mlKemCt!), "");

            using var proofCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            proofCts.CancelAfter(TimeSpan.FromSeconds(15));

            var resp = new HandshakeResponse
            {
                DeviceId = _identity.DeviceId,
                DeviceName = _identity.DeviceName,
                PublicKey = _identity.GetPublicKeySpkiBase64(),
                Status = HandshakeStatus.Paired,
                Capabilities = TetherCapabilities.FormatCapabilities(trusted.Capabilities),
                Pqc = pendingHybridCipher != null,
                HybridX25519Pub = serverX25519Pub,
                HybridMlKem1024Ct = mlKemCt,
                Os = "linux",
                PqcPublicKey = Convert.ToBase64String(hostPqcPublicKeyBytes),
                PqcSignature = Convert.ToBase64String(_identity.SignPqc(pqcTranscript)),
                ServerNonce = serverNonceB64
            };

            await WriteJsonFrameSafeAsync(resp, proofCts.Token);

            byte[]? proofBytes = null;
            try
            {
                try
                {
                    proofBytes = await FrameCodec.ReadFrameAsync(stream, proofCts.Token);
                }
                catch (OperationCanceledException)
                {
                    _logger.Warning($"LinuxSession [{SessionId}]: Reconnect HANDSHAKE_PROOF timed out after 15s. Failing closed.");
                    return false;
                }

                if (proofBytes == null || proofBytes.Length == 0)
                {
                    _logger.Warning($"LinuxSession [{SessionId}]: Empty HANDSHAKE_PROOF frame received. Failing closed.");
                    return false;
                }

                if (!TryVerifyReconnectProof(proofBytes, trusted.PublicKeySpkiBase64, serverNonce, clientNonce, init.PublicKey, out string failureReason) ||
                    !TryVerifyPqcReconnectProof(proofBytes, trusted.PqcPublicKeyBase64, pqcTranscript, out failureReason))
                {
                    _logger.Warning($"LinuxSession [{SessionId}]: HANDSHAKE_PROOF verification failed: {failureReason}. Failing closed.");
                    return false;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(serverNonce);
                CryptographicOperations.ZeroMemory(pqcTranscript);
                CryptographicOperations.ZeroMemory(hostPqcPublicKeyBytes);
            }
            await WriteJsonFrameSafeAsync(new { type = "HANDSHAKE_VERIFIED", status = "OK" }, proofCts.Token);
            _hybridCipher = pendingHybridCipher;
            pendingHybridCipher = null;
            Device = _deviceManager.GetDevice(phoneFp) ?? LinuxDevice.FromRecord(trusted);
            _logger.Info($"LinuxSession [{SessionId}]: Proof verified for '{Device.DisplayName}'. Reconnect successful!");
            return true;
        }

        // New pairing flow (unpaired device or explicit pairing request).
        // Require the same J-PAKE version as the Android client; never fall back to a
        // transcript that permits offline PIN guessing. Existing paired-device reconnect
        // above remains unchanged.
        _logger.Info($"LinuxSession [{SessionId}]: Starting {PakeProtocol.Version} pairing for {phoneFp} ('{init.DeviceName}').");
        var (pending, pairResp, respBytes) = _pairingManager.CreatePairingResponse(
            _identity.DeviceId,
            _identity.DeviceName,
            _identity.GetPublicKeySpkiBase64(),
            TetherCapabilities.FormatLinuxSupported(),
            init.PublicKey,
            init.DeviceName,
            initFrameBytes,
            init.Pake,
            phoneCapabilities: init.Capabilities,
            source: RemoteAddress,
            pqc: pendingHybridCipher != null,
            hybridX25519Pub: serverX25519Pub,
            hybridMlKem1024Ct: mlKemCt,
            phonePqcPublicKeyBase64: init.PqcPublicKey,
            clientNonce: clientNonce);

        if (pairResp.Status == HandshakeStatus.PairingDenied)
        {
            await WriteJsonFrameSafeAsync(pairResp, ct);
            return false;
        }

        using var pairingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        pairingCts.CancelAfter(TimeSpan.FromSeconds(LinuxPairingManager.ExpirationSeconds));

        await WriteRawFrameSafeAsync(respBytes, pairingCts.Token);
        _logger.Info($"LinuxSession [{SessionId}]: Sent {PakeProtocol.Version} PAIRING_PENDING for requestId '{pending.RequestId}'.");

        string currentRequestId = pending.RequestId;
        try
        {
            while (!pairingCts.Token.IsCancellationRequested)
            {
                using var frameDoc = await FrameCodec.ReadJsonFrameAsync(stream, pairingCts.Token);
                if (frameDoc == null)
                {
                    _logger.Warning($"LinuxSession [{SessionId}]: No PAKE pairing frame received.");
                    return false;
                }

                var root = frameDoc.RootElement;
                string frameType = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() ?? "" : "";
                string requestId = root.TryGetProperty("requestId", out var reqProp) ? reqProp.GetString() ?? "" : "";

                if (string.Equals(frameType, "PAIRING_REJECTED", StringComparison.Ordinal))
                {
                    _pairingManager.CancelRequest(
                        string.Equals(requestId, currentRequestId, StringComparison.Ordinal) ? requestId : currentRequestId);
                    _logger.Info($"LinuxSession [{SessionId}]: Pairing rejected by phone.");
                    return false;
                }

                if (!string.Equals(requestId, currentRequestId, StringComparison.Ordinal))
                {
                    _logger.Warning($"LinuxSession [{SessionId}]: Rejected PAKE frame for unexpected request ID '{requestId}'.");
                    return false;
                }

                if (string.Equals(frameType, "PAIRING_PAKE_ROUND1", StringComparison.Ordinal))
                {
                    if (!root.TryGetProperty("payload", out var round1Element) ||
                        round1Element.ValueKind != JsonValueKind.Object)
                    {
                        _logger.Warning($"LinuxSession [{SessionId}]: Malformed PAKE round 1.");
                        return false;
                    }

                    PakeRound1Wire? clientRound1;
                    try
                    {
                        clientRound1 = JsonSerializer.Deserialize<PakeRound1Wire>(round1Element.GetRawText());
                    }
                    catch (JsonException)
                    {
                        clientRound1 = null;
                    }

                    PakeRound2Wire? serverRound2 = null;
                    PakeRound1Wire? retryRound1 = null;
                    int remainingAttempts = 0;
                    string reason = "";
                    if (clientRound1 == null ||
                        !_pairingManager.TryProcessPakeRound1(
                            requestId, clientRound1, out serverRound2, out retryRound1,
                            out remainingAttempts, out reason))
                    {
                        if (retryRound1 != null)
                        {
                            await WriteJsonFrameSafeAsync(new
                            {
                                type = "PAIRING_INVALID_PIN",
                                requestId,
                                remainingAttempts,
                                message = reason,
                                pakeRound1 = retryRound1
                            }, pairingCts.Token);
                            continue;
                        }

                        _logger.Warning($"LinuxSession [{SessionId}]: PAKE round 1 rejected: {reason}");
                        await WriteJsonFrameSafeAsync(new
                        {
                            type = "PAIRING_PAKE_ERROR",
                            requestId,
                            reason = string.IsNullOrEmpty(reason) ? "Invalid PAKE round 1" : reason
                        }, pairingCts.Token);
                        return false;
                    }

                    await WriteJsonFrameSafeAsync(new
                    {
                        type = "PAIRING_PAKE_ROUND2",
                        requestId,
                        payload = serverRound2
                    }, pairingCts.Token);
                    continue;
                }

                if (string.Equals(frameType, "PAIRING_PAKE_FINAL", StringComparison.Ordinal))
                {
                    PakeRound2Wire? clientRound2 = null;
                    PakeRound3Wire? clientRound3 = null;
                    try
                    {
                        if (root.TryGetProperty("round2", out var round2Element) &&
                            round2Element.ValueKind == JsonValueKind.Object)
                            clientRound2 = JsonSerializer.Deserialize<PakeRound2Wire>(round2Element.GetRawText());

                        if (root.TryGetProperty("round3", out var round3Element) &&
                            round3Element.ValueKind == JsonValueKind.Object)
                            clientRound3 = JsonSerializer.Deserialize<PakeRound3Wire>(round3Element.GetRawText());
                    }
                    catch (JsonException)
                    {
                        clientRound2 = null;
                        clientRound3 = null;
                    }

                    string phoneSignature = root.TryGetProperty("signature", out var sigProp)
                        ? sigProp.GetString() ?? ""
                        : "";
                    string phonePqcSignature = root.TryGetProperty("pqcSignature", out var pqcSigProp)
                        ? pqcSigProp.GetString() ?? ""
                        : "";

                    if (clientRound2 == null)
                    {
                        _logger.Warning($"LinuxSession [{SessionId}]: Malformed PAKE final frame.");
                        return false;
                    }

                    LinuxPairingCompletion completion = await _pairingManager.CompletePakeAsync(
                        requestId, clientRound2, clientRound3, phoneSignature, phonePqcSignature, pairingCts.Token);

                    if (!completion.Success)
                    {
                        if (completion.RetryRound1 != null)
                        {
                            await WriteJsonFrameSafeAsync(new
                            {
                                type = "PAIRING_INVALID_PIN",
                                requestId,
                                remainingAttempts = completion.RemainingAttempts,
                                message = completion.Reason,
                                pakeRound1 = completion.RetryRound1
                            }, pairingCts.Token);
                            continue;
                        }

                        _logger.Warning($"LinuxSession [{SessionId}]: PAKE pairing failed: {completion.Reason}");
                        _pairingManager.CancelRequest(requestId);
                        try
                        {
                            await WriteJsonFrameSafeAsync(new
                            {
                                type = "PAIRING_COMPLETE",
                                status = "DENIED",
                                reason = completion.Reason
                            }, pairingCts.Token);
                        }
                        catch { }
                        return false;
                    }

                    var pendingRecord = completion.PendingRecord;
                    var grantedDevice = _deviceManager.GetDevice(phoneFp) ??
                                        (pendingRecord != null
                                            ? null
                                            : _trustStore.FindByFingerprint(phoneFp) is { } existingRecord
                                                ? LinuxDevice.FromRecord(existingRecord)
                                                : null);
                    string grantedCapabilities = TetherCapabilities.FormatCapabilities(
                        pendingRecord != null
                            ? pendingRecord.Capabilities
                            : grantedDevice?.Capabilities ?? new List<string>());

                    await WriteJsonFrameSafeAsync(new
                    {
                        type = "PAIRING_COMPLETE",
                        status = "OK",
                        proof = completion.HostProofBase64,
                        pqcSignature = completion.HostPqcSignatureBase64,
                        round3 = completion.ServerRound3,
                        capabilities = grantedCapabilities,
                        capabilityVersion = TetherCapabilities.ModelVersion,
                        consentStatus = completion.ConsentStatus,
                        consentReason = completion.ConsentReason,
                        os = "linux"
                    }, pairingCts.Token);

                    _hybridCipher = pendingHybridCipher;
                    pendingHybridCipher = null;
                    HasPendingPairingCommit = true;
                    PendingPairingRequestId = requestId;
                    PendingPairingRecord = completion.PendingRecord;
                    Device = pendingRecord != null
                        ? LinuxDevice.FromRecord(pendingRecord)
                        : grantedDevice;
                    _logger.Info($"LinuxSession [{SessionId}]: PAKE pairing completed for '{phoneFp}'; awaiting attestation & PAIRING_COMMIT_ACK.");
                    return true;
                }

                _logger.Warning($"LinuxSession [{SessionId}]: Unexpected pairing frame type '{frameType}'.");
                return false;
            }
        }
        finally
        {
            if (Device == null)
                _pairingManager.CancelRequest(currentRequestId);
        }

        return false;
            }
        finally
        {
            pendingHybridCipher?.Dispose();
        }
    }

    private static bool TryVerifyPqcReconnectProof(byte[] proofBytes, string storedPqcPublicKeyBase64, byte[] transcript, out string failureReason)
    {
        failureReason = "";
        try
        {
            using var document = JsonDocument.Parse(proofBytes);
            if (!document.RootElement.TryGetProperty("pqcSignature", out var signatureElement))
            {
                failureReason = "Missing ML-DSA-87 proof";
                return false;
            }
            byte[] publicKey = Convert.FromBase64String(storedPqcPublicKeyBase64);
            byte[] signature = Convert.FromBase64String(signatureElement.GetString() ?? "");
            try
            {
                if (!MlDsa87Signature.Verify(publicKey, transcript, signature))
                {
                    failureReason = "ML-DSA-87 proof verification failed";
                    return false;
                }
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(publicKey);
                CryptographicOperations.ZeroMemory(signature);
            }
        }
        catch
        {
            failureReason = "Malformed ML-DSA-87 proof";
            return false;
        }
    }

    private bool TryVerifyReconnectProof(
        byte[] proofBytes,
        string storedPhoneSpkiBase64,
        byte[] serverNonce,
        byte[] expectedClientNonce,
        string presentedPhoneSpkiBase64,
        out string failureReason)
    {
        failureReason = "";
        JsonDocument proofDoc;
        try
        {
            proofDoc = JsonDocument.Parse(proofBytes);
        }
        catch (JsonException ex)
        {
            failureReason = $"Malformed JSON ({ex.Message})";
            return false;
        }

        using (proofDoc)
        {
            var root = proofDoc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp) ||
                !string.Equals(typeProp.GetString(), "HANDSHAKE_PROOF", StringComparison.Ordinal))
            {
                failureReason = "Missing or invalid 'type'";
                return false;
            }

            if (!root.TryGetProperty("signature", out var sigProp) ||
                !root.TryGetProperty("clientNonce", out var cNonceProp))
            {
                failureReason = "Missing 'signature' or 'clientNonce'";
                return false;
            }

            string? sigStr = sigProp.GetString();
            string? nonceStr = cNonceProp.GetString();
            if (string.IsNullOrEmpty(sigStr) || string.IsNullOrEmpty(nonceStr))
            {
                failureReason = "'signature' or 'clientNonce' is empty";
                return false;
            }

            byte[] signature;
            byte[] clientNonce;
            try
            {
                signature = Convert.FromBase64String(sigStr);
                clientNonce = Convert.FromBase64String(nonceStr);
            }
            catch (FormatException)
            {
                failureReason = "Invalid base64 in signature/clientNonce";
                return false;
            }

            if (signature.Length == 0 || clientNonce.Length == 0)
            {
                failureReason = "Empty signature or clientNonce bytes";
                return false;
            }

            if (!CryptographicOperations.FixedTimeEquals(clientNonce, expectedClientNonce))
            {
                failureReason = "clientNonce does not match the handshake nonce";
                return false;
            }

            if (!string.Equals(presentedPhoneSpkiBase64, storedPhoneSpkiBase64, StringComparison.Ordinal))
            {
                failureReason = "Presented SPKI does not match stored SPKI";
                return false;
            }

            byte[] transcript = BuildHandshakeTranscript(
                serverNonce,
                clientNonce,
                _identity.GetPublicKeySpkiBase64(),
                presentedPhoneSpkiBase64);

            if (!VerifyEcdsaSignature(storedPhoneSpkiBase64, transcript, signature))
            {
                failureReason = "ECDSA signature verification failed";
                return false;
            }

            return true;
        }
    }

    private static byte[] BuildHandshakeTranscript(
        byte[] serverNonce,
        byte[] clientNonce,
        string hostSpkiBase64,
        string phoneSpkiBase64)
    {
        byte[] hostPubKeyBytes = Encoding.UTF8.GetBytes(hostSpkiBase64);
        byte[] phonePubKeyBytes = Encoding.UTF8.GetBytes(phoneSpkiBase64);

        int totalSize = 4 + serverNonce.Length +
                        4 + clientNonce.Length +
                        4 + hostPubKeyBytes.Length +
                        4 + phonePubKeyBytes.Length;

        byte[] result = new byte[totalSize];
        int offset = 0;

        WritePrefixed(result, ref offset, serverNonce);
        WritePrefixed(result, ref offset, clientNonce);
        WritePrefixed(result, ref offset, hostPubKeyBytes);
        WritePrefixed(result, ref offset, phonePubKeyBytes);

        return result;
    }

    private static void WritePrefixed(byte[] dest, ref int offset, byte[] data)
    {
        BinaryPrimitives.WriteInt32BigEndian(dest.AsSpan(offset, 4), data.Length);
        offset += 4;
        Buffer.BlockCopy(data, 0, dest, offset, data.Length);
        offset += data.Length;
    }

    private static bool VerifyEcdsaSignature(string phoneSpkiBase64, byte[] data, byte[] signature)
    {
        try
        {
            byte[] spki = Convert.FromBase64String(phoneSpkiBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            return ecdsa.VerifyData(
                data,
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch
        {
            return false;
        }
    }

    private async Task RunFrameLoopAsync(CancellationToken ct)
    {
        var stream = (Stream?)_tls ?? _testStream;
        if (stream == null || Device == null) return;

        while (!ct.IsCancellationRequested)
        {
            using var frameCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            frameCts.CancelAfter(TimeSpan.FromSeconds(60));

            byte[]? frame;
            try
            {
                frame = await FrameCodec.ReadFrameAsync(stream, frameCts.Token);
                if (frame != null && _hybridCipher != null) frame = _hybridCipher.DecryptFrame(frame);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                double idleSeconds = TimeSpan.FromTicks(
                    DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastFrameReceivedTicks)).TotalSeconds;
                if (idleSeconds > 150)
                {
                    _logger.Warning($"LinuxSession [{SessionId}]: Connection idle/unresponsive for {idleSeconds:F0}s; closing stale session.");
                    break;
                }
                // Idle timeout, send ping
                await WriteJsonFrameSafeAsync(new { type = "PING", timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, ct);
                continue;
            }

            if (frame == null || frame.Length == 0) break;

            Interlocked.Exchange(ref _lastFrameReceivedTicks, DateTime.UtcNow.Ticks);
            await _rawFrameRouter(frame, this, ct);
        }
    }

    /// <summary>Terminates this transport; used when a newer authenticated session replaces it.</summary>
    public void Abort(string reason)
    {
        _logger.Info($"LinuxSession [{SessionId}]: aborting transport ({reason}).");
        lock (_disposeLock)
        {
            if (Interlocked.CompareExchange(ref _disposed, 1, 0) == 0)
            {
                try { _disposeCts.Cancel(); } catch { }
                var cipher = _hybridCipher;
                _hybridCipher = null;
                try { cipher?.Dispose(); } catch { }
                try { _tls?.Close(); } catch { }
                try { _tls?.Dispose(); } catch { }
            }
        }
    }

    public void Dispose()
    {
        lock (_disposeLock)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _disposeCts.Cancel(); } catch { }
            var cipher = _hybridCipher;
            _hybridCipher = null;
            try { cipher?.Dispose(); } catch { }
            try { _tls?.Dispose(); } catch { }
            try { _disposeCts.Dispose(); } catch { }
        }
    }
}
