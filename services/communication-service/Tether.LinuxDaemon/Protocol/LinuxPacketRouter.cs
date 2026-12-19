using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Capabilities;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.FileTransfer;
using Tether.LinuxDaemon.Input;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Sessions;
using Tether.LinuxDaemon.Terminal;
using Tether.LinuxDaemon.Transport;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.Protocol;

public sealed class LinuxPacketRouter
{
    private readonly LinuxSessionManager _sessionManager;
    private readonly LinuxTokenStore _tokenStore;
    private readonly LinuxUinputInjector _inputInjector;
    private readonly LinuxTerminalManager _terminalManager;
    private readonly LinuxAdminManager _adminManager;
    private readonly LinuxPamAuthServer _pamServer;
    private readonly ITetherLogger _logger;
    private readonly LinuxTrustStore? _trustStore;
    private readonly LinuxDaemonConfig? _config;
    private readonly LinuxUnlockAuthorizationService _unlockAuthorization = new();
    private readonly AttestationChallengeStore _attestationChallenges = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenUnlockEnrollments = new(StringComparer.Ordinal);

    private bool EffectiveDevelopmentMode => BuildProfile.IsDevelopmentBuild && (_config?.AllowDevelopmentPairing ?? false);

    public bool RequireRemoteAttestation { get; set; } = true;
    private AndroidAttestationPolicy? _attestationPolicyOverride;
    public AndroidAttestationPolicy AttestationPolicy
    {
        // Refresh the cached Google status list when its HTTP cache window expires.
        // Tests and managed deployments may still inject an explicit policy override.
        get => _attestationPolicyOverride ?? (EffectiveDevelopmentMode
            ? AndroidAttestationPolicy.LoadForDevelopment()
            : AndroidAttestationPolicy.LoadFromEnvironment());
        set => _attestationPolicyOverride = value ?? throw new ArgumentNullException(nameof(value));
    }

    private bool IsAttestationSatisfiedForSensitiveOp(LinuxSession session)
    {
        if (session.Attestation.HasFailed) return false;
        return !RequireRemoteAttestation || session.Attestation.IsCurrentlyValid();
    }

    private static bool RequiresRemoteAttestation(string frameType)
    {
        if (frameType is "COMMAND_EXECUTE" or "FILE_TRANSFER_TOKEN_REQUEST" or
            "TERMINAL_START" or "TERMINAL_INPUT" or "TERMINAL_CLOSE" or "TERMINAL_LIST")
            return false; // These routes enforce attestation with their protocol-specific response.
        if (frameType.StartsWith("UNLOCK_", StringComparison.Ordinal) ||
            frameType.StartsWith("APP_", StringComparison.Ordinal) ||
            frameType.StartsWith("WINDOW_", StringComparison.Ordinal) ||
            frameType.StartsWith("ADMIN_", StringComparison.Ordinal) ||
            frameType.StartsWith("BATTERY_", StringComparison.Ordinal) ||
            frameType.StartsWith("HARDWARE_SPECS_", StringComparison.Ordinal) ||
            frameType.StartsWith("POWER_PLANS_", StringComparison.Ordinal) ||
            frameType.StartsWith("SET_POWER_", StringComparison.Ordinal) ||
            frameType.StartsWith("PRINTERS_", StringComparison.Ordinal) ||
            frameType.StartsWith("USB_DEVICES_", StringComparison.Ordinal) ||
            frameType.StartsWith("SERVICES_", StringComparison.Ordinal) ||
            frameType.StartsWith("SERVICE_", StringComparison.Ordinal) ||
            frameType.StartsWith("UPDATES_", StringComparison.Ordinal) ||
            frameType.StartsWith("AUDIO_", StringComparison.Ordinal) ||
            frameType.StartsWith("MIC_", StringComparison.Ordinal) ||
            frameType.StartsWith("SET_", StringComparison.Ordinal) ||
            frameType.StartsWith("GET_", StringComparison.Ordinal) ||
            frameType is "LAPTOP_STATE_GET" or "GENERATE_BATTERY_REPORT" or "CONTROL_SERVICE" or "CHECK_UPDATES" or "GET_RUNNING_WINDOWS" or "GET_INSTALLED_APPS")
            return true;
        return false;
    }

    private static bool IsAllowedBeforeCommit(string frameType) => frameType is
        "PING" or "PONG" or
        "ATTESTATION_CHALLENGE_REQUEST" or "ATTESTATION_RESPONSE" or
        "PAIRING_COMMIT_ACK" or "PAIRING_REJECTED";

    private sealed class InputRateBucket
    {
        public readonly object Gate = new();
        public int Count;
        public long WindowStartMs;
    }

    private const int MaxTrackedRateBuckets = 256;
    private const int MaxRecentCommandResults = 512;
    private readonly ConcurrentDictionary<string, InputRateBucket> _inputRateLimits = new();
    private readonly ConcurrentDictionary<string, (long TimestampMs, ConfirmCommand Result)> _recentCommandResults = new();

    public LinuxPacketRouter(
        LinuxSessionManager sessionManager,
        LinuxTokenStore tokenStore,
        LinuxUinputInjector inputInjector,
        LinuxTerminalManager terminalManager,
        LinuxAdminManager adminManager,
        LinuxPamAuthServer pamServer,
        ITetherLogger logger,
        LinuxTrustStore? trustStore = null,
        LinuxDaemonConfig? config = null)
    {
        _sessionManager = sessionManager;
        _tokenStore = tokenStore;
        _inputInjector = inputInjector;
        _terminalManager = terminalManager;
        _adminManager = adminManager;
        _pamServer = pamServer;
        _logger = logger;
        _trustStore = trustStore;
        _config = config;

        // Never leave modifier keys or mouse buttons held down after a phone disconnects.
        _sessionManager.SessionEnded += _ => _inputInjector.ReleaseAllHeld();

        // Wire terminal output streaming directly to the target device
        _terminalManager.OnOutputReceived = (sessionId, output, dir, ownerDeviceId) =>
        {
            var frameObj = new
            {
                type = "TERMINAL_OUTPUT",
                sessionId = sessionId,
                terminalId = sessionId,
                output = output,
                data = output,
                workingDir = dir,
                deviceId = ownerDeviceId
            };
            string json = JsonSerializer.Serialize(frameObj);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            _ = _sessionManager.SendRawFrameToDeviceAsync(ownerDeviceId, bytes);
        };

        // Wire terminal session exit notification to target device
        _terminalManager.OnSessionExited = (sessionId, ownerDeviceId) =>
        {
            var frameObj = new
            {
                type = "TERMINAL_SESSION_CLOSED",
                sessionId = sessionId,
                terminalId = sessionId,
                deviceId = ownerDeviceId,
                success = true,
                reason = "Process exited"
            };
            string json = JsonSerializer.Serialize(frameObj);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            _ = _sessionManager.SendRawFrameToDeviceAsync(ownerDeviceId, bytes);
        };
    }

