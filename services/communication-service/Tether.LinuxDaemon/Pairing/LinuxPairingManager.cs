using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;
using Tether.EventBus;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Protocol;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Events;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.Pairing;

public sealed class PendingLinuxPairing
{
    public string RequestId { get; init; } = "";
    public string PhoneFingerprint { get; init; } = "";
    public string PhoneSpkiBase64 { get; init; } = "";
    public string PhonePqcPublicKeyBase64 { get; init; } = "";
    public byte[] PhonePqcPublicKeyBytes { get; init; } = Array.Empty<byte>();
    public string[] RequestedCapabilities { get; init; } = Array.Empty<string>();
    public string Source { get; init; } = "";
    public byte[] PhoneSpkiDer { get; init; } = Array.Empty<byte>();
    public string DisplayName { get; init; } = "";
    public string Pin { get; init; } = "";
    public byte[] TranscriptHash { get; init; } = Array.Empty<byte>();
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public int FailedAttempts { get; set; }
    public bool ConsentInProgress { get; set; }
    public object Gate { get; } = new();
    public string HostParticipantId { get; init; } = "";
    public string PhoneParticipantId { get; init; } = "";
    public JPakeParticipant? Pake { get; set; }
    public JPakeRound1Payload? ServerRound1 { get; set; }
    public JPakeRound2Payload? ServerRound2 { get; set; }
}

public sealed record LinuxPairingCompletion(
    bool Success,
    string Reason,
    int RemainingAttempts,
    string HostProofBase64,
    PakeRound3Wire? ServerRound3,
    PakeRound1Wire? RetryRound1,
    string HostPqcSignatureBase64 = "",
    string ConsentStatus = "NONE",
    string ConsentReason = "",
    TrustedPhoneRecord? PendingRecord = null);

public sealed class LinuxPairingManager
{
    [DllImport("libc", SetLastError = true, EntryPoint = "chown")]
    private static extern int Chown(string pathname, uint owner, uint group);
    public const int MaxFailedAttempts = 3;
    public const int ExpirationSeconds = 120;
    public const int MaxPendingPerPhone = 2;
    public const int MaxPendingPerSource = 2;
    public const int MaxPendingGlobal = 32;
    public const int MaxFailuresPerSource = 10;
    public const int MaxTrackedFailureSources = 1024;
    public static readonly TimeSpan SourceFailureWindow = TimeSpan.FromMinutes(10);

    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly IHostIdentity _identity;
    private readonly LinuxDeviceManager _deviceManager;
    private readonly LinuxTrustStore _trustStore;
    private readonly ConcurrentDictionary<string, PendingLinuxPairing> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _pendingCreationGate = new();
    private readonly PairingThrottleStore _throttleStore;
    internal Func<LinuxSessionInfo>? SessionInfoProviderForTesting { get; set; }
    internal Func<string, IReadOnlyList<string>, LinuxSessionInfo, CancellationToken, Task<(IReadOnlyList<string> Approved, string Status, string Reason)>>? ConsentPromptHandlerForTesting { get; set; }

    public LinuxPairingManager(
        IEventBus eventBus,
        ITetherLogger logger,
        IHostIdentity identity,
        LinuxDeviceManager deviceManager,
        LinuxTrustStore trustStore,
        string? throttleStatePath = null)
    {
        _eventBus = eventBus;
        _logger = logger;
        _identity = identity;
        _deviceManager = deviceManager;
        _trustStore = trustStore;
        _throttleStore = new PairingThrottleStore(throttleStatePath ?? GetDefaultThrottlePath(trustStore));
    }

    private static string? GetDefaultThrottlePath(LinuxTrustStore trustStore)
    {
        try
        {
            return string.IsNullOrWhiteSpace(trustStore.DataDir)
                ? null
                : Path.Combine(trustStore.DataDir, "pairing_throttle.json");
        }
        catch { return null; }
    }

