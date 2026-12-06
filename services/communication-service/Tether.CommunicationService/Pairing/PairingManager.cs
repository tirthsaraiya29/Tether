using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.Protocol;
using Tether.CommunicationService.Security;
using Tether.EventBus;
using Tether.Shared.Events;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.CommunicationService.Pairing;

public sealed class PendingPairing
{
    public string RequestId { get; init; } = "";
    public string PhoneFingerprint { get; init; } = "";
    public string PhoneSpkiBase64 { get; init; } = "";
    public string PhonePqcPublicKeyBase64 { get; init; } = "";
    public byte[] PhonePqcPublicKeyBytes { get; init; } = Array.Empty<byte>();
    public byte[] PhoneSpkiDer { get; init; } = Array.Empty<byte>();
    public string DisplayName { get; init; } = "";
    public string Pin { get; init; } = "";
    public string Source { get; init; } = "";
    public byte[] TranscriptHash { get; init; } = Array.Empty<byte>();
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public int FailedAttempts { get; set; } = 0;
    public bool ProofVerified { get; set; } = false;

    // J-PAKE exchange state; guarded by Gate because a pairing session may be probed concurrently.
    public object Gate { get; } = new();
    public string WinParticipantId { get; init; } = "";
    public string PhoneParticipantId { get; init; } = "";
    public JPakeParticipant? Pake { get; set; }
    public JPakeRound1Payload? ServerRound1 { get; set; }
    public JPakeRound2Payload? ServerRound2 { get; set; }
}

public sealed record PairingCompletion(
    bool Success,
    string Reason,
    int RemainingAttempts,
    string WinProofBase64,
    PakeRound3Wire? ServerRound3,
    PakeRound1Wire? RetryRound1,
    string[] GrantedCapabilities,
    string HostPqcSignatureBase64 = "",
    string RequestId = "");

