using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
<<<<<<< HEAD
=======
using System.Collections.Generic;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
<<<<<<< HEAD
=======
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.Protocol;
using Tether.CommunicationService.Security;
using Tether.EventBus;
using Tether.Shared.Events;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Pairing;

public sealed class PendingPairing
{
    public string RequestId { get; init; } = "";
    public string PhoneFingerprint { get; init; } = "";
    public string PhoneSpkiBase64 { get; init; } = "";
    public byte[] PhoneSpkiDer { get; init; } = Array.Empty<byte>();
    public string DisplayName { get; init; } = "";
    public string Pin { get; init; } = "";
<<<<<<< HEAD
    public byte[] TranscriptHash { get; init; } = Array.Empty<byte>();
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public int FailedAttempts { get; set; } = 0;
}

=======
    public string Source { get; init; } = "";
    public byte[] TranscriptHash { get; init; } = Array.Empty<byte>();
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public int FailedAttempts { get; set; } = 0;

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
    string[] GrantedCapabilities);

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
<<<<<<< HEAD
    public const int MaxFailedAttempts = 3;
    private const int ExpirationSeconds = 120;
=======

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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly WindowsIdentity _identity;
    private readonly DeviceManager _deviceManager;
    private readonly ConcurrentDictionary<string, PendingPairing> _pending = new(StringComparer.OrdinalIgnoreCase);
