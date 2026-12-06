using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Tether.CommunicationService.Capabilities;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.Pairing;
using Tether.CommunicationService.Protocol;
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Sessions;
using Tether.CommunicationService.Trust;
using Tether.EventBus;
using Tether.Shared.Events;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.CommunicationService.Transport;

public sealed class TetherSession : IDisposable
{
    private const string ProtocolVersion = "2.0";
    private const string ServerCaps = "FILES,NOTIFICATIONS,MEDIA,TERMINAL,POWER_ELEVATED,INPUT,WINDOWS_ADMIN,APP_MANAGEMENT";

    private const byte PacketTypeInputEvent = 0x05;

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ProofTimeout = TimeSpan.FromSeconds(8);

    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly WindowsIdentity _identity;
    private readonly DeviceManager _deviceManager;
    private readonly SessionManager _sessionManager;
    private readonly PairingManager _pairingManager;
    private readonly PacketRouter _packetRouter;
    private readonly InputForwarder _inputForwarder;

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ReplayGuard _replayGuard = new();
    private SslStream? _tls;
    private Stream? _testStream;
    private X509Certificate2? _clientCertificate;
    private long _lastFrameReceivedTicks;
    private int _initialStateSent;
    private int _connectionPublished;

    internal void SetStreamForTesting(Stream stream) => _testStream = stream;

    public string SessionId { get; } = Guid.NewGuid().ToString("N")[..8];
    public TetherDevice? Device { get; private set; }
    public string? PendingPairingRequestId { get; private set; }
    public bool HasPendingPairingCommit => !string.IsNullOrWhiteSpace(PendingPairingRequestId);

    public bool CommitPendingPairing()
    {
        string? requestId = PendingPairingRequestId;
        if (string.IsNullOrWhiteSpace(requestId) || !_pairingManager.CommitVerifiedPairing(requestId))
            return false;
        PendingPairingRequestId = null;
        if (Device != null) Device = _deviceManager.GetByFingerprint(Device.Fingerprint);
        if (Device?.TrustState != DeviceTrustState.Paired) return false;
        PublishConnected();
        return true;
    }

    private void PublishConnected()
    {
        if (Device == null || Interlocked.Exchange(ref _connectionPublished, 1) != 0) return;
        _deviceManager.MarkConnected(Device.Fingerprint, this);
        _eventBus.Publish(new TetherEvent
        {
            EventType = TetherEventType.PHONE_CONNECTED,
            Source = nameof(TetherSession),
            PayloadJson = JsonSerializer.Serialize(new
            {
                deviceId = Device.DeviceId,
                displayName = Device.DisplayName,
                fingerprint = Device.Fingerprint
            })
        });
        _eventBus.Publish(new TetherEvent
        {
            EventType = TetherEventType.TRUST_RESTORED,
            Source = nameof(TetherSession)
        });
    }

    public void CancelPendingPairing()
    {
        string? requestId = PendingPairingRequestId;
        if (string.IsNullOrWhiteSpace(requestId)) return;
        _pairingManager.CancelVerifiedPairing(requestId);
        PendingPairingRequestId = null;
    }
    public string IpAddress { get; set; } = "";
    public SessionAttestationState Attestation { get; } = new();

    public TetherSession(
        IEventBus eventBus,
        ITetherLogger logger,
        WindowsIdentity identity,
        DeviceManager deviceManager,
        SessionManager sessionManager,
        PairingManager pairingManager,
        PacketRouter packetRouter,
        InputForwarder inputForwarder)
    {
        _eventBus = eventBus;
        _logger = logger;
        _identity = identity;
        _deviceManager = deviceManager;
        _sessionManager = sessionManager;
        _pairingManager = pairingManager;
        _packetRouter = packetRouter;
        _inputForwarder = inputForwarder;
        _lastFrameReceivedTicks = DateTime.UtcNow.Ticks;
    }