public sealed class PairingManager
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = false)]
    private static extern uint WTSGetActiveConsoleSessionId();

    [System.Runtime.InteropServices.DllImport("wtsapi32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool WTSSendMessage(
        IntPtr hServer,
        uint SessionId,
        string pTitle,
        uint TitleLength,
        string pMessage,
        uint MessageLength,
        uint Style,
        uint Timeout,
        out uint pResponse,
        bool bWait);

    public const int MaxFailedAttempts = 3;
    public const int ExpirationSeconds = 120;
    public const int MaxPendingPerPhone = 2;
    public const int MaxPendingGlobal = 32;
    public const int MaxFailuresPerSource = 10;
    public const int MaxTrackedFailureSources = 1024;
    public static readonly TimeSpan SourceFailureWindow = TimeSpan.FromMinutes(10);

    // Only passive/low-impact capabilities are granted by default.
    private static readonly string[] SafeCapabilities =
        { "NOTIFICATIONS", "MEDIA" };

    // File access, app execution, input injection, administration and power control
    // require explicit, interactive approval for each newly paired device.
    private static readonly string[] SensitiveCapabilities =
        { "FILES", "APP_LAUNCH", "INPUT", "TERMINAL", "POWER_ELEVATED", "WINDOWS_ADMIN", "APP_MANAGEMENT", "SYSTEM_UNLOCK", "SYSTEM_CONTROL" };

    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly WindowsIdentity _identity;
    private readonly DeviceManager _deviceManager;
    private readonly TetherSecurityAudit? _audit;
    private readonly ConcurrentDictionary<string, PendingPairing> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly PairingThrottleStore _throttleStore;
    private readonly object _pendingCreationGate = new();
    private readonly Dictionary<string, int> _pendingReservationsByPhone = new(StringComparer.OrdinalIgnoreCase);
    private int _pendingCreationReservations;

    /// <summary>
    /// Prompts the interactive user for the sensitive capabilities a phone requested and returns
    /// the approved subset. Tests replace this with a deterministic delegate.
    /// </summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<string>> CapabilityApprover { get; set; }

    public PairingManager(IEventBus eventBus, ITetherLogger logger, WindowsIdentity identity, DeviceManager deviceManager, TetherSecurityAudit? audit = null, string? throttleStatePath = null, int maxFailuresGlobal = PairingThrottleStore.MaxFailuresGlobal)
    {
        _eventBus = eventBus;
        _logger = logger;
        _identity = identity;
        _deviceManager = deviceManager;
        _audit = audit;
        _throttleStore = new PairingThrottleStore(throttleStatePath ?? GetDefaultThrottlePath(), maxFailuresGlobal);
        CapabilityApprover = PromptForSensitiveCapabilities;
    }

    private static string? GetDefaultThrottlePath()
    {
        try
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            return string.IsNullOrWhiteSpace(baseDir) ? null : Path.Combine(baseDir, "Tether", "pairing_throttle.json");
        }
        catch { return null; }
    }

    public (PendingPairing pending, HandshakeResponse response, byte[] responseBytes) CreatePairingResponse(
        string winDeviceId,
        string winDeviceName,
        string winSpkiBase64,
        string winCapabilities,
        string phoneSpkiBase64,
        string phoneDisplayName,
        byte[] initBytes,
        string phoneCapabilities = "",
        string source = "",
        string pakeVersion = "",
        bool pqc = false,
        string? hybridX25519Pub = null,
        string? hybridMlKem1024Ct = null,
        string phonePqcPublicKeyBase64 = "",
        byte[]? clientNonce = null,
        byte[]? serverNonce = null)
    {
        CleanupExpired();

        byte[] phoneSpkiDer = Convert.FromBase64String(phoneSpkiBase64);
        byte[] phonePqcPublicKeyBytes = Convert.FromBase64String(phonePqcPublicKeyBase64);
        if (!MlDsa87Signature.IsValidPublicKey(phonePqcPublicKeyBytes) ||
            clientNonce is not { Length: 32 } ||
            string.IsNullOrWhiteSpace(hybridX25519Pub) || string.IsNullOrWhiteSpace(hybridMlKem1024Ct))
            throw new CryptographicException("Pairing requires a valid ML-DSA-87 identity and hybrid KEM transcript.");
        serverNonce ??= RandomNumberGenerator.GetBytes(32);
        if (serverNonce.Length != 32) throw new CryptographicException("Invalid server nonce length.");
        string phoneFingerprint = Trust.TrustStore.ComputeFingerprintOrNull(phoneSpkiBase64)
            ?? throw new ArgumentException("Invalid phone public key base64.", nameof(phoneSpkiBase64));
        _audit?.PairingAttempt(source, phoneFingerprint);

        // Refuse to downgrade to the legacy PBKDF2 PIN proof. Older clients see PAIRING_DENIED
        // with an update message; already-paired devices are unaffected by this path.
        if (!string.Equals(pakeVersion, PakeProtocol.Version, StringComparison.Ordinal))
        {
            _logger.Warning($"PairingManager: Rejecting pairing request without {PakeProtocol.Version} PAKE support.");
            _audit?.PairingDenied(source, phoneFingerprint, "pake_version_required");
            return RejectPairing(winDeviceId, winDeviceName, winSpkiBase64, winCapabilities,
                "This PC requires a secure PAKE pairing exchange. Update the Tether app and try again.");
        }

        if (IsSourceThrottled(source, phoneFingerprint))
        {
            _logger.Warning($"PairingManager: Source '{source}' is throttled after repeated pairing failures. Rejecting request.");
            _audit?.PairingDenied(source, phoneFingerprint, "source_throttled");
            return RejectPairing(winDeviceId, winDeviceName, winSpkiBase64, winCapabilities);
        }

        bool reservationHeld = false;
        lock (_pendingCreationGate)
        {
            int existingFromSamePhone = _pending.Values.Count(p =>
                string.Equals(p.PhoneFingerprint, phoneFingerprint, StringComparison.OrdinalIgnoreCase));
            _pendingReservationsByPhone.TryGetValue(phoneFingerprint, out int phoneReservations);

            if (existingFromSamePhone + phoneReservations >= MaxPendingPerPhone)
            {
                _logger.Warning($"PairingManager: Client {phoneFingerprint} exceeded max pending pairing requests ({existingFromSamePhone + phoneReservations}/{MaxPendingPerPhone}). Rejecting request.");
                _audit?.PairingDenied(source, phoneFingerprint, "device_pending_limit");
                return RejectPairing(winDeviceId, winDeviceName, winSpkiBase64, winCapabilities);
            }

            if (_pending.Count + _pendingCreationReservations >= MaxPendingGlobal)
            {
                _logger.Warning($"PairingManager: Max pending pairing requests reached ({_pending.Count + _pendingCreationReservations}/{MaxPendingGlobal}). Rejecting new request from '{phoneDisplayName}'.");
                _audit?.PairingDenied(source, phoneFingerprint, "global_pending_limit");
                return RejectPairing(winDeviceId, winDeviceName, winSpkiBase64, winCapabilities);
            }

            _pendingCreationReservations++;
            _pendingReservationsByPhone[phoneFingerprint] = phoneReservations + 1;
            reservationHeld = true;
        }

        try
        {
        string requestId = Guid.NewGuid().ToString("N");

        string pin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
        string winFingerprint = Trust.TrustStore.ComputeFingerprintOrNull(winSpkiBase64)
            ?? throw new ArgumentException("Invalid Windows public key base64.", nameof(winSpkiBase64));

        string winParticipantId = PakeProtocol.ServerParticipantId(winFingerprint);
        string phoneParticipantId = PakeProtocol.PhoneParticipantId(phoneFingerprint);
        JPakeParticipant pake = PakeProtocol.CreateParticipant(winParticipantId, pin);
        JPakeRound1Payload serverRound1 = pake.CreateRound1PayloadToSend();

        var respPayload = new HandshakeResponse
        {
            DeviceId = winDeviceId,
            DeviceName = winDeviceName,
            PublicKey = winSpkiBase64,
            Status = HandshakeStatus.PairingPending,
            Capabilities = winCapabilities,
            RequestId = requestId,
            Commitment = "",
            PairingProtocol = PakeProtocol.Version,
            Pqc = pqc,
            HybridX25519Pub = hybridX25519Pub,
            HybridMlKem1024Ct = hybridMlKem1024Ct,
            PqcPublicKey = Convert.ToBase64String(_identity.GetPqcPublicKeyBytes()),
            ServerNonce = Convert.ToBase64String(serverNonce),
            PakeRound1 = PakeProtocol.ToWire(serverRound1),
        };

        byte[] pqcTranscript = PqcHandshakeTranscript.Build(
            "pairing", clientNonce!, serverNonce,
            _identity.GetPqcPublicKeyBytes(), phonePqcPublicKeyBytes,
            _identity.GetPublicKeySpkiDer(), phoneSpkiDer,
            Convert.FromBase64String(hybridX25519Pub!), Convert.FromBase64String(hybridMlKem1024Ct!),
            requestId);
        byte[] hostPqcSignature = _identity.SignPqc(pqcTranscript);
        respPayload = respPayload with { PqcSignature = Convert.ToBase64String(hostPqcSignature) };
        CryptographicOperations.ZeroMemory(pqcTranscript);
        CryptographicOperations.ZeroMemory(hostPqcSignature);
        CryptographicOperations.ZeroMemory(serverNonce);
        byte[] respBytes = JsonSerializer.SerializeToUtf8Bytes(respPayload);

        byte[] transcriptHash;
        using (var sha = SHA512.Create())
        {
            var combined = new byte[initBytes.Length + respBytes.Length];
            Buffer.BlockCopy(initBytes, 0, combined, 0, initBytes.Length);
            Buffer.BlockCopy(respBytes, 0, combined, initBytes.Length, respBytes.Length);
            transcriptHash = sha.ComputeHash(combined);
        }

        IReadOnlyList<string> requestedSensitive = ParseRequestedSensitiveCapabilities(phoneCapabilities);
        IReadOnlyList<string> approvedSensitive = requestedSensitive.Count == 0
            ? Array.Empty<string>()
            : (CapabilityApprover(requestedSensitive) ?? Array.Empty<string>())
                .Where(c => requestedSensitive.Contains(c, StringComparer.OrdinalIgnoreCase))
                .ToArray();

        string[] grantedCapabilities = SafeCapabilities
            .Concat(approvedSensitive)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var pending = new PendingPairing
        {
            RequestId = requestId,
            PhoneFingerprint = phoneFingerprint,
            PhoneSpkiBase64 = phoneSpkiBase64,
            PhonePqcPublicKeyBase64 = phonePqcPublicKeyBase64,
            PhonePqcPublicKeyBytes = (byte[])phonePqcPublicKeyBytes.Clone(),
            PhoneSpkiDer = phoneSpkiDer,
            DisplayName = phoneDisplayName,
            Pin = pin,
            Source = source ?? "",
            TranscriptHash = transcriptHash,
            CreatedUtc = DateTime.UtcNow,
            FailedAttempts = 0,
            WinParticipantId = winParticipantId,
            PhoneParticipantId = phoneParticipantId,
            Pake = pake,
            ServerRound1 = serverRound1,
        };

        // Commit the pending entry and release its reservation atomically so concurrent
        // requests cannot overrun either the per-phone or global admission limit.
        lock (_pendingCreationGate)
        {
            ReleasePendingReservationLocked(phoneFingerprint);
            reservationHeld = false;
            if (!_pending.TryAdd(requestId, pending))
            {
                return RejectPairing(winDeviceId, winDeviceName, winSpkiBase64, winCapabilities);
            }
            _grantedCapabilities[requestId] = grantedCapabilities;
        }

        _logger.Info($"PairingManager: Generated pairing request {requestId} for phone '{phoneDisplayName}' ({phoneFingerprint}); granting [{string.Join(",", grantedCapabilities)}].");

        _eventBus.Publish(new TetherEvent
        {
            EventType = TetherEventType.PAIRING_REQUESTED,
            Source = nameof(PairingManager),
            PayloadJson = JsonSerializer.Serialize(new
            {
                requestId = requestId,
                phoneFingerprint = phoneFingerprint,
                displayName = phoneDisplayName,
                timestampUtcTicks = DateTime.UtcNow.Ticks
            })
        });

        ShowSecurePairingPrompt(phoneDisplayName, pin);

        return (pending, respPayload, respBytes);
        }
        finally
        {
            if (reservationHeld)
            {
                lock (_pendingCreationGate)
                {
                    ReleasePendingReservationLocked(phoneFingerprint);
                }
            }
        }
    }

    private void ReleasePendingReservationLocked(string phoneFingerprint)
    {
        if (_pendingCreationReservations > 0) _pendingCreationReservations--;
        if (_pendingReservationsByPhone.TryGetValue(phoneFingerprint, out int count))
        {
            if (count <= 1) _pendingReservationsByPhone.Remove(phoneFingerprint);
            else _pendingReservationsByPhone[phoneFingerprint] = count - 1;
        }
    }

    private readonly ConcurrentDictionary<string, string[]> _grantedCapabilities = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Processes the phone's J-PAKE round 1 and returns the server's round 2 payload.
    /// </summary>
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

        if (string.IsNullOrEmpty(requestId) || clientRound1 == null)
        {
            reason = "Missing PAKE round 1";
            return false;
        }

        if (!_pending.TryGetValue(requestId, out var pending))
        {
            reason = "Unknown or expired pairing requestId";
            return false;
        }

        lock (pending.Gate)
        {
            if (pending.ProofVerified)
            {
                reason = "Pairing proof already verified; awaiting final commit";
                return false;
            }

            if (IsExpired(pending))
            {
                RemovePending(requestId);
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "request_expired");
                reason = "Pairing request expired";
                return false;
            }

            if (pending.Pake == null || pending.ServerRound1 == null)
            {
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "pake_state_unavailable");
                reason = "Pairing PAKE state is unavailable";
                return false;
            }

            if (!string.Equals(clientRound1.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal))
            {
                RecordSourceFailure(pending.Source, pending.PhoneFingerprint);
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "participant_identity_mismatch");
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
                // A wrong PIN is observable online here: the round 1 zero-knowledge proof binds
                // the password. Account it exactly like a failed key confirmation.
                PairingCompletion failure = WrongPinOrInvalidExchange(pending, requestId);
                retryRound1 = failure.RetryRound1;
                remainingAttempts = failure.RemainingAttempts;
                reason = failure.Reason;
                _logger.Warning($"PairingManager: PAKE round 1 rejected for '{requestId}': {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// Validates the phone's PAKE rounds 2/3, derives the PIN-bound authentication key from the
    /// PAKE keying material (never from the PIN directly), verifies the phone identity signature,
    /// and completes pairing. A wrong PIN is detected only through the PAKE key-confirmation MAC.
    /// </summary>
    public PairingCompletion CompletePake(
        string requestId,
        PakeRound2Wire clientRound2,
        PakeRound3Wire? clientRound3,
        string phoneSignatureBase64,
        string phonePqcSignatureBase64)
    {
        if (string.IsNullOrEmpty(requestId) || clientRound2 == null)
        {
            return Failure("Missing PAKE completion material", 0);
        }

        if (!_pending.TryGetValue(requestId, out var pending))
        {
            return Failure("Unknown or expired pairing requestId", 0);
        }

        lock (pending.Gate)
        {
            if (IsExpired(pending))
            {
                RemovePending(requestId);
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "request_expired");
                return Failure("Pairing request expired", 0);
            }

            if (pending.ProofVerified)
                return Failure("Pairing proof already verified; awaiting final commit", 0);

            if (pending.Pake == null || pending.ServerRound2 == null)
            {
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "pake_state_unavailable");
                return Failure("Pairing PAKE state is unavailable", Remaining(pending));
            }

            if (!string.Equals(clientRound2.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal) ||
                (clientRound3 != null &&
                 !string.Equals(clientRound3.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal)))
            {
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "participant_identity_mismatch");
                return Failure("PAKE participant identity mismatch", Remaining(pending));
            }

            BigInteger keyingMaterial;
            JPakeRound3Payload serverRound3;
            try
            {
                pending.Pake.ValidateRound2PayloadReceived(PakeProtocol.FromWire(clientRound2));
            }
            catch (Exception)
            {
                // Round 2 binds the password. A wrong PIN is only observable online, here; the
                // attempt is accounted without ever exposing an offline verifier.
                return WrongPinOrInvalidExchange(pending, requestId);
            }

            if (clientRound3 == null)
            {
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "missing_key_confirmation");
                return Failure("Missing PAKE key confirmation", Remaining(pending));
            }

            try
            {
                keyingMaterial = pending.Pake.CalculateKeyingMaterial();
                serverRound3 = pending.Pake.CreateRound3PayloadToSend(keyingMaterial);
                pending.Pake.ValidateRound3PayloadReceived(PakeProtocol.FromWire(clientRound3), keyingMaterial);
            }
            catch (Exception)
            {
                return WrongPinOrInvalidExchange(pending, requestId);
            }

            byte[] authKey = PakeProtocol.DeriveAuthKey(
                keyingMaterial,
                pending.TranscriptHash,
                requestId,
                _identity.GetPublicKeySpkiDer(),
                pending.PhoneSpkiDer);

            byte[] signature;
            try { signature = Convert.FromBase64String(phoneSignatureBase64); }
            catch (FormatException)
            {
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "malformed_signature");
                return Failure("Malformed phone pairing signature", Remaining(pending));
            }

            if (!VerifyPhoneSignature(pending.PhoneSpkiBase64, authKey, signature))
            {
                CryptographicOperations.ZeroMemory(authKey);
                pending.FailedAttempts++;
                RecordSourceFailure(pending.Source, pending.PhoneFingerprint);
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "signature_verification_failed");
                if (pending.FailedAttempts >= MaxFailedAttempts)
                {
                    RemovePending(requestId);
                    return Failure("Phone identity signature verification failed. Maximum attempts exhausted.", 0);
                }
                return Failure("Phone identity signature verification failed", Remaining(pending));
            }

            byte[] pqcSignature;
            try { pqcSignature = Convert.FromBase64String(phonePqcSignatureBase64); }
            catch (FormatException)
            {
                CryptographicOperations.ZeroMemory(authKey);
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "malformed_pqc_signature");
                return Failure("Malformed phone ML-DSA-87 signature", Remaining(pending));
            }
            if (!MlDsa87Signature.Verify(pending.PhonePqcPublicKeyBytes, authKey, pqcSignature))
            {
                CryptographicOperations.ZeroMemory(authKey);
                CryptographicOperations.ZeroMemory(pqcSignature);
                pending.FailedAttempts++;
                RecordSourceFailure(pending.Source, pending.PhoneFingerprint);
                _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "pqc_signature_verification_failed");
                if (pending.FailedAttempts >= MaxFailedAttempts)
                {
                    RemovePending(requestId);
                    return Failure("Phone ML-DSA-87 identity signature verification failed. Maximum attempts exhausted.", 0);
                }
                return Failure("Phone ML-DSA-87 identity signature verification failed", Remaining(pending));
            }
            CryptographicOperations.ZeroMemory(pqcSignature);

            string[] granted = _grantedCapabilities.TryGetValue(requestId, out var caps)
                ? caps
                : SafeCapabilities.ToArray();

            // Defer durable trust until Android has validated our proof, passed attestation,
            // persisted the host identity, and acknowledged the commit over the hybrid channel.
            pending.ProofVerified = true;

            byte[] winProof = ComputeServerProof(authKey, _identity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
            string winProofBase64 = Convert.ToBase64String(winProof);
            byte[] hostPqcProof = _identity.SignPqc(authKey);
            string hostPqcProofBase64 = Convert.ToBase64String(hostPqcProof);
            CryptographicOperations.ZeroMemory(hostPqcProof);
            CryptographicOperations.ZeroMemory(authKey);

            _logger.Info($"PairingManager: Cryptographic proof verified for '{requestId}'; awaiting Android attestation and commit acknowledgement.");

            return new PairingCompletion(
                Success: true,
                Reason: "OK",
                RemainingAttempts: 0,
                WinProofBase64: winProofBase64,
                ServerRound3: PakeProtocol.ToWire(serverRound3),
                RetryRound1: null,
                GrantedCapabilities: granted,
                HostPqcSignatureBase64: hostPqcProofBase64,
                RequestId: requestId);
        }
    }

    public bool CommitVerifiedPairing(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId) || !_pending.TryGetValue(requestId, out var pending))
            return false;

        lock (pending.Gate)
        {
            if (!pending.ProofVerified || IsExpired(pending))
            {
                RemovePending(requestId);
                return false;
            }

            string[] granted = _grantedCapabilities.TryGetValue(requestId, out var caps)
                ? caps
                : SafeCapabilities.ToArray();
            _deviceManager.PromoteToPaired(
                pending.PhoneFingerprint,
                pending.DisplayName,
                pending.PhoneSpkiBase64,
                granted,
                pending.PhonePqcPublicKeyBase64);
            RemovePending(requestId);
            _logger.Info($"PairingManager: Pairing request '{requestId}' committed after Android attestation and acknowledgement.");
            _audit?.PairingSucceeded(pending.PhoneFingerprint);

            try
            {
                var allTrusted = _deviceManager.GetPairedDevices().Select(d => new
                {
                    deviceId = d.DeviceId,
                    displayName = d.DisplayName,
                    fingerprint = d.Fingerprint,
                    lastSeen = d.LastSeenUtc
                }).ToList();
                _eventBus.Publish(new TetherEvent
                {
                    EventType = TetherEventType.PROVISION_PHONE,
                    Source = "PairingManager",
                    PayloadJson = JsonSerializer.Serialize(allTrusted)
                });
            }
            catch { }
            return true;
        }
    }

    public void CancelVerifiedPairing(string requestId)
    {
        if (!string.IsNullOrWhiteSpace(requestId)) CancelRequest(requestId);
    }

    private PairingCompletion WrongPinOrInvalidExchange(PendingPairing pending, string requestId)
    {
        pending.FailedAttempts++;
        RecordSourceFailure(pending.Source);
        _logger.Warning($"PairingManager: PAKE key confirmation failed for '{requestId}' (Attempt {pending.FailedAttempts}/{MaxFailedAttempts}).");
        _audit?.PairingDenied(pending.Source, pending.PhoneFingerprint, "pake_confirmation_failed");

        if (pending.FailedAttempts >= MaxFailedAttempts)
        {
            _logger.Error($"PairingManager: Max failed attempts reached for '{requestId}'. Invalidating pairing request.");
            RemovePending(requestId);
            return Failure("Incorrect PIN. Maximum attempts exhausted.", 0);
        }

        // Restart the PAKE exchange with the same PIN and request so the user can retry without
        // a new pairing prompt, while the attempt counter continues to apply.
        try
        {
            JPakeParticipant restarted = PakeProtocol.CreateParticipant(pending.WinParticipantId, pending.Pin);
            JPakeRound1Payload retryRound1 = restarted.CreateRound1PayloadToSend();
            pending.Pake = restarted;
            pending.ServerRound1 = retryRound1;
            pending.ServerRound2 = null;

            return new PairingCompletion(
                Success: false,
                Reason: $"Incorrect PIN. {Remaining(pending)} attempt(s) remaining.",
                RemainingAttempts: Remaining(pending),
                WinProofBase64: "",
                ServerRound3: null,
                RetryRound1: PakeProtocol.ToWire(retryRound1),
                GrantedCapabilities: Array.Empty<string>());
        }
        catch (Exception ex)
        {
            RemovePending(requestId);
            return Failure($"Pairing exchange could not be restarted: {ex.Message}", 0);
        }
    }

    private static PairingCompletion Failure(string reason, int remaining) =>
        new(false, reason, remaining, "", null, null, Array.Empty<string>());

    private static int Remaining(PendingPairing pending) =>
        Math.Max(0, MaxFailedAttempts - pending.FailedAttempts);

    private bool IsExpired(PendingPairing pending) =>
        DateTime.UtcNow - pending.CreatedUtc > TimeSpan.FromSeconds(ExpirationSeconds);

    public void CancelRequest(string requestId)
    {
        if (_pending.TryRemove(requestId, out var pending))
        {
            _grantedCapabilities.TryRemove(requestId, out _);
            _logger.Info($"PairingManager: Cancelled pairing request '{requestId}' for '{pending.DisplayName}'.");
        }
    }

    internal static IReadOnlyList<string> ParseRequestedSensitiveCapabilities(string? advertisedCapabilities)
    {
        if (string.IsNullOrWhiteSpace(advertisedCapabilities)) return Array.Empty<string>();

        var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in advertisedCapabilities.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (SensitiveCapabilities.Contains(part, StringComparer.OrdinalIgnoreCase))
            {
                requested.Add(part.ToUpperInvariant());
            }
        }
        return requested.ToArray();
    }

    internal static IReadOnlyList<string> ResolveGrantedCapabilities(string? advertisedCapabilities, IReadOnlyList<string> approvedSensitive)
    {
        var requested = ParseRequestedSensitiveCapabilities(advertisedCapabilities);
        var approved = approvedSensitive
            .Where(c => requested.Contains(c, StringComparer.OrdinalIgnoreCase))
            .ToList();

        return SafeCapabilities
            .Concat(approved)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static byte[] ComputeServerProof(byte[] authKey, byte[] winSpki, byte[] phoneSpki)
    {
        using var mac = new HMACSHA256(authKey);
        using var ms = new MemoryStream();
        ms.Write(Encoding.UTF8.GetBytes("SERVER-OK"));
        ms.Write(authKey);
        ms.Write(winSpki);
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
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch
        {
            return false;
        }
    }

    private void CleanupExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var kvp in _pending)
        {
            if ((now - kvp.Value.CreatedUtc).TotalSeconds > ExpirationSeconds)
            {
                RemovePending(kvp.Key);
            }
        }
    }

    private void RemovePending(string requestId)
    {
        _pending.TryRemove(requestId, out _);
        _grantedCapabilities.TryRemove(requestId, out _);
    }

    internal bool IsSourceThrottled(string source, string? deviceIdentity = null) => _throttleStore.IsThrottled(source, deviceIdentity);

    internal void RecordSourceFailure(string source, string? deviceIdentity = null) => _throttleStore.RecordFailure(source, deviceIdentity);

    private static (PendingPairing, HandshakeResponse, byte[]) RejectPairing(
        string winDeviceId, string winDeviceName, string winSpkiBase64, string winCapabilities,
        string reason = "")
    {
        var errResp = new HandshakeResponse
        {
            DeviceId = winDeviceId,
            DeviceName = winDeviceName,
            PublicKey = winSpkiBase64,
            Status = HandshakeStatus.PairingDenied,
            Capabilities = winCapabilities,
            Pqc = false,
            RequestId = "",
            Commitment = "",
            Reason = reason
        };
        return (new PendingPairing(), errResp, JsonSerializer.SerializeToUtf8Bytes(errResp));
    }

    private IReadOnlyList<string> PromptForSensitiveCapabilities(IReadOnlyList<string> requested)
    {
        if (requested.Count == 0) return Array.Empty<string>();

        try
        {
            uint activeSession = WTSGetActiveConsoleSessionId();
            if (activeSession == 0xFFFFFFFF) return Array.Empty<string>();

            string title = "Tether — App Access Request";
            string message =
                $"The phone is requesting these advanced permissions:\n\n  {string.Join(", ", requested)}\n\n" +
                "Grant advanced access?";

            bool shown = WTSSendMessage(
                IntPtr.Zero,
                activeSession,
                title,
                (uint)(title.Length * sizeof(char)),
                message,
                (uint)(message.Length * sizeof(char)),
                0x00000004 | 0x00000020 /* MB_YESNO | MB_ICONWARNING */,
                90,
                out uint response,
                true);

            // Fail closed: no interactive confirmation means no sensitive grants.
            if (!shown || response != 6 /* IDYES */) return Array.Empty<string>();
            return requested;
        }
        catch (Exception ex)
        {
            _logger.Warning($"PairingManager: Capability approval prompt failed: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    private readonly SemaphoreSlim _pairingPromptGate = new(1, 1);

    private void ShowSecurePairingPrompt(string phoneDisplayName, string pin)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await _pairingPromptGate.WaitAsync();
                try
                {
                    uint activeSession = WTSGetActiveConsoleSessionId();
                    if (activeSession != 0xFFFFFFFF)
                    {
                        string safeDisplayName = SanitizeUiDisplayName(phoneDisplayName);
                        string title = "Tether — Device Pairing";
                        string message = $"Pairing Request from {safeDisplayName}\n\nEnter this 6-digit PIN on your phone:\n\n      {pin}      \n";
                        WTSSendMessage(
                            IntPtr.Zero,
                            activeSession,
                            title,
                            (uint)(title.Length * sizeof(char)),
                            message,
                            (uint)(message.Length * sizeof(char)),
                            0x00000040 /* MB_OK | MB_ICONINFORMATION */,
                            60,
                            out _,
                            false);
                    }
                }
                finally
                {
                    _pairingPromptGate.Release();
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"Failed to show secure pairing dialog: {ex.Message}");
            }
        });
    }

    private static string SanitizeUiDisplayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Unknown Device";
        string cleaned = new string(name.Where(c => !char.IsControl(c)).Take(64).ToArray()).Trim();
        return cleaned.Length == 0 ? "Unknown Device" : cleaned;
    }
}