<<<<<<< HEAD
=======
    private readonly ConcurrentDictionary<string, (int Count, DateTime WindowStart)> _failuresBySource = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _failureTrackingGate = new();
    private readonly object _pendingCreationGate = new();
    private readonly Dictionary<string, int> _pendingReservationsByPhone = new(StringComparer.OrdinalIgnoreCase);
    private int _pendingCreationReservations;

    /// <summary>
    /// Prompts the interactive user for the sensitive capabilities a phone requested and returns
    /// the approved subset. Tests replace this with a deterministic delegate.
    /// </summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<string>> CapabilityApprover { get; set; }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

    public PairingManager(IEventBus eventBus, ITetherLogger logger, WindowsIdentity identity, DeviceManager deviceManager)
    {
        _eventBus = eventBus;
        _logger = logger;
        _identity = identity;
        _deviceManager = deviceManager;
<<<<<<< HEAD
=======
        CapabilityApprover = PromptForSensitiveCapabilities;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    public (PendingPairing pending, HandshakeResponse response, byte[] responseBytes) CreatePairingResponse(
        string winDeviceId,
        string winDeviceName,
        string winSpkiBase64,
        string winCapabilities,
        string phoneSpkiBase64,
        string phoneDisplayName,
<<<<<<< HEAD
        byte[] initBytes)
    {
        // Evict expired requests
        var expiredKeys = _pending
            .Where(kvp => (DateTime.UtcNow - kvp.Value.CreatedUtc).TotalSeconds > ExpirationSeconds)
            .Select(kvp => kvp.Key)
            .ToList();
        foreach (var key in expiredKeys)
        {
            _pending.TryRemove(key, out _);
        }
=======
        byte[] initBytes,
        string phoneCapabilities = "",
        string source = "",
        string pakeVersion = "")
    {
        CleanupExpired();
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

        byte[] phoneSpkiDer = Convert.FromBase64String(phoneSpkiBase64);
        string phoneFingerprint = Trust.TrustStore.ComputeFingerprintOrNull(phoneSpkiBase64)
            ?? throw new ArgumentException("Invalid phone public key base64.", nameof(phoneSpkiBase64));

<<<<<<< HEAD
        int existingFromSamePhone = _pending.Values.Count(p => string.Equals(p.PhoneFingerprint, phoneFingerprint, StringComparison.OrdinalIgnoreCase));
        if (existingFromSamePhone >= 2)
        {
            _logger.Warning($"PairingManager: Client {phoneFingerprint} exceeded max pending pairing requests ({existingFromSamePhone}/2). Rejecting request.");
            var errResp = new HandshakeResponse
            {
                DeviceId = winDeviceId,
                DeviceName = winDeviceName,
                PublicKey = winSpkiBase64,
                Status = HandshakeStatus.PairingDenied,
                Capabilities = winCapabilities,
                Pqc = false,
                RequestId = "",
                Commitment = ""
            };
            byte[] errBytes = JsonSerializer.SerializeToUtf8Bytes(errResp);
            return (new PendingPairing(), errResp, errBytes);
        }

        if (_pending.Count >= 32)
        {
            _logger.Warning($"PairingManager: Max pending pairing requests reached ({_pending.Count}/32). Rejecting new request from '{phoneDisplayName}'.");
            var errResp = new HandshakeResponse
            {
                DeviceId = winDeviceId,
                DeviceName = winDeviceName,
                PublicKey = winSpkiBase64,
                Status = HandshakeStatus.PairingDenied,
                Capabilities = winCapabilities,
                Pqc = false,
                RequestId = "",
                Commitment = ""
            };
            byte[] errBytes = JsonSerializer.SerializeToUtf8Bytes(errResp);
            return (new PendingPairing(), errResp, errBytes);
        }

        string requestId = Guid.NewGuid().ToString("N");

        int pinNum = RandomNumberGenerator.GetInt32(100000, 1000000);
        string pin = pinNum.ToString("D6");

        // FIX TETH-001: Do NOT transmit a PIN hash/commitment over the wire.
        // Leaving Commitment empty completely removes the offline oracle.
=======
        // Refuse to downgrade to the legacy PBKDF2 PIN proof. Older clients see PAIRING_DENIED
        // with an update message; already-paired devices are unaffected by this path.
        if (!string.Equals(pakeVersion, PakeProtocol.Version, StringComparison.Ordinal))
        {
            _logger.Warning($"PairingManager: Rejecting pairing request without {PakeProtocol.Version} PAKE support.");
            return RejectPairing(winDeviceId, winDeviceName, winSpkiBase64, winCapabilities,
                "This PC requires a secure PAKE pairing exchange. Update the Tether app and try again.");
        }

        if (IsSourceThrottled(source))
        {
            _logger.Warning($"PairingManager: Source '{source}' is throttled after repeated pairing failures. Rejecting request.");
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
                return RejectPairing(winDeviceId, winDeviceName, winSpkiBase64, winCapabilities);
            }

            if (_pending.Count + _pendingCreationReservations >= MaxPendingGlobal)
            {
                _logger.Warning($"PairingManager: Max pending pairing requests reached ({_pending.Count + _pendingCreationReservations}/{MaxPendingGlobal}). Rejecting new request from '{phoneDisplayName}'.");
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

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        var respPayload = new HandshakeResponse
        {
            DeviceId = winDeviceId,
            DeviceName = winDeviceName,
            PublicKey = winSpkiBase64,
            Status = HandshakeStatus.PairingPending,
            Capabilities = winCapabilities,
            Pqc = false,
            RequestId = requestId,
<<<<<<< HEAD
            Commitment = ""
=======
            Commitment = "",
            PairingProtocol = PakeProtocol.Version,
            PakeRound1 = PakeProtocol.ToWire(serverRound1),
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        };

        byte[] respBytes = JsonSerializer.SerializeToUtf8Bytes(respPayload);

        byte[] transcriptHash;
        using (var sha = SHA512.Create())
        {
            var combined = new byte[initBytes.Length + respBytes.Length];
            Buffer.BlockCopy(initBytes, 0, combined, 0, initBytes.Length);
            Buffer.BlockCopy(respBytes, 0, combined, initBytes.Length, respBytes.Length);
            transcriptHash = sha.ComputeHash(combined);
        }

<<<<<<< HEAD
=======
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

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        var pending = new PendingPairing
        {
            RequestId = requestId,
            PhoneFingerprint = phoneFingerprint,
            PhoneSpkiBase64 = phoneSpkiBase64,
            PhoneSpkiDer = phoneSpkiDer,
            DisplayName = phoneDisplayName,
            Pin = pin,
<<<<<<< HEAD
            TranscriptHash = transcriptHash,
            CreatedUtc = DateTime.UtcNow,
            FailedAttempts = 0
        };

        _pending[requestId] = pending;

        // FIX TETH-011: Do NOT write the PIN to disk or plaintext logs.
        _logger.Info($"PairingManager: Generated pairing request {requestId} for phone '{phoneDisplayName}' ({phoneFingerprint}).");

        // TETHER-2026-005: Do NOT broadcast cleartext PIN over IPC event bus.
=======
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

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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

<<<<<<< HEAD
        // Display PIN directly to the user on active console desktop via secure WTSSendMessage
        ShowSecurePairingPrompt(phoneDisplayName, pin);

        return (pending, respPayload, respBytes);
    }

    public bool TryVerifyPhoneProof(string requestId, string presentedProofBase64, out string winProofBase64, out PendingPairing? pending)
    {
        winProofBase64 = "";
        pending = null;

        if (string.IsNullOrEmpty(requestId) || string.IsNullOrEmpty(presentedProofBase64))
            return false;

        if (!_pending.TryGetValue(requestId, out pending))
        {
            _logger.Warning($"PairingManager: Unknown or expired requestId '{requestId}'.");
            return false;
        }

        if (DateTime.UtcNow - pending.CreatedUtc > TimeSpan.FromSeconds(ExpirationSeconds))
        {
            _logger.Warning($"PairingManager: Pairing request '{requestId}' expired.");
            _pending.TryRemove(requestId, out _);
            return false;
        }

        byte[] proofPayload;
        try { proofPayload = Convert.FromBase64String(presentedProofBase64); }
        catch
        {
            _logger.Warning($"PairingManager: Malformed proof base64 for '{requestId}'.");
            return false;
        }

        // Unpack payload: len(authKey) || authKey || len(signature) || signature
        if (!TryUnpackProof(proofPayload, out byte[] presentedAuthKey, out byte[] signature))
        {
            pending.FailedAttempts++;
            _logger.Warning($"PairingManager: Proof payload framing invalid for '{requestId}'.");
            return false;
        }

        byte[] winSpkiDer = _identity.GetPublicKeySpkiDer();
        byte[] expectedAuthKey = ComputeAuthKey(pending.Pin, pending.TranscriptHash, requestId, winSpkiDer, pending.PhoneSpkiDer);

        // 1. Verify PIN proof
        bool isPinMatch = CryptographicOperations.FixedTimeEquals(expectedAuthKey, presentedAuthKey);
        if (!isPinMatch)
        {
            pending.FailedAttempts++;
            _logger.Warning($"PairingManager: Invalid PIN proof for '{requestId}' (Attempt {pending.FailedAttempts}/{MaxFailedAttempts}).");

            if (pending.FailedAttempts >= MaxFailedAttempts)
            {
                _logger.Error($"PairingManager: Max failed attempts reached for '{requestId}'. Invalidating pairing request.");
                _pending.TryRemove(requestId, out _);
            }
            return false;
        }

        // 2. Verify asymmetric signature from phone private key
        if (!VerifyPhoneSignature(pending.PhoneSpkiBase64, expectedAuthKey, signature))
        {
            pending.FailedAttempts++;
            _logger.Warning($"PairingManager: Phone private key signature verification failed for '{requestId}'.");
            if (pending.FailedAttempts >= MaxFailedAttempts)
            {
                _pending.TryRemove(requestId, out _);
            }
            return false;
        }

        // 3. Promote trusted device
        _deviceManager.PromoteToPaired(
            pending.PhoneFingerprint,
            pending.DisplayName,
            pending.PhoneSpkiBase64,
            new[] { "CLIPBOARD", "FILES", "NOTIFICATIONS", "MEDIA", "TERMINAL", "POWER_ELEVATED", "INPUT", "WINDOWS_ADMIN", "APP_MANAGEMENT", "AUTOMATION" });

        // 4. Construct mutual server proof
        byte[] winProof = ComputeServerProof(pending.Pin, expectedAuthKey, winSpkiDer, pending.PhoneSpkiDer);
        winProofBase64 = Convert.ToBase64String(winProof);

        _pending.TryRemove(requestId, out _);
        _logger.Info($"PairingManager: Pairing request '{requestId}' successfully verified! Phone '{pending.DisplayName}' pinned.");
        return true;
    }

=======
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
            if (IsExpired(pending))
            {
                RemovePending(requestId);
                reason = "Pairing request expired";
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
        string phoneSignatureBase64)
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
                return Failure("Pairing request expired", 0);
            }

            if (pending.Pake == null || pending.ServerRound2 == null)
            {
                return Failure("Pairing PAKE state is unavailable", Remaining(pending));
            }

            if (!string.Equals(clientRound2.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal) ||
                (clientRound3 != null &&
                 !string.Equals(clientRound3.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal)))
            {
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
                return Failure("Malformed phone pairing signature", Remaining(pending));
            }

            if (!VerifyPhoneSignature(pending.PhoneSpkiBase64, authKey, signature))
            {
                RecordSourceFailure(pending.Source);
                return Failure("Phone identity signature verification failed", Remaining(pending));
            }

            string[] granted = _grantedCapabilities.TryGetValue(requestId, out var caps)
                ? caps
                : SafeCapabilities.ToArray();

            _deviceManager.PromoteToPaired(
                pending.PhoneFingerprint,
                pending.DisplayName,
                pending.PhoneSpkiBase64,
                granted);

            byte[] winProof = ComputeServerProof(authKey, _identity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
            string winProofBase64 = Convert.ToBase64String(winProof);
            CryptographicOperations.ZeroMemory(authKey);

            RemovePending(requestId);
            _logger.Info($"PairingManager: Pairing request '{requestId}' successfully verified with {PakeProtocol.Version}.");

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

            return new PairingCompletion(
                Success: true,
                Reason: "OK",
                RemainingAttempts: 0,
                WinProofBase64: winProofBase64,
                ServerRound3: PakeProtocol.ToWire(serverRound3),
                RetryRound1: null,
                GrantedCapabilities: granted);
        }
    }

    private PairingCompletion WrongPinOrInvalidExchange(PendingPairing pending, string requestId)
    {
        pending.FailedAttempts++;
        RecordSourceFailure(pending.Source);
        _logger.Warning($"PairingManager: PAKE key confirmation failed for '{requestId}' (Attempt {pending.FailedAttempts}/{MaxFailedAttempts}).");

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

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    public void CancelRequest(string requestId)
    {
        if (_pending.TryRemove(requestId, out var pending))
        {
<<<<<<< HEAD
=======
            _grantedCapabilities.TryRemove(requestId, out _);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            _logger.Info($"PairingManager: Cancelled pairing request '{requestId}' for '{pending.DisplayName}'.");
        }
    }

<<<<<<< HEAD
    private static byte[] ComputeAuthKey(string pin, byte[] transcriptHash, string requestId, byte[] winSpki, byte[] phoneSpki)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(pin.Trim()));
        byte[] label = Encoding.UTF8.GetBytes("TETHER-PAIRING-v2");
        byte[] reqIdBytes = Encoding.UTF8.GetBytes(requestId);

        using var ms = new MemoryStream();
        ms.Write(label);
        ms.Write(transcriptHash);
        ms.Write(reqIdBytes);
        ms.Write(winSpki);
        ms.Write(phoneSpki);

        return hmac.ComputeHash(ms.ToArray());
    }

    private static byte[] ComputeServerProof(string pin, byte[] authKey, byte[] winSpki, byte[] phoneSpki)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(pin.Trim()));
        byte[] label = Encoding.UTF8.GetBytes("SERVER-OK");

        using var ms = new MemoryStream();
        ms.Write(label);
        ms.Write(authKey);
        ms.Write(winSpki);
        ms.Write(phoneSpki);

        return hmac.ComputeHash(ms.ToArray());
    }

    private static bool TryUnpackProof(byte[] payload, out byte[] authKey, out byte[] signature)
    {
        authKey = Array.Empty<byte>();
        signature = Array.Empty<byte>();

        if (payload.Length < 8) return false;

        int authKeyLen = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, 4));
        if (authKeyLen <= 0 || payload.Length < 4 + authKeyLen + 4) return false;

        authKey = new byte[authKeyLen];
        Buffer.BlockCopy(payload, 4, authKey, 0, authKeyLen);

        int sigOffset = 4 + authKeyLen;
        int sigLen = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(sigOffset, 4));
        if (sigLen <= 0 || payload.Length < sigOffset + 4 + sigLen) return false;

        signature = new byte[sigLen];
        Buffer.BlockCopy(payload, sigOffset + 4, signature, 0, sigLen);

        return true;