    private bool CheckInputRateLimit(string sessionId, int maxEventsPerSec = 500)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_inputRateLimits.Count >= MaxTrackedRateBuckets && !_inputRateLimits.ContainsKey(sessionId))
        {
            foreach (var kv in _inputRateLimits)
            {
                bool stale;
                lock (kv.Value.Gate) stale = now - kv.Value.WindowStartMs > 10_000;
                if (stale) _inputRateLimits.TryRemove(kv.Key, out _);
            }
            if (_inputRateLimits.Count >= MaxTrackedRateBuckets) return false;
        }

        var bucket = _inputRateLimits.GetOrAdd(sessionId, _ => new InputRateBucket { Count = 0, WindowStartMs = now });
        lock (bucket.Gate)
        {
            if (now - bucket.WindowStartMs > 1000)
            {
                bucket.Count = 1;
                bucket.WindowStartMs = now;
                return true;
            }
            if (bucket.Count >= maxEventsPerSec) return false;
            bucket.Count++;
            return true;
        }
    }

    private void CleanupRecentCommandResults()
    {
        if (_recentCommandResults.Count <= MaxRecentCommandResults) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var kv in _recentCommandResults)
        {
            if (now - kv.Value.TimestampMs > 60_000)
                _recentCommandResults.TryRemove(kv.Key, out _);
        }
        if (_recentCommandResults.Count > MaxRecentCommandResults)
        {
            foreach (var kv in _recentCommandResults.OrderBy(k => k.Value.TimestampMs).Take(_recentCommandResults.Count - MaxRecentCommandResults))
                _recentCommandResults.TryRemove(kv.Key, out _);
        }
    }

    public async Task RouteFrameAsync(ReadOnlyMemory<byte> rawFrame, LinuxSession session, CancellationToken ct = default)
    {
        if (rawFrame.Length == 0) return;

        var span = rawFrame.Span;

        // 1. Synthetic Input binary packet (0x05) - requires authenticated session and INPUT capability
        if (span[0] == LinuxUinputInjector.PacketTypeInputEvent)
        {
            if (session.Device == null || session.HasPendingPairingCommit)
            {
                _logger.Warning($"LinuxPacketRouter: Dropped binary input from unauthenticated or pre-commit session [{session.SessionId}].");
                return;
            }

            if (!HasCapability(session.Device, "INPUT") || !IsAttestationSatisfiedForSensitiveOp(session))
            {
                _logger.Warning($"LinuxPacketRouter: Rejected binary input: device '{session.Device.Fingerprint}' lacks INPUT capability or failed attestation.");
                return;
            }

            if (span.Length < 2)
            {
                _logger.Warning($"LinuxPacketRouter: Truncated binary input packet ({span.Length} bytes).");
                return;
            }

            if (!CheckInputRateLimit(session.SessionId))
            {
                _logger.Warning($"LinuxPacketRouter: Input rate limit exceeded for session [{session.SessionId}].");
                return;
            }

            _inputInjector.Handle(span);
            return;
        }

        // 2. JSON frame
        if (span[0] != (byte)'{')
        {
            _logger.Warning($"LinuxPacketRouter: Unknown frame prefix 0x{span[0]:X2}. Frame ignored.");
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawFrame);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp))
            {
                return;
            }

            string type = typeProp.GetString() ?? "";
            string reqId = doc.RootElement.TryGetProperty("requestId", out var rProp) ? (rProp.GetString() ?? "") : "";
            string originalReqId = reqId;
            if (string.IsNullOrEmpty(reqId) || reqId.Length > 64)
            {
                reqId = Guid.NewGuid().ToString("N")[..8];
            }

            string deviceId = session.Device?.DeviceId ?? session.Device?.Fingerprint ?? "unknown-device";

            // Before pairing attestation + PAIRING_COMMIT_ACK succeed, only the narrow
            // handshake/attestation/commit frame set is permitted.
            if (session.HasPendingPairingCommit && !IsAllowedBeforeCommit(type))
            {
                _logger.Warning($"LinuxPacketRouter: Blocked pre-commit frame '{LinuxSecurityAudit.SafeIdentifier(type)}' on session [{session.SessionId}].");
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CONFIRM_ACTION",
                    requestId = reqId,
                    success = false,
                    reason = "Unauthorized: Pairing commit not completed"
                }, ct);
                return;
            }

            if (RequiresRemoteAttestation(type) && !IsAttestationSatisfiedForSensitiveOp(session))
            {
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CONFIRM_ACTION",
                    requestId = reqId,
                    success = false,
                    reason = "Remote hardware attestation required"
                }, ct);
                return;
            }

            switch (type)
            {
                case "UNLOCK_KEY_ENROLL_REQUEST":
                {
                    bool enrolled = false;
                    string reason = "Unlock key enrollment requires a paired device and a writable trust store.";
                    var device = session.Device;
                    if (device != null && !HasCapability(device, "POWER_ELEVATED"))
                    {
                        reason = "Unauthorized: Unlock key enrollment requires POWER_ELEVATED capability";
                    }
                    else if (device != null && _trustStore != null && !string.IsNullOrWhiteSpace(originalReqId) &&
                        LinuxUnlockAuthorizationService.IsValidUnlockPublicKey(
                            doc.RootElement.TryGetProperty("unlockPublicKey", out var keyProp) ? keyProp.GetString() ?? "" : "",
                            device.PublicKeySpkiBase64))
                    {
                        string unlockSpki = doc.RootElement.GetProperty("unlockPublicKey").GetString() ?? "";
                        string signatureB64 = doc.RootElement.TryGetProperty("signature", out var sigProp) ? sigProp.GetString() ?? "" : "";
                        string pqcSignatureB64 = doc.RootElement.TryGetProperty("pqcSignature", out var pqcEnrollProp) && pqcEnrollProp.ValueKind == JsonValueKind.String
                            ? pqcEnrollProp.GetString() ?? ""
                            : "";
                        long timestampMs = doc.RootElement.TryGetProperty("timestamp", out var tsProp) &&
                                           tsProp.TryGetInt64(out long parsedTs) ? parsedTs : 0;
                        DateTimeOffset timestamp;
                        bool fresh = false;
                        try
                        {
                            timestamp = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
                            fresh = timestampMs > 0 &&
                                Math.Abs((DateTimeOffset.UtcNow - timestamp).TotalSeconds) <= LinuxUnlockAuthorizationService.ProofMaxAge.TotalSeconds;
                        }
                        catch { }

                        if (!fresh)
                        {
                            reason = "Unlock key enrollment timestamp outside freshness window";
                        }
                        else
                        {
                            string enrollmentKey = device.Fingerprint + "\n" + originalReqId;
                            DateTimeOffset now = DateTimeOffset.UtcNow;
                            foreach (var expired in _seenUnlockEnrollments.Where(kv => now - kv.Value > TimeSpan.FromMinutes(2)).ToArray())
                                _seenUnlockEnrollments.TryRemove(expired.Key, out _);

                            byte[] transcript = Encoding.UTF8.GetBytes(
                                $"{LinuxUnlockAuthorizationService.EnrollTranscriptDomain}:{device.Fingerprint}:{originalReqId}:{unlockSpki}:{timestampMs}");
                            bool validSignature = false;
                            bool validPqcSignature = false;
                            try
                            {
                                if (signatureB64.Length <= 4096)
                                {
                                    validSignature = LinuxUnlockAuthorizationService.VerifyEcdsaSignature(
                                        device.PublicKeySpkiBase64,
                                        transcript,
                                        Convert.FromBase64String(signatureB64));
                                }
                                if (!string.IsNullOrWhiteSpace(pqcSignatureB64) && pqcSignatureB64.Length <= 8192 &&
                                    !string.IsNullOrWhiteSpace(device.PqcPublicKeyBase64))
                                {
                                    byte[] pqcSig = Convert.FromBase64String(pqcSignatureB64);
                                    try
                                    {
                                        validPqcSignature = MlDsa87Signature.Verify(
                                            Convert.FromBase64String(device.PqcPublicKeyBase64), transcript, pqcSig);
                                    }
                                    finally { CryptographicOperations.ZeroMemory(pqcSig); }
                                }
                            }
                            catch { }

                            if (!validSignature)
                            {
                                reason = "Unlock key enrollment identity signature verification failed";
                            }
                            else if (!validPqcSignature)
                            {
                                reason = "Unlock key enrollment ML-DSA-87 identity signature verification failed";
                            }
                            else if (_seenUnlockEnrollments.Count >= 512 ||
                                     !_seenUnlockEnrollments.TryAdd(enrollmentKey, now))
                            {
                                reason = "Unlock key enrollment request was replayed or the enrollment guard is full";
                            }
                            else if (_trustStore.SetUnlockPublicKey(device.Fingerprint, unlockSpki))
                            {
                                device.UnlockPublicKeySpkiBase64 = unlockSpki;
                                enrolled = true;
                                reason = "OK";
                            }
                            else
                            {
                                _seenUnlockEnrollments.TryRemove(enrollmentKey, out _);
                                reason = "Unlock key could not be persisted";
                            }
                        }
                    }
                    else if (device == null || _trustStore == null)
                    {
                        reason = "Unlock key enrollment requires an authenticated device and available trust store";
                    }
                    else if (string.IsNullOrWhiteSpace(originalReqId))
                    {
                        reason = "Unlock key enrollment request ID is missing";
                    }
                    else
                    {
                        reason = "Unlock key must be a distinct, well-formed P-256 public key";
                    }

                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "UNLOCK_KEY_ENROLL_RESPONSE",
                        requestId = reqId,
                        success = enrolled,
                        reason
                    }, ct);
                    break;
                }

                case "UNLOCK_CHALLENGE_REQUEST":
                {
                    var device = session.Device;
                    bool allowed = device != null &&
                        HasCapability(device, "POWER_ELEVATED") &&
                        !string.IsNullOrWhiteSpace(device.UnlockPublicKeySpkiBase64) &&
                        !string.IsNullOrWhiteSpace(originalReqId);
                    string? challenge = allowed
                        ? _unlockAuthorization.IssueChallenge(session.SessionId, device!.Fingerprint, originalReqId)
                        : null;
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "UNLOCK_CHALLENGE_RESPONSE",
                        requestId = reqId,
                        success = challenge != null,
                        challenge = challenge ?? "",
                        reason = challenge == null ? "A paired device with POWER_ELEVATED and an enrolled biometric unlock key is required" : "OK"
                    }, ct);
                    break;
                }

                case "PAIRING_COMMIT_ACK":
                {
                    bool canCommit = session.HasPendingPairingCommit &&
                                     !string.IsNullOrWhiteSpace(originalReqId) &&
                                     string.Equals(session.PendingPairingRequestId, originalReqId, StringComparison.Ordinal) &&
                                     IsAttestationSatisfiedForSensitiveOp(session);

                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "PAIRING_COMMIT_RESULT",
                        requestId = reqId,
                        success = canCommit,
                        reason = canCommit ? "OK" : "Pairing commit rejected (missing valid attestation or mismatched request)"
                    }, ct);

                    if (canCommit && session.CommitPendingPairing())
                    {
                        _logger.Info($"LinuxPacketRouter: Committed verified pairing for '{deviceId}' (requestId={reqId}).");
                    }
                    else
                    {
                        _logger.Warning($"LinuxPacketRouter: Rejected PAIRING_COMMIT_ACK for '{deviceId}' (hasPending={session.HasPendingPairingCommit}, reqMatch={string.Equals(session.PendingPairingRequestId, originalReqId, StringComparison.Ordinal)}, attested={IsAttestationSatisfiedForSensitiveOp(session)}).");
                        if (session.HasPendingPairingCommit)
                        {
                            session.CancelPendingPairing();
                            session.Abort("Pairing commit rejected");
                        }
                    }
                    break;
                }

                case "PAIRING_REJECTED":
                {
                    if (session.HasPendingPairingCommit)
                    {
                        _logger.Info($"LinuxPacketRouter: Client rejected pending pairing commit for '{deviceId}'; rolling back.");
                        session.CancelPendingPairing();
                        session.Abort("Pairing rejected by client");
                    }
                    break;
                }

                case "PING":
                    await session.WriteJsonFrameSafeAsync(new { type = "PONG", timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, ct);
                    break;

                case "PONG":
                    session.RecordPongReceived();
                    break;

                case "COMMAND_EXECUTE":
                    string command = doc.RootElement.TryGetProperty("command", out var cmdProp) ? (cmdProp.GetString() ?? "") : "";

                    if (session.Device == null)
                    {
                        _logger.Warning($"LinuxPacketRouter: Rejected '{command}' from unauthenticated session [{session.SessionId}].");
                        await session.WriteJsonFrameSafeAsync(new ConfirmCommand
                        {
                            Type = "CONFIRM_COMMAND",
                            RequestId = reqId,
                            ConfirmedCommand = command,
                            Success = false,
                            Reason = "Unauthorized: Session is not authenticated",
                            ErrorCode = "ERR_UNAUTHORIZED",
                            State = "REJECTED",
                            VolumeLevel = -1,
                            IsMuted = false,
                            BrightnessLevel = -1
                        }, ct);
                        break;
                    }

                    // Deduplicate retries, but scope the cache to the authenticated device so one
                    // device's request id can never be answered with another device's result.
                    string dedupKey = $"{session.Device.Fingerprint}:{reqId}";
                    CleanupRecentCommandResults();
                    if (_recentCommandResults.TryGetValue(dedupKey, out var existingResult))
                    {
                        _logger.Info($"LinuxPacketRouter: Returning deduplicated cached result for reqId '{reqId}' ({command}).");
                        await session.WriteJsonFrameSafeAsync(existingResult.Result, ct);
                        break;
                    }

                    if (!IsRecognizedHardwareCommand(command))
                    {
                        _logger.Warning($"LinuxPacketRouter: Unsupported hardware command '{command}'.");
                        var unsuppConfirm = new ConfirmCommand
                        {
                            Type = "CONFIRM_COMMAND",
                            RequestId = reqId,
                            ConfirmedCommand = command,
                            Success = false,
                            Reason = $"Unsupported command '{command}'",
                            ErrorCode = "ERR_UNSUPPORTED",
                            State = "FAILED",
                            VolumeLevel = -1,
                            IsMuted = false,
                            BrightnessLevel = -1
                        };
                        await session.WriteJsonFrameSafeAsync(unsuppConfirm, ct);
                        break;
                    }

                    string reqCap = MapCommandToCapability(command);
                    if (!HasCapability(session.Device, reqCap))
                    {
                        _logger.Warning($"LinuxPacketRouter: Rejected '{command}' - device '{deviceId}' lacks capability '{reqCap}'.");
                        var rejConfirm = new ConfirmCommand
                        {
                            Type = "CONFIRM_COMMAND",
                            RequestId = reqId,
                            ConfirmedCommand = command,
                            Success = false,
                            Reason = $"Unauthorized: Device lacks {reqCap} capability",
                            ErrorCode = "ERR_UNAUTHORIZED",
                            State = "REJECTED",
                            VolumeLevel = -1,
                            IsMuted = false,
                            BrightnessLevel = -1
                        };
                        await session.WriteJsonFrameSafeAsync(rejConfirm, ct);
                        break;
                    }

                    if (!IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new ConfirmCommand
                        {
                            Type = "CONFIRM_COMMAND",
                            RequestId = reqId,
                            ConfirmedCommand = command,
                            Success = false,
                            Reason = "Remote hardware attestation required",
                            ErrorCode = "ERR_ATTESTATION_REQUIRED",
                            State = "REJECTED",
                            VolumeLevel = -1,
                            IsMuted = false,
                            BrightnessLevel = -1
                        }, ct);
                        break;
                    }

                    string normalizedQueryCommand = command.Trim().ToLowerInvariant();
                    if (normalizedQueryCommand is "laptop_state_get" or "get_laptop_state")
                    {
                        var liveState = LinuxLaptopStateCollector.GetLaptopState(_logger);
                        await session.WriteJsonFrameSafeAsync(liveState, ct);
                        break;
                    }

                    if (string.Equals(command.Trim(), "unlock", StringComparison.OrdinalIgnoreCase))
                    {
                        string challenge = doc.RootElement.TryGetProperty("unlockChallenge", out var ucProp) ? ucProp.GetString() ?? "" : "";
                        string proof = doc.RootElement.TryGetProperty("unlockProof", out var upProp) ? upProp.GetString() ?? "" : "";
                        string pqcProof = doc.RootElement.TryGetProperty("pqcUnlockProof", out var pupProp) ? pupProp.GetString() ?? "" : "";
                        long timestamp = doc.RootElement.TryGetProperty("timestamp", out var utsProp) &&
                                         utsProp.TryGetInt64(out long unlockTs) ? unlockTs : 0;

                        string unlockReason = "Unlock request ID is missing";
                        bool authorized = !string.IsNullOrWhiteSpace(originalReqId) &&
                            _unlockAuthorization.TryAuthorize(
                                session.SessionId,
                                session.Device.Fingerprint,
                                originalReqId,
                                challenge,
                                proof,
                                timestamp,
                                session.Device.UnlockPublicKeySpkiBase64,
                                session.Device.PublicKeySpkiBase64,
                                session.Device.PqcPublicKeyBase64,
                                pqcProof,
                                out unlockReason);

                        if (!authorized)
                        {
                            await session.WriteJsonFrameSafeAsync(new ConfirmCommand
                            {
                                Type = "CONFIRM_COMMAND",
                                RequestId = reqId,
                                ConfirmedCommand = command,
                                Success = false,
                                Reason = $"Unlock authorization failed: {unlockReason}",
                                ErrorCode = "ERR_UNAUTHORIZED",
                                State = "REJECTED",
                                VolumeLevel = -1,
                                IsMuted = false,
                                BrightnessLevel = -1
                            }, ct);
                            break;
                        }
                    }

                    // Re-validate authorization immediately before execution to eliminate TOCTOU races
                    // if capabilities or attestation were revoked while unlock validation ran.
                    if (session.Device == null || !HasCapability(session.Device, reqCap) || !IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new ConfirmCommand
                        {
                            Type = "CONFIRM_COMMAND",
                            RequestId = reqId,
                            ConfirmedCommand = command,
                            Success = false,
                            Reason = "Authorization or attestation revoked prior to execution",
                            ErrorCode = "ERR_UNAUTHORIZED",
                            State = "REJECTED",
                            VolumeLevel = -1,
                            IsMuted = false,
                            BrightnessLevel = -1
                        }, ct);
                        break;
                    }

                    string? targetUser = doc.RootElement.TryGetProperty("targetUser", out var tuProp) ? tuProp.GetString()
                        : (doc.RootElement.TryGetProperty("user", out var uProp) ? uProp.GetString() : null);
                    string deviceFp = session.Device?.Fingerprint ?? "";
                    bool ok = LinuxHardwareExecutor.ExecuteCommand(command, _logger, _pamServer, out int vol, deviceFp, targetUser);
                    bool isMuted = false;
                    int bri = -1;
                    int finalVol = vol;

                    string lowerCmd = command.Trim().ToLowerInvariant();
                    if (lowerCmd.Contains("volume") || lowerCmd.Contains("vol") || lowerCmd.Contains("mute"))
                    {
                        isMuted = LinuxHardwareExecutor.GetSystemMute(_logger) ?? false;
                        finalVol = vol >= 0 ? vol : LinuxHardwareExecutor.GetSystemVolumeLevel(_logger);
                    }
                    else if (lowerCmd.Contains("bright"))
                    {
                        bri = LinuxHardwareExecutor.GetBrightnessLevel(_logger);
                    }

                    var confirm = new ConfirmCommand
                    {
                        Type = "CONFIRM_COMMAND",
                        RequestId = reqId,
                        ConfirmedCommand = command,
                        Success = ok,
                        Reason = ok ? "OK" : "Execution failed",
                        ErrorCode = ok ? null : "ERR_EXECUTION_FAILED",
                        State = ok ? "COMPLETED" : "FAILED",
                        VolumeLevel = finalVol,
                        IsMuted = isMuted,
                        BrightnessLevel = bri
                    };
                    _recentCommandResults[dedupKey] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), confirm);
                    await session.WriteJsonFrameSafeAsync(confirm, ct);
                    break;

                case "FILE_TRANSFER_TOKEN_REQUEST":
                    // The same bearer token authenticates file transfer, remote desktop
                    // (/api/desktop/*) and window management (/api/desktop/windows). Individual
                    // endpoints still enforce the exact capability on each HTTP request.
                    if (session.Device == null ||
                        (!HasCapability(session.Device, TetherCapabilities.Files) &&
                         !HasCapability(session.Device, "INPUT") &&
                         !HasCapability(session.Device, TetherCapabilities.AppManagement)) ||
                        !IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new
                        {
                            type = "FILE_TRANSFER_TOKEN_RESPONSE",
                            requestId = reqId,
                            success = false,
                            reason = "Unauthorized: device lacks FILES, INPUT or APP_MANAGEMENT capability or remote attestation"
                        }, ct);
                        break;
                    }
                    var token = _tokenStore.GenerateToken(TimeSpan.FromMinutes(15), session.Device.Fingerprint, session.Device.Capabilities);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "FILE_TRANSFER_TOKEN_RESPONSE",
                        requestId = reqId,
                        success = true,
                        token = token,
                        validForMinutes = 15
                    }, ct);
                    break;

                case "ATTESTATION_CHALLENGE_REQUEST":
                {
                    if (session.Device == null)
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "ATTESTATION_CHALLENGE", requestId = reqId, success = false, reason = "Unauthorized" }, ct);
                        break;
                    }
                    byte[]? challenge = _attestationChallenges.IssueChallenge(session.Device.Fingerprint);
                    if (challenge == null)
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "ATTESTATION_CHALLENGE", requestId = reqId, success = false, reason = "Attestation challenge capacity exhausted" }, ct);
                        break;
                    }
                    await session.WriteJsonFrameSafeAsync(new { type = "ATTESTATION_CHALLENGE", requestId = reqId, success = true, challenge = Convert.ToBase64String(challenge) }, ct);
                    break;
                }

                case "ATTESTATION_RESPONSE":
                {
                    var result = session.Device == null
                        ? new AndroidAttestationResult(false, "Unauthorized", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null)
                        : VerifyRemoteAttestation(doc.RootElement, session.Device.Fingerprint, session.Device.PublicKeySpkiBase64);
                    session.Attestation.RecordResult(result);
                    if (!result.IsValid)
                    {
                        if (session.Device != null) _tokenStore.RevokeDeviceTokens(session.Device.Fingerprint);
                        _logger.Warning($"LinuxPacketRouter: Remote attestation failed for '{deviceId}': {result.Reason}");
                    }
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "ATTESTATION_RESULT",
                        requestId = reqId,
                        success = result.IsValid,
                        reason = result.Reason,
                        securityLevel = result.AttestationSecurityLevel.ToString()
                    }, ct);
                    break;
                }

                // Terminal Frames
                case "TERMINAL_START":
                    if (!IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_START_RESPONSE", requestId = reqId, success = false, reason = "Remote hardware attestation required", deviceId = deviceId }, ct);
                        break;
                    }
                    if (!HasCapability(session.Device, "TERMINAL"))
                    {
                        _logger.Warning($"LinuxPacketRouter: Rejected terminal request - device '{deviceId}' lacks TERMINAL capability.");
                        await session.WriteJsonFrameSafeAsync(new
                        {
                            type = "TERMINAL_START_RESPONSE",
                            requestId = reqId,
                            success = false,
                            reason = "Unauthorized: Device lacks TERMINAL capability",
                            deviceId = deviceId
                        }, ct);
                        break;
                    }

                    string shell = doc.RootElement.TryGetProperty("shell", out var shProp) ? (shProp.GetString() ?? "bash")
                        : (doc.RootElement.TryGetProperty("shellType", out var stProp) ? (stProp.GetString() ?? "bash") : "bash");
                    string? initialDir = doc.RootElement.TryGetProperty("initialDir", out var idProp) ? idProp.GetString()
                        : (doc.RootElement.TryGetProperty("workingDir", out var wdProp) ? wdProp.GetString() : null);
                    string? termId = doc.RootElement.TryGetProperty("terminalId", out var tidProp) ? tidProp.GetString()
                        : (doc.RootElement.TryGetProperty("sessionId", out var sidProp) ? sidProp.GetString() : null);

                    try
                    {
                        var tInfo = _terminalManager.StartSession(shell, initialDir, termId, deviceId);
                        await session.WriteJsonFrameSafeAsync(new
                        {
                            type = "TERMINAL_START_RESPONSE",
                            requestId = reqId,
                            terminal = tInfo,
                            sessionId = tInfo.Id,
                            deviceId = deviceId,
                            success = true
                        }, ct);
                    }
                    catch (Exception ex)
                    {
                        await session.WriteJsonFrameSafeAsync(new
                        {
                            type = "TERMINAL_START_RESPONSE",
                            requestId = reqId,
                            success = false,
                            reason = ex.Message,
                            deviceId = deviceId
                        }, ct);
                    }
                    break;

                case "TERMINAL_INPUT":
                    if (!IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_ERROR", requestId = reqId, success = false, reason = "Remote hardware attestation required", deviceId = deviceId }, ct);
                        break;
                    }
                    if (!HasCapability(session.Device, "TERMINAL"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_ERROR", requestId = reqId, success = false, reason = "Unauthorized: Device lacks TERMINAL capability", deviceId = deviceId }, ct);
                        break;
                    }
                    string termSessId = doc.RootElement.TryGetProperty("sessionId", out var inSidProp) ? (inSidProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("terminalId", out var inTidProp) ? (inTidProp.GetString() ?? "") : "");
                    string inData = doc.RootElement.TryGetProperty("data", out var dProp) ? (dProp.GetString() ?? "") : "";
                    _terminalManager.SendInput(termSessId, inData, deviceId);
                    break;

                case "TERMINAL_CLOSE":
                    if (!IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_SESSION_CLOSED", requestId = reqId, success = false, reason = "Remote hardware attestation required", deviceId = deviceId }, ct);
                        break;
                    }
                    if (!HasCapability(session.Device, "TERMINAL"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_SESSION_CLOSED", requestId = reqId, success = false, reason = "Unauthorized: Device lacks TERMINAL capability", deviceId = deviceId }, ct);
                        break;
                    }
                    string closeId = doc.RootElement.TryGetProperty("sessionId", out var cSidProp) ? (cSidProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("terminalId", out var cTidProp) ? (cTidProp.GetString() ?? "") : "");
                    bool closed = _terminalManager.CloseSession(closeId, deviceId);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "TERMINAL_SESSION_CLOSED",
                        requestId = reqId,
                        sessionId = closeId,
                        terminalId = closeId,
                        deviceId = deviceId,
                        success = closed
                    }, ct);
                    break;

                case "TERMINAL_RESIZE":
                {
                    if (!IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_RESIZE_RESPONSE", requestId = reqId, success = false, reason = "Remote hardware attestation required", deviceId = deviceId }, ct);
                        break;
                    }
                    if (!HasCapability(session.Device, "TERMINAL"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_RESIZE_RESPONSE", requestId = reqId, success = false, reason = "Unauthorized: Device lacks TERMINAL capability", deviceId = deviceId }, ct);
                        break;
                    }
                    string resizeId = doc.RootElement.TryGetProperty("sessionId", out var rSidProp) ? (rSidProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("terminalId", out var rTidProp) ? (rTidProp.GetString() ?? "") : "");
                    int cols = doc.RootElement.TryGetProperty("cols", out var colsProp) && colsProp.TryGetInt32(out int parsedCols) ? parsedCols
                        : (doc.RootElement.TryGetProperty("columns", out var columnsProp) && columnsProp.TryGetInt32(out int parsedColumns) ? parsedColumns : 0);
                    int rows = doc.RootElement.TryGetProperty("rows", out var rowsProp) && rowsProp.TryGetInt32(out int parsedRows) ? parsedRows : 0;
                    bool resized = _terminalManager.ResizeSession(resizeId, cols, rows, deviceId);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "TERMINAL_RESIZE_RESPONSE",
                        requestId = reqId,
                        sessionId = resizeId,
                        terminalId = resizeId,
                        deviceId = deviceId,
                        cols,
                        rows,
                        success = resized,
                        reason = resized ? "OK" : "Terminal session not found or invalid dimensions"
                    }, ct);
                    break;
                }

                case "TERMINAL_LIST":
                    if (!IsAttestationSatisfiedForSensitiveOp(session))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_LIST_RESPONSE", requestId = reqId, success = false, reason = "Remote hardware attestation required", deviceId = deviceId }, ct);
                        break;
                    }
                    if (!HasCapability(session.Device, "TERMINAL"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "TERMINAL_LIST_RESPONSE", requestId = reqId, sessions = Array.Empty<object>(), deviceId = deviceId }, ct);
                        break;
                    }
                    var tList = _terminalManager.ListSessions(deviceId);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "TERMINAL_LIST_RESPONSE",
                        requestId = reqId,
                        sessions = tList,
                        deviceId = deviceId
                    }, ct);
                    break;

                // Desktop Notification Frames
                case "NOTIFICATION_EVENT":
                    if (!HasCapability(session.Device, TetherCapabilities.Notifications))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", action = type, requestId = reqId, success = false, errorCode = "ERR_UNAUTHORIZED", reason = "Unauthorized: Device lacks NOTIFICATIONS capability" }, ct);
                        break;
                    }
                    string nTitle = doc.RootElement.TryGetProperty("title", out var ntProp) ? (ntProp.GetString() ?? "") : "";
                    string nBody = doc.RootElement.TryGetProperty("body", out var nbProp) ? (nbProp.GetString() ?? "") : "";
                    string nApp = doc.RootElement.TryGetProperty("app", out var naProp) ? (naProp.GetString() ?? "Phone") : "Phone";
                    bool notifOk = await LinuxNotificationController.ShowNotificationOnDesktopAsync(nTitle, nBody, nApp, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = notifOk,
                        errorCode = notifOk ? null : "ERR_EXECUTION_FAILED",
                        reason = notifOk ? "OK" : "Desktop notification delivery failed or no active session"
                    }, ct);
                    break;

                case "NOTIFICATION_DISMISS":
                    if (!HasCapability(session.Device, TetherCapabilities.Notifications))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", action = type, requestId = reqId, success = false, errorCode = "ERR_UNAUTHORIZED", reason = "Unauthorized: Device lacks NOTIFICATIONS capability" }, ct);
                        break;
                    }
                    bool dismissOk = false;
                    string dismissReason = "Invalid notification ID";
                    string? dismissErr = "ERR_INVALID_PAYLOAD";
                    if (doc.RootElement.TryGetProperty("id", out var nidProp) && nidProp.TryGetUInt32(out uint notifId))
                    {
                        dismissOk = await LinuxNotificationController.DismissNotificationAsync(notifId, _logger);
                        dismissErr = dismissOk ? null : "ERR_EXECUTION_FAILED";
                        dismissReason = dismissOk ? "OK" : "Notification dismissal failed";
                    }
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = dismissOk,
                        errorCode = dismissErr,
                        reason = dismissReason
                    }, ct);
                    break;

                // Media Frames
                case "MEDIA_CONTROL":
                    if (!HasCapability(session.Device, TetherCapabilities.Media))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", action = type, requestId = reqId, success = false, errorCode = "ERR_UNAUTHORIZED", reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    string mediaAction = doc.RootElement.TryGetProperty("action", out var mActProp) ? (mActProp.GetString() ?? "") : "";
                    if (mediaAction.Equals("get_metadata", StringComparison.OrdinalIgnoreCase))
                    {
                        var metadata = await LinuxMediaController.GetCurrentMetadataAsync(_logger);
                        await session.WriteJsonFrameSafeAsync(new
                        {
                            type = "MEDIA_METADATA_UPDATE",
                            requestId = reqId,
                            title = metadata.Title,
                            artist = metadata.Artist,
                            album = metadata.Album,
                            isPlaying = metadata.IsPlaying,
                            position = metadata.PositionSeconds,
                            duration = metadata.DurationSeconds,
                            thumbnail = metadata.ThumbnailBase64
                        }, ct);
                        break;
                    }
                    long? seek = doc.RootElement.TryGetProperty("seek", out var skProp) && skProp.ValueKind == JsonValueKind.Number &&
                                 skProp.TryGetInt64(out long seekVal) ? seekVal
                        : (doc.RootElement.TryGetProperty("seekSeconds", out var sksProp) && sksProp.ValueKind == JsonValueKind.Number &&
                           sksProp.TryGetInt64(out long seekSecVal) ? seekSecVal : null);
                    bool mediaOk = await LinuxMediaController.ExecuteMediaControlAsync(mediaAction, seek, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = mediaOk,
                        errorCode = mediaOk ? null : "ERR_EXECUTION_FAILED",
                        reason = mediaOk ? "OK" : "Media control failed or no active media player"
                    }, ct);
                    break;

                case "MEDIA_GET_METADATA":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    var meta = await LinuxMediaController.GetCurrentMetadataAsync(_logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "MEDIA_METADATA_UPDATE",
                        requestId = reqId,
                        title = meta.Title,
                        artist = meta.Artist,
                        album = meta.Album,
                        isPlaying = meta.IsPlaying,
                        position = meta.PositionSeconds,
                        duration = meta.DurationSeconds,
                        thumbnail = meta.ThumbnailBase64
                    }, ct);
                    break;

                // Application Management Frames
                case "APP_LAUNCH":
                    if (!HasCapability(session.Device, "APP_LAUNCH"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks APP_LAUNCH capability" }, ct);
                        break;
                    }
                    // Android sends "path"; older/Windows vocabulary is appName/appPath.
                    string appLaunchName = doc.RootElement.TryGetProperty("path", out var pathProp) ? (pathProp.GetString() ?? "")
                        : doc.RootElement.TryGetProperty("appName", out var alProp) ? (alProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("appPath", out var apProp) ? (apProp.GetString() ?? "") : "");
                    string appLaunchArgs = doc.RootElement.TryGetProperty("args", out var argsProp) ? (argsProp.GetString() ?? "") : "";
                    // Launch requests accept a desktop-entry ID only. Reject arbitrary
                    // arguments instead of concatenating client-controlled command text.
                    bool lOk = string.IsNullOrWhiteSpace(appLaunchArgs) &&
                               await LinuxApplicationManager.LaunchAppAsync(appLaunchName, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = lOk,
                        errorCode = lOk ? null : "ERR_EXECUTION_FAILED",
                        reason = lOk ? "OK" : "Application launch rejected or failed"
                    }, ct);
                    break;

                case "APP_GET_INSTALLED":
                case "GET_INSTALLED_APPS":
                    if (!HasCapability(session.Device, TetherCapabilities.AppLaunch) &&
                        !HasCapability(session.Device, TetherCapabilities.AppManagement))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks APP_LAUNCH or APP_MANAGEMENT capability" }, ct);
                        break;
                    }
                    var installedApps = LinuxApplicationManager.GetInstalledApps(_logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "APP_INSTALLED_RESPONSE",
                        requestId = reqId,
                        apps = installedApps
                    }, ct);
                    break;

                case "APP_GET_WINDOWS":
                case "GET_RUNNING_WINDOWS":
                    if (!HasCapability(session.Device, TetherCapabilities.AppManagement))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks APP_MANAGEMENT capability" }, ct);
                        break;
                    }
                    var desktopSession = PlatformDetection.GetActiveSessionInfo();
                    bool windowEnumerationSupported =
                        desktopSession.DisplayServer == DisplayServer.X11 &&
                        !string.IsNullOrEmpty(desktopSession.DisplayName);
                    var windows = LinuxApplicationManager.GetRunningWindows(_logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "WINDOWS_LIST_RESPONSE",
                        requestId = reqId,
                        windows = windows,
                        supported = windowEnumerationSupported,
                        reason = windowEnumerationSupported
                            ? ""
                            : "Window enumeration is unavailable on this Wayland session; use installed applications instead."
                    }, ct);
                    break;

                case "APP_SWITCH_WINDOW":
                case "WINDOW_FOCUS":
                    if (!HasCapability(session.Device, TetherCapabilities.AppManagement))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks APP_MANAGEMENT capability" }, ct);
                        break;
                    }
                    string focusWinId = doc.RootElement.TryGetProperty("id", out var fwIdProp) ? (fwIdProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("hwnd", out var fhProp) ? fhProp.ToString() : "");
                    bool focusOk = await LinuxApplicationManager.ActivateWindowAsync(focusWinId, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = focusOk,
                        errorCode = focusOk ? null : "ERR_EXECUTION_FAILED",
                        reason = focusOk ? "OK" : "Window focus failed or unsupported on current session"
                    }, ct);
                    break;

                case "APP_CLOSE_WINDOW":
                case "WINDOW_CLOSE":
                    if (!HasCapability(session.Device, TetherCapabilities.AppManagement))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks APP_MANAGEMENT capability" }, ct);
                        break;
                    }
                    string winId = doc.RootElement.TryGetProperty("id", out var wIdProp) ? (wIdProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("hwnd", out var hProp) ? hProp.ToString() : "");
                    bool closeOk = await LinuxApplicationManager.CloseWindowAsync(winId, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = closeOk,
                        errorCode = closeOk ? null : "ERR_EXECUTION_FAILED",
                        reason = closeOk ? "OK" : "Window close failed or window not found"
                    }, ct);
                    break;

                case "WINDOW_SNAP":
                case "APP_SET_WINDOW_STATE":
                case "WINDOW_STATE":
                    if (!HasCapability(session.Device, TetherCapabilities.AppManagement))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks APP_MANAGEMENT capability" }, ct);
                        break;
                    }
                    string stateWinId = doc.RootElement.TryGetProperty("hwnd", out var swHwnd)
                        ? swHwnd.ToString()
                        : (doc.RootElement.TryGetProperty("id", out var swId) ? (swId.GetString() ?? "") : "");
                    string winState = doc.RootElement.TryGetProperty("state", out var wsProp) ? (wsProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("direction", out var winDirProp) ? (winDirProp.GetString() ?? "") : "");
                    bool stateOk = await LinuxApplicationManager.SetWindowStateAsync(stateWinId, winState, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = stateOk,
                        errorCode = stateOk ? null : "ERR_EXECUTION_FAILED",
                        reason = stateOk ? "OK" : "Window state change failed or unsupported"
                    }, ct);
                    break;

                // Linux System Administration Telemetry
                case "ADMIN_TELEMETRY_GET":
                case "GET_ADMIN_TELEMETRY":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var telem = _adminManager.GetSystemTelemetry();
                    await session.WriteJsonFrameSafeAsync(new { type = "ADMIN_TELEMETRY_RESPONSE", requestId = reqId, telemetry = telem }, ct);
                    break;

                case "HARDWARE_SPECS_GET":
                case "GET_HARDWARE_SPECS":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var specs = _adminManager.GetHardwareSpecs();
                    await session.WriteJsonFrameSafeAsync(new { type = "HARDWARE_SPECS_RESPONSE", requestId = reqId, specs = specs }, ct);
                    break;

                case "BATTERY_HEALTH_GET":
                case "GET_BATTERY_HEALTH":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var bHealth = _adminManager.GetBatteryHealth();
                    await session.WriteJsonFrameSafeAsync(new { type = "BATTERY_HEALTH_RESPONSE", requestId = reqId, batteryHealth = bHealth }, ct);
                    break;

                case "BATTERY_REPORT_GENERATE":
                case "GENERATE_BATTERY_REPORT":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var report = _adminManager.GenerateBatteryReport();
                    await session.WriteJsonFrameSafeAsync(new { type = "BATTERY_REPORT_RESPONSE", requestId = reqId, batteryReport = report }, ct);
                    break;

                case "POWER_PLANS_GET":
                case "GET_POWER_PLANS":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var pPlans = _adminManager.GetPowerPlans();
                    await session.WriteJsonFrameSafeAsync(new { type = "POWER_PLANS_RESPONSE", requestId = reqId, powerPlans = pPlans }, ct);
                    break;

                case "SET_POWER_PLAN":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    string plan = doc.RootElement.TryGetProperty("guid", out var guidProp) ? (guidProp.GetString() ?? "")
                        : doc.RootElement.TryGetProperty("planGuid", out var pgProp) ? (pgProp.GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("name", out var pnProp) ? (pnProp.GetString() ?? "") : "");
                    bool pOk = _adminManager.SetPowerPlan(plan);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = pOk,
                        errorCode = pOk ? null : "ERR_EXECUTION_FAILED",
                        reason = pOk ? "OK" : "Power profile change failed or unsupported"
                    }, ct);
                    break;

                case "PRINTERS_GET":
                case "GET_PRINTERS":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var printerList = _adminManager.GetPrinters();
                    await session.WriteJsonFrameSafeAsync(new { type = "PRINTERS_RESPONSE", requestId = reqId, printers = printerList }, ct);
                    break;

                case "USB_DEVICES_GET":
                case "GET_USB_DEVICES":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var usb = _adminManager.GetUsbDevices();
                    await session.WriteJsonFrameSafeAsync(new { type = "USB_DEVICES_RESPONSE", requestId = reqId, usbDevices = usb }, ct);
                    break;

                case "SERVICES_GET":
                case "GET_SERVICES":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var services = _adminManager.GetServices();
                    string serviceFilter = doc.RootElement.TryGetProperty("filter", out var svcFilterProp) ? (svcFilterProp.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(serviceFilter))
                    {
                        services = services
                            .Where(s => s.ServiceName.Contains(serviceFilter, StringComparison.OrdinalIgnoreCase) ||
                                        s.DisplayName.Contains(serviceFilter, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                    }
                    await session.WriteJsonFrameSafeAsync(new { type = "SERVICES_RESPONSE", requestId = reqId, services = services }, ct);
                    break;

                case "SERVICE_START":
                case "SERVICE_STOP":
                case "SERVICE_RESTART":
                case "SERVICE_CONTROL":
                case "CONTROL_SERVICE":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    string sName = doc.RootElement.TryGetProperty("serviceName", out var snProp) ? (snProp.GetString() ?? "") : "";
                    string sAction = type switch
                    {
                        "SERVICE_START" => "start",
                        "SERVICE_STOP" => "stop",
                        "SERVICE_RESTART" => "restart",
                        _ => doc.RootElement.TryGetProperty("action", out var actProp) ? (actProp.GetString() ?? "") : ""
                    };
                    bool sOk = _adminManager.ControlService(sName, sAction);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = sOk,
                        errorCode = sOk ? null : "ERR_EXECUTION_FAILED",
                        reason = sOk ? "OK" : "Service control failed or not permitted"
                    }, ct);
                    break;

                case "UPDATES_GET":
                case "GET_UPDATES":
                case "UPDATES_CHECK":
                case "CHECK_UPDATES":
                    if (!HasCapability(session.Device, "LINUX_ADMIN"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks LINUX_ADMIN capability" }, ct);
                        break;
                    }
                    var updates = _adminManager.GetSystemUpdates();
                    // "updates" is the property Android and the Windows service both use.
                    await session.WriteJsonFrameSafeAsync(new { type = "UPDATES_RESPONSE", requestId = reqId, updates }, ct);
                    break;

                case "LAPTOP_STATE_GET":
                case "GET_LAPTOP_STATE":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    var state = LinuxLaptopStateCollector.GetLaptopState(_logger);
                    await session.WriteJsonFrameSafeAsync(state, ct);
                    break;

                case "AUDIO_DEVICES_GET":
                case "GET_AUDIO_DEVICES":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    var audioDevs = LinuxHardwareExecutor.GetAudioDevices(_logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "AUDIO_DEVICES_RESPONSE",
                        requestId = reqId,
                        devices = audioDevs
                    }, ct);
                    break;

                case "AUDIO_SESSIONS_GET":
                case "GET_AUDIO_SESSIONS":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    var audioSessions = LinuxHardwareExecutor.GetAppAudioSessions(_logger);
                    var currentDevs = LinuxHardwareExecutor.GetAudioDevices(_logger);
                    var micState = LinuxHardwareExecutor.GetMicrophoneState(_logger);
                    bool? masterMuted = LinuxHardwareExecutor.GetSystemMute(_logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "AUDIO_SESSIONS_RESPONSE",
                        requestId = reqId,
                        sessions = audioSessions,
                        devices = currentDevs,
                        masterMuted = masterMuted,
                        micMuted = micState.isMuted,
                        micGain = micState.gain
                    }, ct);
                    break;

                case "AUDIO_DEFAULT_DEVICE_SET":
                case "SET_AUDIO_DEVICE":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    string devId = doc.RootElement.TryGetProperty("deviceId", out var diProp) ? (diProp.GetString() ?? "") : "";
                    bool isDevInput = doc.RootElement.TryGetProperty("isInput", out var iiProp) &&
                                      iiProp.ValueKind == JsonValueKind.True;
                    bool devOk = LinuxHardwareExecutor.SetDefaultAudioDevice(devId, isDevInput, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = devOk,
                        errorCode = devOk ? null : "ERR_EXECUTION_FAILED",
                        reason = devOk ? "OK" : "Failed to switch default audio device"
                    }, ct);
                    break;

                case "MIC_GET_STATE":
                case "GET_MIC_STATE":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    var micInfo = LinuxHardwareExecutor.GetMicrophoneState(_logger);
                    await session.WriteJsonFrameSafeAsync(new { type = "MIC_STATE_RESPONSE", requestId = reqId, level = micInfo.gain, isMuted = micInfo.isMuted }, ct);
                    break;

                case "MIC_SET_STATE":
                case "SET_MIC_GAIN":
                case "SET_MIC_MUTE":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    int micLvl = doc.RootElement.TryGetProperty("level", out var mlProp) && mlProp.ValueKind == JsonValueKind.Number && mlProp.TryGetInt32(out int lvl) ? lvl
                        : (doc.RootElement.TryGetProperty("gain", out var gProp) && gProp.ValueKind == JsonValueKind.Number && gProp.TryGetInt32(out int gain) ? gain : -1);
                    bool? micMt = doc.RootElement.TryGetProperty("isMuted", out var mmProp) && mmProp.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? mmProp.ValueKind == JsonValueKind.True
                        : (doc.RootElement.TryGetProperty("mute", out var muProp) && muProp.ValueKind is JsonValueKind.True or JsonValueKind.False
                            ? muProp.ValueKind == JsonValueKind.True : null);
                    bool micSetOk = LinuxHardwareExecutor.SetMicrophoneState(micLvl, micMt, _logger);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = micSetOk,
                        errorCode = micSetOk ? null : "ERR_EXECUTION_FAILED",
                        reason = micSetOk ? "OK" : "Failed to update microphone state"
                    }, ct);
                    break;

                case "AUDIO_APP_VOLUME_SET":
                case "SET_APP_VOLUME":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    bool appVolIsPid = !doc.RootElement.TryGetProperty("id", out _);
                    string appVolId = !appVolIsPid ? (doc.RootElement.GetProperty("id").GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("pid", out var avpProp) ? avpProp.ToString() : "");
                    int appVol = doc.RootElement.TryGetProperty("volume", out var avProp) && avProp.ValueKind == JsonValueKind.Number && avProp.TryGetInt32(out int vol1) ? vol1
                        : (doc.RootElement.TryGetProperty("volumePercent", out var avpctProp) && avpctProp.ValueKind == JsonValueKind.Number && avpctProp.TryGetInt32(out int vol2) ? vol2 : 100);
                    bool avOk = LinuxHardwareExecutor.SetAppVolume(appVolId, appVol, _logger, appVolIsPid);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = avOk,
                        errorCode = avOk ? null : "ERR_EXECUTION_FAILED",
                        reason = avOk ? "OK" : "Failed to set application volume"
                    }, ct);
                    break;

                case "AUDIO_APP_MUTE_SET":
                case "SET_APP_MUTE":
                    if (!HasCapability(session.Device, "MEDIA"))
                    {
                        await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Unauthorized: Device lacks MEDIA capability" }, ct);
                        break;
                    }
                    bool appMtIsPid = !doc.RootElement.TryGetProperty("id", out _);
                    string appMtId = !appMtIsPid ? (doc.RootElement.GetProperty("id").GetString() ?? "")
                        : (doc.RootElement.TryGetProperty("pid", out var ampProp) ? ampProp.ToString() : "");
                    bool appMt = doc.RootElement.TryGetProperty("isMuted", out var aimProp) && aimProp.ValueKind == JsonValueKind.True ||
                                 doc.RootElement.TryGetProperty("mute", out var amProp) && amProp.ValueKind == JsonValueKind.True;
                    bool amOk = LinuxHardwareExecutor.SetAppMute(appMtId, appMt, _logger, appMtIsPid);
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = amOk,
                        errorCode = amOk ? null : "ERR_EXECUTION_FAILED",
                        reason = amOk ? "OK" : "Failed to set application mute"
                    }, ct);
                    break;

                default:
                    _logger.Warning($"LinuxPacketRouter: Unhandled packet type '{LinuxSecurityAudit.SafeIdentifier(type)}'.");
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "CONFIRM_ACTION",
                        action = type,
                        requestId = reqId,
                        success = false,
                        errorCode = "ERR_UNSUPPORTED",
                        reason = $"Unsupported packet type '{type}'"
                    }, ct);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"LinuxPacketRouter: Error processing packet: {ex.Message}");
            try
            {
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CONFIRM_ACTION",
                    requestId = Guid.NewGuid().ToString("N")[..8],
                    success = false,
                    errorCode = "ERR_INTERNAL",
                    reason = "Internal host error while processing request"
                }, ct);
            }
            catch { }
        }
    }

    private static bool HasCapability(LinuxDevice? device, string requiredCap) =>
        device != null && TetherCapabilities.HasExactCapability(device.Capabilities, requiredCap);

    private static string MapCommandToCapability(string command)
    {
        string cmd = command.Trim().ToLowerInvariant();
        if (cmd is "lock" or "lock_now" or "lock_workstation") return TetherCapabilities.Lock;
        if (cmd is "unlock" or "shutdown" or "poweroff" or "halt" or "reboot" or "restart" or "sleep" or "suspend" or "hibernate" or "panic" or "panic_lock")
            return TetherCapabilities.PowerElevated;
        if (cmd.StartsWith("admin_") || cmd.StartsWith("service_") || cmd.StartsWith("power_plan"))
            return TetherCapabilities.LinuxAdmin;
        if (cmd.StartsWith("launch_") || cmd is "browser" or "calc" or "terminal")
            return TetherCapabilities.AppLaunch;
        if (IsRecognizedHardwareCommand(command))
            return TetherCapabilities.Media;
        return string.Empty;
    }

    private static bool IsRecognizedHardwareCommand(string command)
    {
        string cmd = command.Trim().ToLowerInvariant();
        if (cmd is "lock" or "lock_workstation" or "lock_now" or "unlock"
            or "sleep" or "suspend" or "hibernate" or "reboot" or "restart"
            or "shutdown" or "poweroff" or "halt" or "panic" or "panic_lock")
            return true;
        if (cmd is "volume_mute" or "vol_mute" or "mute" or "volume_up" or "vol_up" or "volume_down" or "vol_down" or "volume_get" or "get_volume"
            or "mute_on" or "mute_off" or "set_mute_on" or "set_mute_off" or "mute:true" or "mute:false" or "mute:1" or "mute:0")
            return true;
        if (cmd.StartsWith("set_volume:") || cmd.StartsWith("volume_set:") || cmd.StartsWith("vol_set:"))
            return true;
        if (cmd is "brightness_up" or "bright_up" or "brightness_down" or "bright_down" or "brightness_get" or "get_brightness")
            return true;
        if (cmd.StartsWith("set_brightness:") || cmd.StartsWith("brightness_set:") || cmd.StartsWith("bright_set:"))
            return true;
        if (cmd is "laptop_state_get" or "get_laptop_state")
            return true;
        return false;
    }

    public async Task ApplyCapabilityUpdateAsync(string fingerprint, IEnumerable<string> newCapabilities, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return;

        var sanitized = newCapabilities
            .Where(TetherCapabilities.IsLinuxSupported)
            .Select(c => c.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _trustStore?.UpdateCapabilities(fingerprint, sanitized);

        if (!TetherCapabilities.HasExactCapability(sanitized, TetherCapabilities.Files))
            _tokenStore.RevokeDeviceTokens(fingerprint);

        if (!TetherCapabilities.HasExactCapability(sanitized, TetherCapabilities.PowerElevated))
            _pamServer.InvalidateDeviceGrants(fingerprint);

        if (!TetherCapabilities.HasExactCapability(sanitized, TetherCapabilities.Terminal))
            _terminalManager.CloseDeviceSessions(fingerprint);

        PurgePerDeviceState(fingerprint);

        var activeSessions = _sessionManager.GetAllSessions()
            .Where(s => s.Device != null &&
                        string.Equals(s.Device.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            .ToList();

        string capString = TetherCapabilities.FormatCapabilities(sanitized);
        foreach (var session in activeSessions)
        {
            session.Device?.UpdateCapabilities(sanitized);
            try
            {
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CAPABILITIES_UPDATED",
                    capabilities = capString,
                    capabilityVersion = TetherCapabilities.ModelVersion
                }, ct);
            }
            catch (Exception ex)
            {
                _logger.Warning($"LinuxPacketRouter: Failed notifying session [{session.SessionId}] of capability update: {ex.Message}");
            }
        }
    }

    private void PurgePerDeviceState(string fingerprint)
    {
        string prefix = fingerprint + "\n";
        foreach (var key in _seenUnlockEnrollments.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            _seenUnlockEnrollments.TryRemove(key, out _);
        _attestationChallenges.ClearForDevice(fingerprint);
        foreach (var session in _sessionManager.GetAllSessions()
                     .Where(s => s.Device != null && string.Equals(s.Device.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase)))
        {
            _inputRateLimits.TryRemove(session.SessionId, out _);
        }
    }

    public void RevokeDeviceImmediately(string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return;

        _trustStore?.Remove(fingerprint);
        _tokenStore.RevokeDeviceTokens(fingerprint);
        _pamServer.InvalidateDeviceGrants(fingerprint);
        _terminalManager.CloseDeviceSessions(fingerprint);
        PurgePerDeviceState(fingerprint);

        var activeSessions = _sessionManager.GetAllSessions()
            .Where(s => s.Device != null &&
                        string.Equals(s.Device.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var session in activeSessions)
        {
            session.Device?.UpdateCapabilities(Array.Empty<string>());
            session.Abort("Device trust revoked");
        }
    }

    private AndroidAttestationResult VerifyRemoteAttestation(JsonElement root, string deviceFingerprint, string deviceSpkiBase64)
    {
        try
        {
            string challengeB64 = root.TryGetProperty("challenge", out var cProp) ? (cProp.GetString() ?? "") : "";
            string sigB64 = root.TryGetProperty("signature", out var sProp) ? (sProp.GetString() ?? "") : "";
            bool devBypassRequested = root.TryGetProperty("devAttestationBypass", out var dbProp) &&
                                      dbProp.ValueKind == JsonValueKind.True;

            if (devBypassRequested)
            {
#if !TETHER_DEV_BUILD
                return new AndroidAttestationResult(false, "Development attestation bypass is rejected by production daemon", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null);
#else
                if (!EffectiveDevelopmentMode)
                {
                    return new AndroidAttestationResult(false, "Development pairing is not enabled in daemon configuration", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null);
                }
                if (string.IsNullOrWhiteSpace(challengeB64) || string.IsNullOrWhiteSpace(sigB64))
                {
                    return new AndroidAttestationResult(false, "Missing development attestation challenge or signature", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null);
                }

                byte[] devChallenge = Convert.FromBase64String(challengeB64);
                if (!_attestationChallenges.TryConsumeChallenge(deviceFingerprint, devChallenge))
                {
                    return new AndroidAttestationResult(false, "Invalid, expired, or replayed attestation challenge", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null);
                }

                string appId = root.TryGetProperty("appId", out var appProp) ? (appProp.GetString() ?? "") : "";
                if (appId is not ("com.tether.phone.dev" or "com.tether.phone.bypass.dev" or "com.tether.phone.bypass"))
                {
                    return new AndroidAttestationResult(false, $"Development attestation bypass rejected unsupported application ID '{appId}'", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, appId, null);
                }

                byte[] devSigDer = Convert.FromBase64String(sigB64);
                byte[] devSpkiDer = Convert.FromBase64String(deviceSpkiBase64);
                using var ecdsa = System.Security.Cryptography.ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(devSpkiDer, out _);
                if (!ecdsa.VerifyData(devChallenge, devSigDer, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence))
                {
                    return new AndroidAttestationResult(false, "Development attestation identity signature verification failed", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, appId, null);
                }

                _logger.Warning($"[DEV BUILD] Accepted development attestation bypass for '{appId}' (device={deviceFingerprint[..Math.Min(16, deviceFingerprint.Length)]}...).");
                return new AndroidAttestationResult(
                    IsValid: true,
                    Reason: "Development build attestation bypass verified via device identity key",
                    AttestationSecurityLevel: AndroidSecurityLevel.Software,
                    KeymasterSecurityLevel: AndroidSecurityLevel.Software,
                    DeviceLocked: false,
                    VerifiedBootState: AndroidVerifiedBootState.Unverified,
                    PackageName: appId,
                    LeafPublicKeySpkiDer: devSpkiDer);
#endif
            }

            if (string.IsNullOrWhiteSpace(challengeB64) || string.IsNullOrWhiteSpace(sigB64) ||
                !root.TryGetProperty("certificateChain", out var chainProp) || chainProp.ValueKind != JsonValueKind.Array)
            {
                return new AndroidAttestationResult(false, "Missing attestation payload fields", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null);
            }

            byte[] challenge = Convert.FromBase64String(challengeB64);
            if (!_attestationChallenges.TryConsumeChallenge(deviceFingerprint, challenge))
            {
                return new AndroidAttestationResult(false, "Invalid, expired, or replayed attestation challenge", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null);
            }

            var chain = new List<byte[]>();
            foreach (var elem in chainProp.EnumerateArray())
            {
                string? certB64 = elem.GetString();
                if (!string.IsNullOrWhiteSpace(certB64)) chain.Add(Convert.FromBase64String(certB64));
            }
            byte[] sigDer = Convert.FromBase64String(sigB64);
            byte[] spkiDer = Convert.FromBase64String(deviceSpkiBase64);
            return AndroidAttestationVerifier.VerifyWithBinding(chain, challenge, spkiDer, sigDer, AttestationPolicy);
        }
        catch (Exception ex)
        {
            return new AndroidAttestationResult(false, $"Malformed attestation payload: {ex.Message}", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, false, AndroidVerifiedBootState.Failed, null, null);
        }
    }
}