    public (PendingLinuxPairing pending, HandshakeResponse response, byte[] responseBytes) CreatePairingResponse(
        string hostDeviceId,
        string hostDeviceName,
        string hostSpkiBase64,
        string hostCapabilities,
        string phoneSpkiBase64,
        string phoneDisplayName,
        byte[] initBytes,
        string pakeVersion,
        string phoneCapabilities = "",
        string source = "",
        bool pqc = false,
        string? hybridX25519Pub = null,
        string? hybridMlKem1024Ct = null,
        string phonePqcPublicKeyBase64 = "",
        byte[]? clientNonce = null,
        byte[]? serverNonce = null)
    {
        // Capacity checks and insertion must be atomic across concurrent handshake requests.
        string sourceKey = NormalizeSource(source);
        if (IsSourceThrottled(sourceKey))
        {
            _logger.Warning($"LinuxPairingManager: Pairing source '{sourceKey}' is temporarily throttled.");
            return DeniedResponse(hostDeviceId, hostDeviceName, hostSpkiBase64, hostCapabilities,
                "Too many failed pairing attempts. Try again later.");
        }

        lock (_pendingCreationGate)
        {
        CleanupExpired();

        if (!string.Equals(pakeVersion, PakeProtocol.Version, StringComparison.Ordinal))
        {
            _logger.Warning($"LinuxPairingManager: Refusing insecure pairing downgrade (client PAKE='{pakeVersion}').");
            var denied = new HandshakeResponse
            {
                DeviceId = hostDeviceId,
                DeviceName = hostDeviceName,
                PublicKey = hostSpkiBase64,
                Status = HandshakeStatus.PairingDenied,
                Capabilities = hostCapabilities,
                Pqc = false,
                Os = "linux",
                Reason = $"This Linux host requires secure {PakeProtocol.Version} pairing. Update the Tether Android app and try again."
            };
            return (new PendingLinuxPairing(), denied, JsonSerializer.SerializeToUtf8Bytes(denied));
        }

        byte[] phoneSpkiDer = Convert.FromBase64String(phoneSpkiBase64);
        byte[] phonePqcPublicKeyBytes;
        try
        {
            phonePqcPublicKeyBytes = Convert.FromBase64String(phonePqcPublicKeyBase64);
        }
        catch (FormatException)
        {
            throw new CryptographicException("Pairing requires a valid ML-DSA-87 identity and hybrid KEM transcript.");
        }
        if (!MlDsa87Signature.IsValidPublicKey(phonePqcPublicKeyBytes) ||
            clientNonce is not { Length: 32 } ||
            string.IsNullOrWhiteSpace(hybridX25519Pub) || string.IsNullOrWhiteSpace(hybridMlKem1024Ct))
            throw new CryptographicException("Pairing requires a valid ML-DSA-87 identity and hybrid KEM transcript.");
        serverNonce ??= RandomNumberGenerator.GetBytes(32);
        if (serverNonce.Length != 32) throw new CryptographicException("Invalid server nonce length.");
        string phoneFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpkiBase64)
            ?? throw new ArgumentException("Invalid phone public key base64.", nameof(phoneSpkiBase64));

        int existingFromSamePhone = _pending.Values.Count(p =>
            string.Equals(p.PhoneFingerprint, phoneFingerprint, StringComparison.OrdinalIgnoreCase));
        int existingFromSource = string.IsNullOrEmpty(sourceKey) ? 0 : _pending.Values.Count(p =>
            string.Equals(p.Source, sourceKey, StringComparison.OrdinalIgnoreCase));
        if (existingFromSamePhone >= MaxPendingPerPhone ||
            (!string.IsNullOrEmpty(sourceKey) && existingFromSource >= MaxPendingPerSource) ||
            _pending.Count >= MaxPendingGlobal)
        {
            _logger.Warning($"LinuxPairingManager: Pending pairing limit reached; rejecting '{phoneDisplayName}'.");
            return DeniedResponse(hostDeviceId, hostDeviceName, hostSpkiBase64, hostCapabilities,
                "Too many pending pairing requests. Try again shortly.");
        }

        string requestId = Guid.NewGuid().ToString("N");
        string pin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
        string hostFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(hostSpkiBase64)
            ?? throw new ArgumentException("Invalid host public key base64.", nameof(hostSpkiBase64));
        string hostParticipantId = PakeProtocol.ServerParticipantId(hostFingerprint);
        string phoneParticipantId = PakeProtocol.PhoneParticipantId(phoneFingerprint);
        JPakeParticipant pake = PakeProtocol.CreateParticipant(hostParticipantId, pin);
        JPakeRound1Payload serverRound1 = pake.CreateRound1PayloadToSend();

        var response = new HandshakeResponse
        {
            DeviceId = hostDeviceId,
            DeviceName = hostDeviceName,
            PublicKey = hostSpkiBase64,
            Status = HandshakeStatus.PairingPending,
            Capabilities = hostCapabilities,
            Os = "linux",
            RequestId = requestId,
            Commitment = "",
            PairingProtocol = PakeProtocol.Version,
            Pqc = pqc,
            HybridX25519Pub = hybridX25519Pub,
            HybridMlKem1024Ct = hybridMlKem1024Ct,
            PqcPublicKey = Convert.ToBase64String(_identity.GetPqcPublicKeyBytes()),
            ServerNonce = Convert.ToBase64String(serverNonce),
            PakeRound1 = PakeProtocol.ToWire(serverRound1)
        };

        byte[] pqcTranscript = PqcHandshakeTranscript.Build(
            "pairing", clientNonce!, serverNonce,
            _identity.GetPqcPublicKeyBytes(), phonePqcPublicKeyBytes,
            Convert.FromBase64String(hostSpkiBase64), phoneSpkiDer,
            Convert.FromBase64String(hybridX25519Pub!), Convert.FromBase64String(hybridMlKem1024Ct!),
            requestId);
        byte[] hostPqcSignature = _identity.SignPqc(pqcTranscript);
        response = response with { PqcSignature = Convert.ToBase64String(hostPqcSignature) };
        CryptographicOperations.ZeroMemory(pqcTranscript);
        CryptographicOperations.ZeroMemory(hostPqcSignature);
        CryptographicOperations.ZeroMemory(serverNonce);
        byte[] responseBytes = JsonSerializer.SerializeToUtf8Bytes(response);
        byte[] transcriptHash;
        using (var sha = SHA512.Create())
        {
            byte[] combined = new byte[initBytes.Length + responseBytes.Length];
            Buffer.BlockCopy(initBytes, 0, combined, 0, initBytes.Length);
            Buffer.BlockCopy(responseBytes, 0, combined, initBytes.Length, responseBytes.Length);
            transcriptHash = sha.ComputeHash(combined);
        }

        var pending = new PendingLinuxPairing
        {
            RequestId = requestId,
            PhoneFingerprint = phoneFingerprint,
            PhoneSpkiBase64 = phoneSpkiBase64,
            PhonePqcPublicKeyBase64 = phonePqcPublicKeyBase64,
            PhonePqcPublicKeyBytes = (byte[])phonePqcPublicKeyBytes.Clone(),
            Source = sourceKey,
            RequestedCapabilities = ParseRequestedSensitiveCapabilities(phoneCapabilities).ToArray(),
            PhoneSpkiDer = phoneSpkiDer,
            DisplayName = phoneDisplayName,
            Pin = pin,
            TranscriptHash = transcriptHash,
            CreatedUtc = DateTime.UtcNow,
            FailedAttempts = 0,
            HostParticipantId = hostParticipantId,
            PhoneParticipantId = phoneParticipantId,
            Pake = pake,
            ServerRound1 = serverRound1
        };

        if (!_pending.TryAdd(requestId, pending))
            return DeniedResponse(hostDeviceId, hostDeviceName, hostSpkiBase64, hostCapabilities,
                "Unable to reserve a pairing request. Try again.");
        _logger.Info($"LinuxPairingManager: Generated secure {PakeProtocol.Version} pairing request {requestId} for '{phoneDisplayName}' ({phoneFingerprint}).");

        _eventBus.Publish(new TetherEvent
        {
            EventType = TetherEventType.PAIRING_REQUESTED,
            Source = nameof(LinuxPairingManager),
            PayloadJson = JsonSerializer.Serialize(new
            {
                requestId,
                phoneFingerprint,
                displayName = phoneDisplayName,
                timestampUtcTicks = DateTime.UtcNow.Ticks
            })
        });

        ShowSecurePairingPrompt(phoneDisplayName, pin);
        return (pending, response, responseBytes);
        }
    }

    public IReadOnlyCollection<PendingLinuxPairing> GetPendingRequests()
    {
        var now = DateTime.UtcNow;
        return _pending.Values
            .Where(p => (now - p.CreatedUtc).TotalSeconds <= ExpirationSeconds)
            .ToArray();
    }

    public bool TryProcessPakeRound1(
        string requestId,
        PakeRound1Wire clientRound1,
        out PakeRound2Wire? serverRound2,
        out PakeRound1Wire? retryRound1,
        out int remainingAttempts,
        out string reason)
    {
        serverRound2 = null;
        retryRound1 = null;
        remainingAttempts = 0;
        reason = "";

        if (string.IsNullOrWhiteSpace(requestId) || clientRound1 == null)
        {
            reason = "Missing PAKE round 1";
            return false;
        }

        if (!_pending.TryGetValue(requestId, out var pending))
        {
            reason = "Unknown or expired pairing request ID";
            return false;
        }

        lock (pending.Gate)
        {
            if (IsExpired(pending))
            {
                RemovePending(requestId);
                reason = "Pairing request expired";
                return false;
            }

            if (pending.ConsentInProgress)
            {
                reason = "Pairing consent is already in progress";
                return false;
            }

            if (pending.Pake == null || pending.ServerRound1 == null)
            {
                reason = "Pairing PAKE state is unavailable";
                return false;
            }

            if (!string.Equals(clientRound1.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal))
            {
                RecordSourceFailure(pending.Source);
                reason = "PAKE participant identity mismatch";
                return false;
            }

            try
            {
                pending.Pake.ValidateRound1PayloadReceived(PakeProtocol.FromWire(clientRound1));
                JPakeRound2Payload round2 = pending.Pake.CreateRound2PayloadToSend();
                pending.ServerRound2 = round2;
                serverRound2 = PakeProtocol.ToWire(round2);
                return true;
            }
            catch (Exception ex)
            {
                LinuxPairingCompletion failed = WrongPinOrInvalidExchange(pending, requestId);
                retryRound1 = failed.RetryRound1;
                remainingAttempts = failed.RemainingAttempts;
                reason = failed.Reason;
                _logger.Warning($"LinuxPairingManager: PAKE round 1 rejected for '{requestId}': {ex.Message}");
                return false;
            }
        }
    }

    public LinuxPairingCompletion CompletePake(
        string requestId,
        PakeRound2Wire clientRound2,
        PakeRound3Wire? clientRound3,
        string phoneSignatureBase64,
        string phonePqcSignatureBase64) =>
        CompletePakeAsync(requestId, clientRound2, clientRound3, phoneSignatureBase64, phonePqcSignatureBase64, CancellationToken.None)
            .GetAwaiter().GetResult();

    public async Task<LinuxPairingCompletion> CompletePakeAsync(
        string requestId,
        PakeRound2Wire clientRound2,
        PakeRound3Wire? clientRound3,
        string phoneSignatureBase64,
        string phonePqcSignatureBase64,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(requestId) || clientRound2 == null)
            return Failure("Missing PAKE completion material", 0);

        if (!_pending.TryGetValue(requestId, out var pending))
            return Failure("Unknown or expired pairing request ID", 0);

        byte[] authKey;
        JPakeRound3Payload serverRound3;

        lock (pending.Gate)
        {
            if (IsExpired(pending))
            {
                RemovePending(requestId);
                return Failure("Pairing request expired", 0);
            }

            if (pending.ConsentInProgress)
                return Failure("Pairing consent is already in progress for this request", 0);

            if (pending.Pake == null || pending.ServerRound2 == null)
                return Failure("Pairing PAKE state is unavailable", Remaining(pending));

            if (!string.Equals(clientRound2.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal) ||
                (clientRound3 != null &&
                 !string.Equals(clientRound3.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal)))
            {
                RecordSourceFailure(pending.Source);
                return Failure("PAKE participant identity mismatch", Remaining(pending));
            }

            try
            {
                pending.Pake.ValidateRound2PayloadReceived(PakeProtocol.FromWire(clientRound2));
            }
            catch
            {
                return WrongPinOrInvalidExchange(pending, requestId);
            }

            if (clientRound3 == null)
            {
                RecordSourceFailure(pending.Source);
                return Failure("Missing PAKE key confirmation", Remaining(pending));
            }

            BigInteger keyingMaterial;
            try
            {
                keyingMaterial = pending.Pake.CalculateKeyingMaterial();
                serverRound3 = pending.Pake.CreateRound3PayloadToSend(keyingMaterial);
                pending.Pake.ValidateRound3PayloadReceived(PakeProtocol.FromWire(clientRound3), keyingMaterial);
            }
            catch
            {
                return WrongPinOrInvalidExchange(pending, requestId);
            }

            authKey = PakeProtocol.DeriveAuthKey(
                keyingMaterial,
                pending.TranscriptHash,
                requestId,
                _identity.GetPublicKeySpkiDer(),
                pending.PhoneSpkiDer);

            if (string.IsNullOrWhiteSpace(phoneSignatureBase64) || phoneSignatureBase64.Length > 1024)
            {
                CryptographicOperations.ZeroMemory(authKey);
                RecordSourceFailure(pending.Source);
                return Failure("Phone pairing signature exceeds protocol limits", Remaining(pending));
            }

            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(phoneSignatureBase64);
            }
            catch (FormatException)
            {
                CryptographicOperations.ZeroMemory(authKey);
                RecordSourceFailure(pending.Source);
                return Failure("Malformed phone pairing signature", Remaining(pending));
            }

            if (!VerifyPhoneSignature(pending.PhoneSpkiBase64, authKey, signature))
            {
                CryptographicOperations.ZeroMemory(authKey);
                RecordSourceFailure(pending.Source);
                RemovePending(requestId);
                return Failure("Phone identity signature verification failed", 0);
            }

            if (string.IsNullOrWhiteSpace(phonePqcSignatureBase64) || phonePqcSignatureBase64.Length > 8192)
            {
                CryptographicOperations.ZeroMemory(authKey);
                RecordSourceFailure(pending.Source);
                return Failure("Malformed or oversized phone ML-DSA-87 signature", Remaining(pending));
            }
            byte[] pqcSignature;
            try { pqcSignature = Convert.FromBase64String(phonePqcSignatureBase64); }
            catch (FormatException)
            {
                CryptographicOperations.ZeroMemory(authKey);
                RecordSourceFailure(pending.Source);
                return Failure("Malformed phone ML-DSA-87 signature", Remaining(pending));
            }
            if (!MlDsa87Signature.Verify(pending.PhonePqcPublicKeyBytes, authKey, pqcSignature))
            {
                CryptographicOperations.ZeroMemory(authKey);
                CryptographicOperations.ZeroMemory(pqcSignature);
                RecordSourceFailure(pending.Source);
                RemovePending(requestId);
                return Failure("Phone ML-DSA-87 identity signature verification failed", 0);
            }
            CryptographicOperations.ZeroMemory(pqcSignature);

            // Prevent duplicate/replayed PAKE finalizations while interactive consent runs without holding pending.Gate.
            pending.ConsentInProgress = true;
        }

        IReadOnlyList<string> approvedSensitive = Array.Empty<string>();
        string consentStatus = "NONE";
        string consentReason = "";

        try
        {
            if (pending.RequestedCapabilities.Length > 0)
            {
                (approvedSensitive, consentStatus, consentReason) =
                    await PromptForSensitiveCapabilitiesAsync(pending.DisplayName, pending.RequestedCapabilities, ct);
            }
        }
        catch (OperationCanceledException)
        {
            CryptographicOperations.ZeroMemory(authKey);
            RemovePending(requestId);
            return Failure("Pairing cancelled during permission approval", 0);
        }

        lock (pending.Gate)
        {
            if (ct.IsCancellationRequested || IsExpired(pending) || !_pending.ContainsKey(requestId))
            {
                CryptographicOperations.ZeroMemory(authKey);
                RemovePending(requestId);
                return Failure("Pairing expired or cancelled during permission approval", 0);
            }
            string[] capabilities = ResolveGrantedCapabilities(pending.RequestedCapabilities, approvedSensitive).ToArray();

            // Keep the pairing record strictly in-memory until attestation succeeds AND the
            // phone acknowledges PAIRING_COMMIT_ACK. Never persist unattested trust here.
            var pendingRecord = new TrustedPhoneRecord
            {
                DeviceId = pending.PhoneFingerprint,
                DisplayName = pending.DisplayName,
                PublicKeySpkiBase64 = pending.PhoneSpkiBase64,
                PqcPublicKeyBase64 = pending.PhonePqcPublicKeyBase64,
                Fingerprint = pending.PhoneFingerprint,
                PairedAtUtc = DateTime.UtcNow,
                LastSeenUtc = DateTime.UtcNow,
                Capabilities = capabilities.ToList(),
                ProtocolVersion = "3.0",
                CapabilityConsentVersion = LinuxTrustStore.CurrentCapabilityConsentVersion,
                TrustProfile = _trustStore.ExpectedTrustProfile
            };

            byte[] hostProof = ComputeServerProof(authKey, _identity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
            string hostProofBase64 = Convert.ToBase64String(hostProof);
            byte[] hostPqcProof = _identity.SignPqc(authKey);
            string hostPqcProofBase64 = Convert.ToBase64String(hostPqcProof);
            CryptographicOperations.ZeroMemory(hostPqcProof);
            CryptographicOperations.ZeroMemory(authKey);

            RemovePending(requestId);

            _eventBus.Publish(new TetherEvent
            {
                EventType = TetherEventType.PAIRING_DECISION,
                Source = nameof(LinuxPairingManager),
                PayloadJson = JsonSerializer.Serialize(new
                {
                    requestId,
                    fingerprint = pending.PhoneFingerprint,
                    displayName = pending.DisplayName,
                    allowed = true,
                    consentStatus,
                    consentReason
                })
            });

            _logger.Info($"LinuxPairingManager: Secure pairing completed for '{pending.DisplayName}' ({pending.PhoneFingerprint}), consent={consentStatus}.");
            return new LinuxPairingCompletion(
                true,
                "OK",
                0,
                hostProofBase64,
                PakeProtocol.ToWire(serverRound3),
                null,
                hostPqcProofBase64,
                consentStatus,
                consentReason,
                pendingRecord);
        }
    }

    private LinuxPairingCompletion WrongPinOrInvalidExchange(PendingLinuxPairing pending, string requestId)
    {
        RecordSourceFailure(pending.Source);
        pending.FailedAttempts++;
        _logger.Warning($"LinuxPairingManager: J-PAKE confirmation failed for '{requestId}' ({pending.FailedAttempts}/{MaxFailedAttempts}).");

        if (pending.FailedAttempts >= MaxFailedAttempts)
        {
            RemovePending(requestId);
            return Failure("Incorrect PIN. Maximum attempts exhausted.", 0);
        }

        try
        {
            JPakeParticipant restarted = PakeProtocol.CreateParticipant(pending.HostParticipantId, pending.Pin);
            JPakeRound1Payload retryRound1 = restarted.CreateRound1PayloadToSend();
            pending.Pake = restarted;
            pending.ServerRound1 = retryRound1;
            pending.ServerRound2 = null;

            return new LinuxPairingCompletion(
                false,
                $"Incorrect PIN. {Remaining(pending)} attempt(s) remaining.",
                Remaining(pending),
                "",
                null,
                PakeProtocol.ToWire(retryRound1));
        }
        catch (Exception ex)
        {
            RemovePending(requestId);
            return Failure($"Pairing exchange could not be restarted: {ex.Message}", 0);
        }
    }

    private static LinuxPairingCompletion Failure(string reason, int remaining) =>
        new(false, reason, remaining, "", null, null);

    private static int Remaining(PendingLinuxPairing pending) =>
        Math.Max(0, MaxFailedAttempts - pending.FailedAttempts);

    private bool IsExpired(PendingLinuxPairing pending) =>
        DateTime.UtcNow - pending.CreatedUtc > TimeSpan.FromSeconds(ExpirationSeconds);

    public void CancelRequest(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return;
        if (_pending.TryRemove(requestId, out var pending))
            _logger.Info($"LinuxPairingManager: Cancelled pairing request '{requestId}' for '{pending.DisplayName}'.");
    }

    internal bool IsSourceThrottled(string source, string? deviceIdentity = null) =>
        _throttleStore.IsThrottled(NormalizeSource(source), deviceIdentity);

    internal void RecordSourceFailure(string source, string? deviceIdentity = null) =>
        _throttleStore.RecordFailure(NormalizeSource(source), deviceIdentity);

    private static string NormalizeSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return string.Empty;
        string trimmed = source.Trim();
        if (IPAddress.TryParse(trimmed, out var address))
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return address.ToString();
        }
        return trimmed;
    }

    private static (PendingLinuxPairing pending, HandshakeResponse response, byte[] responseBytes) DeniedResponse(
        string hostDeviceId, string hostDeviceName, string hostSpkiBase64, string hostCapabilities, string reason)
    {
        var denied = new HandshakeResponse
        {
            DeviceId = hostDeviceId,
            DeviceName = hostDeviceName,
            PublicKey = hostSpkiBase64,
            Status = HandshakeStatus.PairingDenied,
            Capabilities = "",
            Pqc = false,
            Os = "linux",
            Reason = reason
        };
        return (new PendingLinuxPairing(), denied, JsonSerializer.SerializeToUtf8Bytes(denied));
    }

    internal static IReadOnlyList<string> ParseRequestedSensitiveCapabilities(string? advertisedCapabilities) =>
        TetherCapabilities.ParseLinuxRequestedSensitive(advertisedCapabilities);

    internal static IReadOnlyList<string> ResolveGrantedCapabilities(
        IEnumerable<string> requestedCapabilities,
        IEnumerable<string> approvedSensitive) =>
        TetherCapabilities.ResolveLinuxGranted(requestedCapabilities, approvedSensitive);

    private LinuxSessionInfo GetCurrentSessionInfo() =>
        SessionInfoProviderForTesting?.Invoke() ?? PlatformDetection.GetActiveSessionInfo();

    private async System.Threading.Tasks.Task<(IReadOnlyList<string> Approved, string Status, string Reason)> PromptForSensitiveCapabilitiesAsync(
        string phoneName,
        IReadOnlyList<string> requestedCapabilities,
        CancellationToken ct)
    {
        if (requestedCapabilities.Count == 0)
            return (Array.Empty<string>(), "NONE", "");

        try
        {
            var initialSession = GetCurrentSessionInfo();
            if (!PlatformDetection.IsSafeUnlockedDesktopSessionForConsent(initialSession) ||
                (!PlatformDetection.IsRoot &&
                 !string.Equals(initialSession.UserName, Environment.UserName, StringComparison.Ordinal)))
            {
                string status = initialSession.IsLocked ? "SESSION_LOCKED" : "UNAVAILABLE_HEADLESS";
                string reason = initialSession.IsLocked
                    ? "Desktop session is locked; sensitive permissions were denied (granted safe capabilities only)."
                    : "No active local graphical desktop session is available; sensitive permissions were denied (granted safe capabilities only).";
                _logger.Warning($"LinuxPairingManager: {reason}");
                return (Array.Empty<string>(), status, reason);
            }

            if (ConsentPromptHandlerForTesting != null)
            {
                var outcome = await ConsentPromptHandlerForTesting(phoneName, requestedCapabilities, initialSession, ct);
                var afterTestSession = GetCurrentSessionInfo();
                if (afterTestSession.SessionId != initialSession.SessionId ||
                    afterTestSession.Uid != initialSession.Uid ||
                    !PlatformDetection.IsSafeUnlockedDesktopSessionForConsent(afterTestSession))
                {
                    return (Array.Empty<string>(), "SESSION_CHANGED", "Active desktop session changed or locked during approval; sensitive permissions denied.");
                }
                return outcome;
            }

            string? zenity = new[] { "/usr/bin/zenity", "/bin/zenity" }.FirstOrDefault(File.Exists);
            string? kdialog = new[] { "/usr/bin/kdialog", "/bin/kdialog" }.FirstOrDefault(File.Exists);
            if (zenity == null && kdialog == null)
            {
                const string reason = "No supported consent dialog (zenity or kdialog) is installed; sensitive permissions were denied (granted safe capabilities only).";
                _logger.Warning($"LinuxPairingManager: {reason}");
                return (Array.Empty<string>(), "UNAVAILABLE_NO_DIALOG", reason);
            }

            string safePhoneName = new string((phoneName ?? "Unknown device")
                .Where(c => !char.IsControl(c) && c != '\0').Take(64).ToArray());
            if (string.IsNullOrWhiteSpace(safePhoneName)) safePhoneName = "Unknown device";

            string requestedText = string.Join("\n", requestedCapabilities.Select(capability =>
                $"• {capability}: {DescribeCapability(capability)}"));
            string title = "Tether — Permission Approval";
            string message =
                $"Device: {safePhoneName}\n\nThe phone has completed secure pairing and requests these permissions:\n\n" +
                $"{requestedText}\n\nGrant only the permissions you understand. Selecting No denies all of them.";

            var (accepted, dialogStatus) = await RunConsentDialogAsync(initialSession, zenity, kdialog, title, message, ct);
            var postDialogSession = GetCurrentSessionInfo();
            if (postDialogSession.SessionId != initialSession.SessionId ||
                postDialogSession.Uid != initialSession.Uid ||
                !PlatformDetection.IsSafeUnlockedDesktopSessionForConsent(postDialogSession))
            {
                _logger.Warning("LinuxPairingManager: Active desktop session changed or locked during consent; denying all sensitive grants.");
                return (Array.Empty<string>(), "SESSION_CHANGED", "Active desktop session changed or locked during approval; sensitive permissions denied.");
            }

            if (!accepted)
            {
                string reason = dialogStatus == "TIMEOUT"
                    ? "Permission approval timed out; sensitive permissions denied."
                    : "User denied sensitive permissions.";
                _logger.Info($"LinuxPairingManager: {reason} (device='{safePhoneName}').");
                return (Array.Empty<string>(), dialogStatus, reason);
            }

            var approved = requestedCapabilities
                .Where(capability => !capability.Equals(TetherCapabilities.LinuxAdmin, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (requestedCapabilities.Contains(TetherCapabilities.LinuxAdmin, StringComparer.OrdinalIgnoreCase))
            {
                const string adminWarning =
                    "This grants the paired phone access to privileged Linux administration operations. " +
                    "It can change system settings, manage services, and perform elevated actions.\n\n" +
                    "Approve Linux administrator access?";
                var (adminOk, adminStatus) = await RunConsentDialogAsync(initialSession, zenity, kdialog, "Tether — Linux Administrator Access", adminWarning, ct);
                var postAdminSession = GetCurrentSessionInfo();
                if (postAdminSession.SessionId != initialSession.SessionId ||
                    postAdminSession.Uid != initialSession.Uid ||
                    !PlatformDetection.IsSafeUnlockedDesktopSessionForConsent(postAdminSession))
                {
                    _logger.Warning("LinuxPairingManager: Active desktop session changed or locked during admin consent; denying all sensitive grants.");
                    return (Array.Empty<string>(), "SESSION_CHANGED", "Active desktop session changed or locked during admin approval; sensitive permissions denied.");
                }
                if (adminOk)
                {
                    approved.Add(TetherCapabilities.LinuxAdmin);
                    return (approved, "GRANTED", "All requested permissions approved.");
                }
                return (approved, "PARTIAL", $"Standard permissions approved; LINUX_ADMIN was denied ({adminStatus}).");
            }

            return (approved, "GRANTED", "All requested permissions approved.");
        }
        catch (OperationCanceledException)
        {
            return (Array.Empty<string>(), "CANCELLED", "Pairing was cancelled during permission approval.");
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxPairingManager: Sensitive capability approval failed closed: {ex.Message}");
            return (Array.Empty<string>(), "FAILED", "Permission approval failed; sensitive permissions denied.");
        }
    }

    private static string DescribeCapability(string capability) => capability.ToUpperInvariant() switch
    {
        "FILES" => "Read and write files on this Linux host",
        "APP_LAUNCH" => "Launch installed desktop applications",
        "INPUT" => "Send keyboard and pointer input",
        "TERMINAL" => "Open and control remote terminal sessions",
        "APP_MANAGEMENT" => "Inspect and manage running applications",
        "POWER_ELEVATED" => "Unlock, power off, reboot, or suspend the host",
        "LINUX_ADMIN" => "Perform privileged Linux administration operations",
        _ => "Access an additional host capability"
    };

    private static async System.Threading.Tasks.Task<(bool Accepted, string Status)> RunConsentDialogAsync(
        LinuxSessionInfo session,
        string? zenity,
        string? kdialog,
        string title,
        string message,
        CancellationToken ct)
    {
        string? tool = zenity ?? kdialog;
        if (tool == null) return (false, "UNAVAILABLE_NO_DIALOG");

        IReadOnlyList<string> args = zenity != null
            ? new[] { "--question", "--title", title, "--text", message, "--timeout=45" }
            : new[] { "--title", title, "--yesno", message };

        var psi = PlatformDetection.CreateSessionProcessInfo(tool, args, session);
        using var process = Process.Start(psi);
        if (process == null) return (false, "FAILED");

        using var timeoutCts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(46));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
            if (ct.IsCancellationRequested) throw;
            return (false, "TIMEOUT");
        }

        if (process.ExitCode == 0) return (true, "GRANTED");
        // zenity returns 5 on --timeout
        if (zenity != null && process.ExitCode == 5) return (false, "TIMEOUT");
        return (false, "DENIED");
    }

    private static byte[] ComputeServerProof(byte[] authKey, byte[] hostSpki, byte[] phoneSpki)
    {
        using var mac = new HMACSHA256(authKey);
        using var ms = new MemoryStream();
        ms.Write(Encoding.UTF8.GetBytes("SERVER-OK"));
        ms.Write(authKey);
        ms.Write(hostSpki);
        ms.Write(phoneSpki);
        return mac.ComputeHash(ms.ToArray());
    }

    private static bool VerifyPhoneSignature(string phoneSpkiBase64, byte[] data, byte[] signature)
    {
        try
        {
            byte[] spki = Convert.FromBase64String(phoneSpkiBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            return ecdsa.VerifyData(
                data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch { return false; }
    }

    private void RemovePending(string requestId) => _pending.TryRemove(requestId, out _);

    private void CleanupExpired()
    {
        DateTime now = DateTime.UtcNow;
        foreach (var kvp in _pending)
        {
            if ((now - kvp.Value.CreatedUtc).TotalSeconds > ExpirationSeconds)
                RemovePending(kvp.Key);
        }
    }

    private void ShowSecurePairingPrompt(string phoneName, string pin)
    {
        phoneName = new string((phoneName ?? "Unknown device")
            .Where(c => !char.IsControl(c) && c != '\0').Take(64).ToArray());
        if (string.IsNullOrWhiteSpace(phoneName)) phoneName = "Unknown device";

        // 1. Display strictly on the active console screen (per SECURITY.md pairing protocol mandate)
        try
        {
            Console.WriteLine();
            Console.WriteLine("=================================================");
            Console.WriteLine("          TETHER DEVICE PAIRING REQUEST          ");
            Console.WriteLine("=================================================");
            Console.WriteLine($" Device:       {phoneName}");
            Console.WriteLine(" Pairing code is shown only in the desktop pairing dialog.");
            Console.WriteLine(" Enter this 6-digit PIN on your phone to pair.");
            Console.WriteLine("=================================================");
            Console.WriteLine();
            Console.Out.Flush();
        }
        catch { }

        Task.Run(async () =>
        {
            try
            {
                var session = PlatformDetection.GetActiveSessionInfo();
                string title = "Tether Pairing Code";
                string body = $"Device: {phoneName}\n\nPairing code: {pin}\n\nEnter this one-time code on your phone.\n\nAdditional permissions such as file access, input, terminal, application management, power control, and Linux administration require a separate approval after secure pairing.";

                string runtimeDir = session.XdgRuntimeDir ?? $"/run/user/{session.Uid}";
                string busAddr = $"unix:path={runtimeDir}/bus";
                string display = session.DisplayName ?? "";
                string waylandDisplay = session.WaylandDisplay ?? "";
                string userHome = PlatformDetection.GetUserHomeDirectory(session.UserName) ?? $"/home/{session.UserName}";

                bool isRoot = PlatformDetection.IsRoot;
                bool shouldDropPrivileges = isRoot && PlatformDetection.IsSafeUnlockedDesktopSessionForConsent(session);
                if (!PlatformDetection.IsSafeUnlockedDesktopSessionForConsent(session) ||
                    (isRoot && !shouldDropPrivileges) ||
                    (!isRoot && !string.Equals(session.UserName, Environment.UserName, StringComparison.Ordinal)))
                {
                    _logger.Warning("LinuxPairingManager: No verified unlocked interactive desktop session is available; pairing code will not be written to logs or notifications.");
                    return;
                }

                // 2. Try desktop notification via notify-send (dropping privileges to active desktop user)
                try
                {
                    ProcessStartInfo psiNotify;
                    if (shouldDropPrivileges)
                    {
                        psiNotify = new ProcessStartInfo
                        {
                            FileName = "runuser",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        psiNotify.ArgumentList.Add("-u");
                        psiNotify.ArgumentList.Add(session.UserName);
                        psiNotify.ArgumentList.Add("--");
                        psiNotify.ArgumentList.Add("env");
                        psiNotify.ArgumentList.Add($"XDG_RUNTIME_DIR={runtimeDir}");
                        psiNotify.ArgumentList.Add($"DBUS_SESSION_BUS_ADDRESS={busAddr}");
                        if (!string.IsNullOrWhiteSpace(display))
                            psiNotify.ArgumentList.Add($"DISPLAY={display}");
                        if (!string.IsNullOrWhiteSpace(waylandDisplay))
                            psiNotify.ArgumentList.Add($"WAYLAND_DISPLAY={waylandDisplay}");
                        psiNotify.ArgumentList.Add($"HOME={userHome}");
                        psiNotify.ArgumentList.Add("notify-send");
                        psiNotify.ArgumentList.Add("--app-name=Tether");
                        psiNotify.ArgumentList.Add("--urgency=critical");
                        psiNotify.ArgumentList.Add(title);
                        psiNotify.ArgumentList.Add($"Device '{phoneName}' is requesting to pair. Open the Tether pairing dialog to view the one-time code.");
                    }
                    else
                    {
                        psiNotify = new ProcessStartInfo
                        {
                            FileName = "notify-send",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        psiNotify.ArgumentList.Add("--app-name=Tether");
                        psiNotify.ArgumentList.Add("--urgency=critical");
                        psiNotify.ArgumentList.Add(title);
                        psiNotify.ArgumentList.Add($"Device '{phoneName}' is requesting to pair. Open the Tether pairing dialog to view the one-time code.");
                        psiNotify.EnvironmentVariables["XDG_RUNTIME_DIR"] = runtimeDir;
                        psiNotify.EnvironmentVariables["DBUS_SESSION_BUS_ADDRESS"] = busAddr;
                        psiNotify.EnvironmentVariables["DISPLAY"] = display;
                        psiNotify.EnvironmentVariables["WAYLAND_DISPLAY"] = waylandDisplay;
                        psiNotify.EnvironmentVariables["HOME"] = userHome;
                    }

                    using var p = Process.Start(psiNotify);
                    p?.WaitForExit(3000);
                }
                catch { }

                // 3. Display the PIN only through a private user-session dialog. It is never
                // placed in argv, desktop notifications, or persistent logs.
                string? temporaryPromptFile = null;
                try
                {
                    ProcessStartInfo? psiGui = null;
                    bool useZenity = File.Exists("/usr/bin/zenity") || File.Exists("/bin/zenity");
                    bool useKdialog = !useZenity && (File.Exists("/usr/bin/kdialog") || File.Exists("/bin/kdialog"));

                    if (useZenity)
                    {
                        psiGui = new ProcessStartInfo
                        {
                            FileName = shouldDropPrivileges ? "runuser" : "zenity",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardInput = true
                        };

                        if (shouldDropPrivileges)
                        {
                            psiGui.ArgumentList.Add("-u");
                            psiGui.ArgumentList.Add(session.UserName);
                            psiGui.ArgumentList.Add("--");
                            psiGui.ArgumentList.Add("env");
                            psiGui.ArgumentList.Add("LIBGL_ALWAYS_SOFTWARE=1");
                            psiGui.ArgumentList.Add("GSK_RENDERER=cairo");
                            psiGui.ArgumentList.Add("NO_AT_BRIDGE=1");
                            psiGui.ArgumentList.Add($"XDG_RUNTIME_DIR={runtimeDir}");
                            psiGui.ArgumentList.Add($"DBUS_SESSION_BUS_ADDRESS={busAddr}");
                            if (!string.IsNullOrWhiteSpace(display))
                                psiGui.ArgumentList.Add($"DISPLAY={display}");
                            if (!string.IsNullOrWhiteSpace(waylandDisplay))
                                psiGui.ArgumentList.Add($"WAYLAND_DISPLAY={waylandDisplay}");
                            psiGui.ArgumentList.Add($"HOME={userHome}");
                            psiGui.ArgumentList.Add("zenity");
                        }

                        psiGui.ArgumentList.Add("--text-info");
                        psiGui.ArgumentList.Add("--modal");
                        psiGui.ArgumentList.Add("--title=Tether Pairing Request");
                        psiGui.ArgumentList.Add("--width=520");
                        psiGui.ArgumentList.Add("--height=360");
                        psiGui.ArgumentList.Add("--timeout=60");
                    }
                    else if (useKdialog)
                    {
                        temporaryPromptFile = Path.Combine(Path.GetTempPath(), $"tether-pairing-{Guid.NewGuid():N}.txt");
                        var promptOptions = new FileStreamOptions
                        {
                            Mode = FileMode.CreateNew,
                            Access = FileAccess.Write,
                            Share = FileShare.None
                        };
                        if (OperatingSystem.IsLinux())
                            promptOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                        using (var promptFile = new FileStream(temporaryPromptFile, promptOptions))
                        {
                            // Transfer ownership before writing any secret material so the file is
                            // never world-readable and never readable by a different uid.
                            if (OperatingSystem.IsLinux() && shouldDropPrivileges &&
                                Chown(temporaryPromptFile, session.Uid, uint.MaxValue) != 0)
                                throw new IOException("Could not transfer the protected pairing prompt to the active desktop user.");
                            using var writer = new StreamWriter(promptFile, new UTF8Encoding(false));
                            writer.Write(body);
                            writer.Flush();
                            promptFile.Flush(flushToDisk: true);
                        }

                        psiGui = new ProcessStartInfo
                        {
                            FileName = shouldDropPrivileges ? "runuser" : "kdialog",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        if (shouldDropPrivileges)
                        {
                            psiGui.ArgumentList.Add("-u");
                            psiGui.ArgumentList.Add(session.UserName);
                            psiGui.ArgumentList.Add("--");
                            psiGui.ArgumentList.Add("env");
                            psiGui.ArgumentList.Add($"XDG_RUNTIME_DIR={runtimeDir}");
                            psiGui.ArgumentList.Add($"DBUS_SESSION_BUS_ADDRESS={busAddr}");
                            psiGui.ArgumentList.Add($"DISPLAY={display}");
                            psiGui.ArgumentList.Add($"WAYLAND_DISPLAY={waylandDisplay}");
                            psiGui.ArgumentList.Add($"HOME={userHome}");
                            psiGui.ArgumentList.Add("kdialog");
                        }

                        psiGui.ArgumentList.Add("--title");
                        psiGui.ArgumentList.Add("Tether Pairing Request");
                        psiGui.ArgumentList.Add("--textbox");
                        psiGui.ArgumentList.Add(temporaryPromptFile);
                    }

                    if (psiGui != null)
                    {
                        psiGui.EnvironmentVariables["XDG_RUNTIME_DIR"] = runtimeDir;
                        psiGui.EnvironmentVariables["DBUS_SESSION_BUS_ADDRESS"] = busAddr;
                        if (!string.IsNullOrWhiteSpace(display))
                            psiGui.EnvironmentVariables["DISPLAY"] = display;
                        if (!string.IsNullOrWhiteSpace(waylandDisplay))
                            psiGui.EnvironmentVariables["WAYLAND_DISPLAY"] = waylandDisplay;
                        psiGui.EnvironmentVariables["HOME"] = userHome;
                        if (useZenity)
                        {
                            psiGui.EnvironmentVariables["LIBGL_ALWAYS_SOFTWARE"] = "1";
                            psiGui.EnvironmentVariables["GSK_RENDERER"] = "cairo";
                            psiGui.EnvironmentVariables["NO_AT_BRIDGE"] = "1";
                        }

                        using var promptProcess = Process.Start(psiGui);
                        if (promptProcess != null)
                        {
                            if (useZenity)
                            {
                                await promptProcess.StandardInput.WriteAsync(body);
                                promptProcess.StandardInput.Close();
                            }

                            if (!promptProcess.WaitForExit(60_000))
                            {
                                try { promptProcess.Kill(entireProcessTree: true); } catch { }
                                try { promptProcess.WaitForExit(1000); } catch { }
                            }
                        }
                    }
                }
                finally
                {
                    if (temporaryPromptFile != null)
                    {
                        try { File.Delete(temporaryPromptFile); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"Could not display GUI pairing prompt: {ex.Message}");
            }
        });
    }
}