=======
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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
<<<<<<< HEAD
    public bool TryGetPin(string requestId, out string pin)
    {
        pin = "";
        if (!string.IsNullOrEmpty(requestId) && _pending.TryGetValue(requestId, out var pending))
        {
            pin = pending.Pin;
            return true;
        }
        return false;
=======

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

        foreach (var kvp in _failuresBySource)
        {
            if (now - kvp.Value.WindowStart > SourceFailureWindow)
            {
                _failuresBySource.TryRemove(kvp.Key, out _);
            }
        }
    }

    private void RemovePending(string requestId)
    {
        _pending.TryRemove(requestId, out _);
        _grantedCapabilities.TryRemove(requestId, out _);
    }

    internal bool IsSourceThrottled(string source)
    {
        if (string.IsNullOrEmpty(source)) return false;

        lock (_failureTrackingGate)
        {
            PurgeExpiredSourceFailuresLocked(DateTime.UtcNow);
            if (_failuresBySource.TryGetValue(source, out var window))
            {
                return window.Count >= MaxFailuresPerSource;
            }

            // When the bounded source table is full, fail closed for new sources rather than
            // evicting a live throttle record and allowing an attacker to rotate addresses.
            return _failuresBySource.Count >= MaxTrackedFailureSources;
        }
    }

    internal void RecordSourceFailure(string source)
    {
        if (string.IsNullOrEmpty(source)) return;

        lock (_failureTrackingGate)
        {
            var now = DateTime.UtcNow;
            PurgeExpiredSourceFailuresLocked(now);

            if (!_failuresBySource.TryGetValue(source, out var existing))
            {
                if (_failuresBySource.Count >= MaxTrackedFailureSources) return;
                _failuresBySource[source] = (1, now);
                return;
            }

            _failuresBySource[source] = now - existing.WindowStart > SourceFailureWindow
                ? (1, now)
                : (existing.Count + 1, existing.WindowStart);
        }
    }

    private void PurgeExpiredSourceFailuresLocked(DateTime now)
    {
        foreach (var entry in _failuresBySource)
        {
            if (now - entry.Value.WindowStart > SourceFailureWindow)
                _failuresBySource.TryRemove(entry.Key, out _);
        }
    }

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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
                        string title = "Tether — Device Pairing";
                        string message = $"Pairing Request from {phoneDisplayName}\n\nEnter this 6-digit PIN on your phone:\n\n      {pin}      \n";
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
<<<<<<< HEAD
                            true);
=======
                            false);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
<<<<<<< HEAD

=======
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
}