    public async Task SendInitialLaptopStateAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _initialStateSent, 1) != 0) return;

        try
        {
            var snapshot = LaptopStateCollector.GetLaptopSnapshot(_logger);
            await WriteJsonFrameSafeAsync(new LaptopStateFrame
            {
                BatteryLevel = snapshot.BatteryLevel,
                BatteryPercent = snapshot.BatteryLevel,
                IsCharging = snapshot.IsCharging,
                LockState = snapshot.LockState,
                WallpaperB64 = snapshot.WallpaperB64,
                WallpaperHash = snapshot.WallpaperHash,
                VolumeLevel = snapshot.VolumeLevel,
                IsMuted = snapshot.IsMuted,
                BrightnessLevel = snapshot.BrightnessLevel,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.Warning($"TetherSession [{SessionId}]: Failed sending initial LAPTOP_STATE frame: {ex.Message}");
        }
    }

    public void RecordPongReceived()
        => Interlocked.Exchange(ref _lastFrameReceivedTicks, DateTime.UtcNow.Ticks);

    public bool TryAcceptRequest(string? requestId, long timestampMs, bool requireTimestamp, out string reason)
        => _replayGuard.TryAccept(requestId, timestampMs, requireTimestamp, out reason);

    private HybridSessionCipher? _hybridCipher;

    public async Task WriteJsonFrameSafeAsync<T>(T payload, CancellationToken ct)
    {
        var stream = (Stream?)_tls ?? _testStream;
        if (stream == null) return;
        await _writeLock.WaitAsync(ct);
        try
        {
            if (_hybridCipher != null)
            {
                var plain = JsonSerializer.SerializeToUtf8Bytes(payload, FrameCodec.JsonOptions);
                var enc = _hybridCipher.EncryptFrame(plain);
                CryptographicOperations.ZeroMemory(plain);
                await FrameCodec.WriteFrameAsync(stream, enc, ct);
            }
            else
            {
                await FrameCodec.WriteJsonFrameAsync(stream, payload, ct);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task WriteRawFrameSafeAsync(byte[] payload, CancellationToken ct)
    {
        var stream = (Stream?)_tls ?? _testStream;
        if (stream == null || payload == null || payload.Length == 0) return;
        await _writeLock.WaitAsync(ct);
        try
        {
            var toSend = _hybridCipher != null ? _hybridCipher.EncryptFrame(payload) : payload;
            await FrameCodec.WriteFrameAsync(stream, toSend, ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SendLaptopStateAsync(LaptopSnapshot snap, CancellationToken ct)
    {
        try
        {
            await WriteJsonFrameSafeAsync(new LaptopStateFrame
            {
                BatteryLevel = snap.BatteryLevel,
                BatteryPercent = snap.BatteryLevel,
                IsCharging = snap.IsCharging,
                LockState = snap.LockState,
                WallpaperB64 = snap.WallpaperB64,
                WallpaperHash = snap.WallpaperHash,
                VolumeLevel = snap.VolumeLevel,
                IsMuted = snap.IsMuted,
                BrightnessLevel = snap.BrightnessLevel,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.Warning($"TetherSession [{SessionId}]: Error pushing LAPTOP_STATE: {ex.Message}");
        }
    }

    public async Task SendRawFrameAsync(byte[] payload, CancellationToken ct)
    {
        try
        {
            await WriteRawFrameSafeAsync(payload, ct);
        }
        catch (Exception ex)
        {
            _logger.Warning($"TetherSession [{SessionId}]: Error pushing raw frame: {ex.Message}");
        }
    }

    public async Task RunAsync(TcpClient client, CancellationToken serviceCt)
    {
        var remote = (client.Client.RemoteEndPoint as System.Net.IPEndPoint)?.Address?.ToString() ?? "unknown";
        IpAddress = remote;
        _logger.Info($"TetherSession [{SessionId}]: TCP connection accepted from {remote}.");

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
                // Self-signed client certificates are expected (device identity is pinned), but the
                // certificate must be well-formed and currently valid. Proof of possession and pin
                // binding are enforced against HANDSHAKE_INIT after the application handshake.
                RemoteCertificateValidationCallback = (sender, certificate, chain, sslPolicyErrors) =>
                {
                    if (certificate is not X509Certificate2 clientCert)
                    {
                        return false;
                    }

                    var now = DateTime.Now;
                    if (now < clientCert.NotBefore.ToLocalTime() || now > clientCert.NotAfter.ToLocalTime())
                    {
                        return false;
                    }

                    _clientCertificate = clientCert;
                    return true;
                },
            };

            if (_identity.Certificate.HasPrivateKey)
            {
                sslOptions.ServerCertificateSelectionCallback = (sender, host) => _identity.Certificate;
                sslOptions.ServerCertificate = null;
            }

            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(serviceCt);
            // Hardware-backed Android Keystore signing can take longer than a software-key handshake.
            // Keep a bounded timeout while allowing StrongBox/TEE client CertificateVerify to finish.
            tlsCts.CancelAfter(TimeSpan.FromSeconds(15));

            await _tls.AuthenticateAsServerAsync(sslOptions, tlsCts.Token);
            _logger.Info($"TetherSession [{SessionId}]: TLS established with {remote} ({_tls.NegotiatedCipherSuite}).");

            bool authenticated = await HandleHandshakeAsync(serviceCt);
            if (!authenticated || Device == null)
            {
                _logger.Warning($"TetherSession [{SessionId}]: Closed without authentication.");
                return;
            }

            _sessionManager.RegisterSession(this);
            // A first-time pairing session is provisional until the phone acknowledges the
            // attested two-phase commit. Do not publish it as connected or trusted beforehand.
            if (Device.TrustState == DeviceTrustState.Paired)
                PublishConnected();

            await CommandAndHeartbeatLoopAsync(serviceCt);
        }
        catch (OperationCanceledException)
        {
            _logger.Info($"TetherSession [{SessionId}]: Handshake timed out.");
        }
        catch (AuthenticationException ex)
        {
            string inner = ex.InnerException != null ? $" ({ex.InnerException.Message})" : "";
            _logger.Warning($"TetherSession [{SessionId}]: TLS failure: {ex.Message}{inner}");
        }
        catch (Exception ex)
        {
            _logger.Warning($"TetherSession [{SessionId}]: Session error: {ex.Message}");
        }
        finally
        {
            // A disconnected provisional pairing must never leave a pending proof eligible
            // for a later, unrelated session to commit.
            CancelPendingPairing();
            _sessionManager.UnregisterSession(this);
            if (Device != null)
            {
                bool becameDisconnected = Volatile.Read(ref _connectionPublished) != 0 &&
                                          _deviceManager.MarkDisconnected(Device.Fingerprint, this);
                if (becameDisconnected)
                {
                    _eventBus.Publish(new TetherEvent
                    {
                        EventType = TetherEventType.PHONE_DISCONNECTED,
                        Source = nameof(TetherSession),
                        PayloadJson = JsonSerializer.Serialize(new { deviceId = Device.DeviceId })
                    });
                }
            }
        }
    }

    private async Task<bool> HandleHandshakeAsync(CancellationToken serviceCt)
    {
        var stream = _tls!;

        using var initCts = CancellationTokenSource.CreateLinkedTokenSource(serviceCt);
        initCts.CancelAfter(HandshakeTimeout);

        var initFrameBytes = await FrameCodec.ReadFrameAsync(stream, initCts.Token);
        if (initFrameBytes is null)
        {
            _logger.Warning($"TetherSession [{SessionId}]: No HANDSHAKE_INIT received.");
            return false;
        }

        HandshakeInit? init;
        try
        {
            init = JsonSerializer.Deserialize<HandshakeInit>(initFrameBytes);
        }
        catch (JsonException ex)
        {
            _logger.Warning($"TetherSession [{SessionId}]: Malformed HANDSHAKE_INIT: {ex.Message}");
            return false;
        }

        if (init == null || !string.Equals(init.Type, "HANDSHAKE_INIT", StringComparison.Ordinal) || string.IsNullOrEmpty(init.PublicKey) ||
            string.IsNullOrWhiteSpace(init.PqcPublicKey) || string.IsNullOrWhiteSpace(init.Nonce))
        {
            _logger.Warning($"TetherSession [{SessionId}]: Rejected HANDSHAKE_INIT (bad type or missing public key).");
            return false;
        }

        if (!string.IsNullOrEmpty(init.DeviceId) && !Regex.IsMatch(init.DeviceId, @"^[a-zA-Z0-9_\-\.:]{1,128}$"))
        {
            _logger.Warning($"TetherSession [{SessionId}]: Rejected HANDSHAKE_INIT (invalid deviceId format).");
            return false;
        }

        string? phoneFingerprint = TrustStore.ComputeFingerprintOrNull(init.PublicKey);
        if (phoneFingerprint == null)
        {
            _logger.Warning($"TetherSession [{SessionId}]: Rejected HANDSHAKE_INIT (invalid public key base64).");
            return false;
        }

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
            _logger.Warning($"TetherSession [{SessionId}]: Rejected invalid PQ identity key or client nonce.");
            return false;
        }

        if (!ValidateClientCertificateBinding(_clientCertificate, init.PublicKey))
        {
            _logger.Warning($"TetherSession [{SessionId}]: Rejected TLS client certificate: missing, expired, or not bound to the advertised device identity.");
            return false;
        }

        string? serverX25519Pub = null;
        string? mlKemCt = null;
        HybridSessionCipher? pendingHybridCipher = null;
        if (string.IsNullOrWhiteSpace(init.HybridX25519Pub) || string.IsNullOrWhiteSpace(init.HybridMlKem1024Pub))
        {
            _logger.Warning($"TetherSession [{SessionId}]: Rejected handshake without mandatory X25519 + ML-KEM-1024 hybrid key establishment.");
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
            _logger.Warning($"TetherSession [{SessionId}]: Hybrid X25519+ML-KEM-1024 encapsulation failed: {ex.GetType().Name}. Handshake rejected.");
            return false;
        }

        try
        {
        var knownDevice = _deviceManager.GetByFingerprint(phoneFingerprint);
        bool isAlreadyPaired = knownDevice != null && knownDevice.TrustState == DeviceTrustState.Paired;

        _logger.Info($"TetherSession [{SessionId}]: Handshake eval -> FP={phoneFingerprint}, " +
                     $"isAlreadyPaired={isAlreadyPaired}, " +
                     $"clientPairingReq={init.IsPairingRequested}");

        // =========================================================================
        // PATH 1: KNOWN PAIRED DEVICE -> Cryptographic Proof-of-Possession Challenge
        // =========================================================================
        // The client-controlled pairing flag must not downgrade an identity already pinned by
        // this host. Explicit re-pairing requires revoking the existing trust record first.
        if (isAlreadyPaired && knownDevice != null)
        {
            if (string.IsNullOrEmpty(knownDevice.PublicKeySpkiBase64) ||
                string.IsNullOrWhiteSpace(knownDevice.PqcPublicKeyBase64) ||
                !string.Equals(knownDevice.PqcPublicKeyBase64, init.PqcPublicKey, StringComparison.Ordinal))
            {
                _logger.Warning($"TetherSession [{SessionId}]: Paired device record for {phoneFingerprint} is missing stored SPKI. Refusing handshake.");
                await WriteJsonFrameSafeAsync(new HandshakeResponse
                {
                    DeviceId = _identity.DeviceId,
                    DeviceName = _identity.DeviceName,
                    PublicKey = _identity.GetPublicKeySpkiBase64(),
                    Status = HandshakeStatus.PairingDenied
                }, serviceCt);
                return false;
            }
            string storedSpki = knownDevice.PublicKeySpkiBase64;

            _logger.Info($"TetherSession [{SessionId}]: Recognized paired phone {phoneFingerprint} ({knownDevice.DisplayName}). Issuing serverNonce challenge.");

            byte[] serverNonce = RandomNumberGenerator.GetBytes(32);
            string serverNonceB64 = Convert.ToBase64String(serverNonce);
            byte[] hostPqcPublicKeyBytes = _identity.GetPqcPublicKeyBytes();
            byte[] pqcTranscript = PqcHandshakeTranscript.Build(
                "reconnect", clientNonce, serverNonce,
                hostPqcPublicKeyBytes, phonePqcPublicKeyBytes,
                _identity.GetPublicKeySpkiDer(), Convert.FromBase64String(init.PublicKey),
                Convert.FromBase64String(serverX25519Pub!), Convert.FromBase64String(mlKemCt!), "");

            using var proofCts = CancellationTokenSource.CreateLinkedTokenSource(serviceCt);
            proofCts.CancelAfter(ProofTimeout);

            var resp = new HandshakeResponse
            {
                DeviceId = _identity.DeviceId,
                DeviceName = _identity.DeviceName,
                PublicKey = _identity.GetPublicKeySpkiBase64(),
                Status = HandshakeStatus.Paired,
                Capabilities = ServerCaps,
                Pqc = pendingHybridCipher != null,
                HybridX25519Pub = serverX25519Pub,
                HybridMlKem1024Ct = mlKemCt,
                PqcPublicKey = Convert.ToBase64String(hostPqcPublicKeyBytes),
                PqcSignature = Convert.ToBase64String(_identity.SignPqc(pqcTranscript)),
                ServerNonce = serverNonceB64
            };
            await WriteJsonFrameSafeAsync(resp, proofCts.Token);

            byte[]? proofBytes;
            try
            {
                proofBytes = await FrameCodec.ReadFrameAsync(stream, proofCts.Token);
            }
            catch (OperationCanceledException)
            {
                _logger.Warning($"TetherSession [{SessionId}]: HANDSHAKE_PROOF timed out after {ProofTimeout.TotalSeconds:0}s. Failing closed.");
                return false;
            }

            if (proofBytes is null || proofBytes.Length == 0)
            {
                _logger.Warning($"TetherSession [{SessionId}]: Empty HANDSHAKE_PROOF received. Failing closed.");
                return false;
            }

            if (!TryVerifyHandshakeProof(proofBytes, storedSpki, serverNonce, init.PublicKey, out string failureReason) ||
                !TryVerifyPqcHandshakeProof(proofBytes, knownDevice.PqcPublicKeyBase64, pqcTranscript, out failureReason))
            {
                _logger.Warning($"TetherSession [{SessionId}]: HANDSHAKE_PROOF verification failed: {failureReason}. Failing closed.");
                return false;
            }

            CryptographicOperations.ZeroMemory(serverNonce);
            CryptographicOperations.ZeroMemory(pqcTranscript);
            CryptographicOperations.ZeroMemory(hostPqcPublicKeyBytes);
            await WriteJsonFrameSafeAsync(new { type = "HANDSHAKE_VERIFIED", status = "OK" }, proofCts.Token);
            _hybridCipher = pendingHybridCipher;
            pendingHybridCipher = null;
            _logger.Info($"TetherSession [{SessionId}]: Proof verified for {knownDevice.DisplayName}. Auto-connect successful!");
            Device = knownDevice;
            return true;
        }

        // =========================================================================
        // PATH 2: NEW / UNPAIRED DEVICE -> Interactive PIN Pairing
        // =========================================================================
        if (init.IsPairingRequested || !isAlreadyPaired)
        {
            _logger.Info($"TetherSession [{SessionId}]: Initial pairing required for {phoneFingerprint}. Invoking PairingManager.");

            var (pending, respPayload, respBytes) = _pairingManager.CreatePairingResponse(
                _identity.DeviceId,
                _identity.DeviceName,
                _identity.GetPublicKeySpkiBase64(),
                ServerCaps,
                init.PublicKey,
                init.DeviceName,
                initFrameBytes,
                init.Capabilities,
                IpAddress,
                init.Pake,
                pqc: pendingHybridCipher != null,
                hybridX25519Pub: serverX25519Pub,
                hybridMlKem1024Ct: mlKemCt,
                phonePqcPublicKeyBase64: init.PqcPublicKey,
                clientNonce: clientNonce);

            if (respPayload.Status == HandshakeStatus.PairingDenied)
            {
                _logger.Warning($"TetherSession [{SessionId}]: Pairing denied for {phoneFingerprint} (PAKE, throttled, or capacity).");
                await WriteRawFrameSafeAsync(respBytes, serviceCt);
                return false;
            }

            using var pairingCts = CancellationTokenSource.CreateLinkedTokenSource(serviceCt);
            pairingCts.CancelAfter(TimeSpan.FromSeconds(PairingManager.ExpirationSeconds));

            await WriteRawFrameSafeAsync(respBytes, pairingCts.Token);
            _logger.Info($"TetherSession [{SessionId}]: Sent HANDSHAKE_RESPONSE (PAIRING_PENDING/{PakeProtocol.Version}) with requestId '{pending.RequestId}'.");

            string currentRequestId = pending.RequestId;
            try
            {
                while (!pairingCts.Token.IsCancellationRequested)
                {
                    using var frameDoc = await FrameCodec.ReadJsonFrameAsync(stream, pairingCts.Token);
                    if (frameDoc == null)
                    {
                        _logger.Warning($"TetherSession [{SessionId}]: No pairing frame received.");
                        return false;
                    }

                    var root = frameDoc.RootElement;
                    string frameType = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() ?? "" : "";
                    string reqId = root.TryGetProperty("requestId", out var reqProp) ? reqProp.GetString() ?? "" : "";

                    if (string.Equals(frameType, "PAIRING_REJECTED", StringComparison.Ordinal))
                    {
                        // A delayed rejection from a previous connection must never cancel
                        // or terminate the current pairing attempt.
                        if (!string.Equals(reqId, currentRequestId, StringComparison.Ordinal))
                        {
                            _logger.Warning($"TetherSession [{SessionId}]: Ignoring stale PAIRING_REJECTED for requestId '{reqId}'; current request is '{currentRequestId}'.");
                            continue;
                        }

                        _pairingManager.CancelRequest(currentRequestId);
                        _logger.Info($"TetherSession [{SessionId}]: Pairing rejected by phone for requestId '{reqId}'.");
                        return false;
                    }

                    if (!string.Equals(reqId, currentRequestId, StringComparison.Ordinal))
                    {
                        _logger.Warning($"TetherSession [{SessionId}]: Rejected pairing frame for unexpected requestId '{reqId}'.");
                        return false;
                    }

                    if (string.Equals(frameType, "PAIRING_PAKE_ROUND1", StringComparison.Ordinal))
                    {
                        if (!root.TryGetProperty("payload", out var r1Element) ||
                            r1Element.ValueKind != JsonValueKind.Object)
                        {
                            _logger.Warning($"TetherSession [{SessionId}]: Malformed PAKE round 1 frame.");
                            return false;
                        }

                        PakeRound1Wire? clientRound1;
                        try
                        {
                            clientRound1 = JsonSerializer.Deserialize<PakeRound1Wire>(r1Element.GetRawText());
                        }
                        catch (JsonException)
                        {
                            clientRound1 = null;
                        }

                        string round1Reason = "";
                        PakeRound2Wire? serverRound2 = null;
                        PakeRound1Wire? retryRound1 = null;
                        int remainingAttempts = 0;
                        if (clientRound1 == null ||
                            !_pairingManager.TryProcessPakeRound1(
                                reqId, clientRound1, out serverRound2, out retryRound1,
                                out remainingAttempts, out round1Reason))
                        {
                            _logger.Warning($"TetherSession [{SessionId}]: PAKE round 1 rejected: {round1Reason}.");

                            if (retryRound1 != null)
                            {
                                await WriteJsonFrameSafeAsync(new
                                {
                                    type = "PAIRING_INVALID_PIN",
                                    requestId = reqId,
                                    remainingAttempts,
                                    message = round1Reason,
                                    pakeRound1 = retryRound1
                                }, pairingCts.Token);
                                continue;
                            }

                            await WriteJsonFrameSafeAsync(new
                            {
                                type = "PAIRING_PAKE_ERROR",
                                requestId = reqId,
                                reason = "Invalid PAKE round 1"
                            }, pairingCts.Token);
                            return false;
                        }

                        await WriteJsonFrameSafeAsync(new
                        {
                            type = "PAIRING_PAKE_ROUND2",
                            requestId = reqId,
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
                            if (root.TryGetProperty("round2", out var r2Element) && r2Element.ValueKind == JsonValueKind.Object)
                                clientRound2 = JsonSerializer.Deserialize<PakeRound2Wire>(r2Element.GetRawText());
                            if (root.TryGetProperty("round3", out var r3Element) && r3Element.ValueKind == JsonValueKind.Object)
                                clientRound3 = JsonSerializer.Deserialize<PakeRound3Wire>(r3Element.GetRawText());
                        }
                        catch (JsonException)
                        {
                            clientRound2 = null;
                            clientRound3 = null;
                        }

                        string signature = root.TryGetProperty("signature", out var sigProp) ? sigProp.GetString() ?? "" : "";
                        string pqcSignature = root.TryGetProperty("pqcSignature", out var pqcSigProp) ? pqcSigProp.GetString() ?? "" : "";

                        if (clientRound2 == null)
                        {
                            _logger.Warning($"TetherSession [{SessionId}]: Malformed PAKE final frame.");
                            return false;
                        }

                        PairingCompletion completion = _pairingManager.CompletePake(reqId, clientRound2, clientRound3, signature, pqcSignature);

                        if (!completion.Success)
                        {
                            if (completion.RetryRound1 != null)
                            {
                                _logger.Warning($"TetherSession [{SessionId}]: {completion.Reason}");
                                await WriteJsonFrameSafeAsync(new
                                {
                                    type = "PAIRING_INVALID_PIN",
                                    requestId = reqId,
                                    remainingAttempts = completion.RemainingAttempts,
                                    message = completion.Reason,
                                    pakeRound1 = completion.RetryRound1
                                }, pairingCts.Token);
                                continue;
                            }

                            _logger.Warning($"TetherSession [{SessionId}]: Pairing failed: {completion.Reason}");
                            _pairingManager.CancelRequest(reqId);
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
                            Close("Pairing proof verification failed");
                            return false;
                        }

                        await WriteJsonFrameSafeAsync(new
                        {
                            type = "PAIRING_COMPLETE",
                            status = "OK",
                            proof = completion.WinProofBase64,
                            pqcSignature = completion.HostPqcSignatureBase64,
                            round3 = completion.ServerRound3,
                            capabilities = ServerCaps
                        }, pairingCts.Token);

                        _hybridCipher = pendingHybridCipher;
                        pendingHybridCipher = null;
                        PendingPairingRequestId = completion.RequestId;
                        // Keep a session-local provisional peer until attestation and the
                        // phone's commit acknowledgement succeed. Do not insert it into
                        // DeviceManager or TrustStore before the final pairing commit.
                        Device = new TetherDevice
                        {
                            DeviceId = phoneFingerprint,
                            DisplayName = init.DeviceName,
                            PublicKeySpkiBase64 = init.PublicKey,
                            PqcPublicKeyBase64 = init.PqcPublicKey,
                            Fingerprint = phoneFingerprint,
                            TrustState = DeviceTrustState.Unpaired,
                            OnlineState = DeviceOnlineState.Connecting,
                            Capabilities = new List<string>()
                        };
                        _logger.Info($"TetherSession [{SessionId}]: PAKE proof verified for '{phoneFingerprint}'; awaiting attestation and final pairing commit.");
                        return true;
                    }

                    _logger.Warning($"TetherSession [{SessionId}]: Unexpected pairing frame type '{frameType}'.");
                    return false;
                }
            }
            finally
            {
                if (Device == null)
                {
                    _pairingManager.CancelRequest(currentRequestId);
                }
            }
            return false;
        }

        // =========================================================================
        // PATH 3: UNKNOWN & NOT REQUESTING PAIRING -> Deny Connection
        // =========================================================================
        _logger.Warning($"TetherSession [{SessionId}]: Unknown phone {phoneFingerprint} did not request pairing. Denying.");
        await WriteJsonFrameSafeAsync(new HandshakeResponse
        {
            DeviceId = _identity.DeviceId,
            DeviceName = _identity.DeviceName,
            PublicKey = _identity.GetPublicKeySpkiBase64(),
            Status = HandshakeStatus.PairingDenied
        }, initCts.Token);

        return false;
            }
        finally
        {
            pendingHybridCipher?.Dispose();
        }
    }

    /// <summary>
    /// Binds the TLS client certificate to the pinned device identity advertised in HANDSHAKE_INIT.
    /// Pinning trusts the key, not a CA chain, so the binding check is what authenticates the peer.
    /// </summary>
    internal static bool ValidateClientCertificateBinding(X509Certificate2? certificate, string expectedSpkiBase64)
        => Tether.Shared.Security.TlsClientCertificateBinding.IsValid(certificate, expectedSpkiBase64);

    private static bool TryVerifyPqcHandshakeProof(byte[] proofBytes, string storedPqcPublicKeyBase64, byte[] transcript, out string failureReason)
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

    private bool TryVerifyHandshakeProof(
        byte[] proofBytes,
        string storedPhoneSpkiBase64,
        byte[] serverNonce,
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
            string rawSnippet = Encoding.UTF8.GetString(proofBytes);
            failureReason = $"Malformed JSON ({ex.Message}). Raw: '{rawSnippet}'";
            return false;
        }

        using (proofDoc)
        {
            var root = proofDoc.RootElement;

            if (!root.TryGetProperty("type", out var typeProp) ||
                !string.Equals(typeProp.GetString(), "HANDSHAKE_PROOF", StringComparison.Ordinal))
            {
                string rawSnippet = Encoding.UTF8.GetString(proofBytes);
                failureReason = $"Missing/invalid 'type'. Raw: '{rawSnippet}'";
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

            if (!string.Equals(presentedPhoneSpkiBase64, storedPhoneSpkiBase64, StringComparison.Ordinal))
            {
                failureReason = "Presented SPKI does not match stored SPKI";
                return false;
            }

            // 1:1 match with TetherPairingManager.kt: buildHandshakeTranscript()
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
        string windowsSpkiBase64,
        string phoneSpkiBase64)
    {
        byte[] winPubKeyBytes = Encoding.UTF8.GetBytes(windowsSpkiBase64);
        byte[] phonePubKeyBytes = Encoding.UTF8.GetBytes(phoneSpkiBase64);

        int totalSize = 4 + serverNonce.Length +
                        4 + clientNonce.Length +
                        4 + winPubKeyBytes.Length +
                        4 + phonePubKeyBytes.Length;

        byte[] result = new byte[totalSize];
        int offset = 0;

        WritePrefixed(result, ref offset, serverNonce);
        WritePrefixed(result, ref offset, clientNonce);
        WritePrefixed(result, ref offset, winPubKeyBytes);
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

    private async Task CommandAndHeartbeatLoopAsync(CancellationToken ct)
    {
        var stream = _tls!;
        Interlocked.Exchange(ref _lastFrameReceivedTicks, DateTime.UtcNow.Ticks);

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var combinedCt = sessionCts.Token;

        _ = Task.Run(async () =>
        {
            while (!combinedCt.IsCancellationRequested)
            {
                try { await Task.Delay(10000, combinedCt); }
                catch (OperationCanceledException) { break; }

                try
                {
                    await WriteJsonFrameSafeAsync(new { type = "PING", timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, combinedCt);
                }
                catch (Exception ex)
                {
                    _logger.Warning($"TetherSession [{SessionId}]: Failed sending PING probe: {ex.Message}. Terminating.");
                    try { sessionCts.Cancel(); } catch { }
                    break;
                }

                long elapsedSeconds = (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastFrameReceivedTicks)) / TimeSpan.TicksPerSecond;
                if (elapsedSeconds > 45)
                {
                    _logger.Warning($"TetherSession [{SessionId}]: Heartbeat timeout ({elapsedSeconds}s). Terminating.");
                    try { sessionCts.Cancel(); } catch { }
                    break;
                }
            }
        }, combinedCt);

        while (!combinedCt.IsCancellationRequested)
        {
            try
            {
                var frameBytes = await FrameCodec.ReadFrameAsync(stream, combinedCt);
                if (frameBytes != null && _hybridCipher != null) frameBytes = _hybridCipher.DecryptFrame(frameBytes);
                if (frameBytes is null)
                {
                    _logger.Info($"TetherSession [{SessionId}]: Socket EOF received. Closing session.");
                    break;
                }

                Interlocked.Exchange(ref _lastFrameReceivedTicks, DateTime.UtcNow.Ticks);

                if (frameBytes.Length >= 1 && frameBytes[0] == PacketTypeInputEvent)
                {
                    if (Device != null && CapabilityManager.HasCapability(Device.Capabilities, "INPUT"))
                    {
                        _inputForwarder.Forward(frameBytes);
                    }
                    else
                    {
                        _logger.Warning($"TetherSession [{SessionId}]: Dropped 0x05 input frame from device '{Device?.DisplayName}' lacking INPUT capability.");
                    }
                    continue;
                }

                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(frameBytes);
                }
                catch (JsonException ex)
                {
                    _logger.Warning($"TetherSession [{SessionId}]: Malformed JSON frame: {ex.Message}");
                    continue;
                }

                using (doc)
                {
                    await _packetRouter.RouteFrameAsync(doc, this, Device!, stream, combinedCt);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.Warning($"TetherSession [{SessionId}]: Socket read error: {ex.Message}");
                break;
            }
        }

        try { sessionCts.Cancel(); } catch { }
    }

    public void Close(string reason)
    {
        _logger.Info($"TetherSession [{SessionId}]: Closing session. Reason: {reason}");
        try { _hybridCipher?.Dispose(); } catch { }
        _hybridCipher = null;
        try { _tls?.Dispose(); } catch { }
        _tls = null;
    }

    public void Dispose() => Close("Dispose called");
}