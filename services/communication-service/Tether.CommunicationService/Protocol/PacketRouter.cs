using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.CommunicationService.Capabilities;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.FileTransfer;
using Tether.CommunicationService.Sessions;
using Tether.CommunicationService.Transport;
using Tether.EventBus;
using Tether.Shared.Events;
using Tether.Shared.Logging;
using Tether.PanicEngine;
using Tether.CommunicationService.Security;
using Tether.Shared.Security;

namespace Tether.CommunicationService.Protocol;

public sealed class PacketRouter
{
    private readonly ITetherLogger _logger;
    private readonly CapabilityManager _capabilityManager;
    private readonly IEventBus _eventBus;
    private readonly TokenStore _tokenStore;
    private readonly InputForwarder _inputForwarder;
    private readonly WindowsAdminManager _adminManager;
    private readonly SessionManager _sessionManager;
    private readonly PanicManager _panicManager;
    private readonly UnlockAuthorizationService _unlockAuthorization;
    private readonly DeviceManager? _deviceManager;
    private readonly TetherSecurityAudit? _audit;
    private readonly AttestationChallengeStore _attestationChallenges = new();
    private readonly ConcurrentDictionary<string, ReplayGuard> _deviceReplayGuards = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxDeviceReplayGuards = 512;

    public bool RequireRemoteAttestation { get; set; } = true;
    private AndroidAttestationPolicy? _attestationPolicyOverride;
    public AndroidAttestationPolicy AttestationPolicy
    {
        // Refresh the cached Google status list when its HTTP cache window expires.
        // Tests and managed deployments may still inject an explicit policy override.
        get => _attestationPolicyOverride ?? AndroidAttestationPolicy.LoadFromEnvironment();
        set => _attestationPolicyOverride = value ?? throw new ArgumentNullException(nameof(value));
    }

    private bool IsAttestationSatisfiedForSensitiveOp(TetherSession session)
    {
        if (session.Attestation.HasFailed) return false;
        return !RequireRemoteAttestation || session.Attestation.IsCurrentlyValid();
    }

    public PacketRouter(
        ITetherLogger logger,
        CapabilityManager capabilityManager,
        IEventBus eventBus,
        TokenStore tokenStore,
        InputForwarder inputForwarder,
        WindowsAdminManager adminManager,
        SessionManager sessionManager,
        PanicManager? panicManager = null,
        UnlockAuthorizationService? unlockAuthorization = null,
        DeviceManager? deviceManager = null,
        TetherSecurityAudit? audit = null)
    {
        _deviceManager = deviceManager;
        _audit = audit;
        _logger = logger;
        _capabilityManager = capabilityManager;
        _eventBus = eventBus;
        _tokenStore = tokenStore;
        _inputForwarder = inputForwarder;
        _adminManager = adminManager;
        _sessionManager = sessionManager;
        _panicManager = panicManager ?? new PanicManager(eventBus, logger);
        _unlockAuthorization = unlockAuthorization ?? new UnlockAuthorizationService();

        // Relay events from SessionHelper (Windows desktop) to connected phone sessions
        _inputForwarder.OnHelperEventReceived += rawJson =>
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                string type = doc.RootElement.TryGetProperty("type", out var tProp) ? (tProp.GetString() ?? "") : "";
                if (type == "TERMINAL_OUTPUT")
                {
                    string targetDeviceId = doc.RootElement.TryGetProperty("deviceId", out var dProp) ? (dProp.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(targetDeviceId))
                    {
                        _sessionManager.SendRawFrameToDevice(targetDeviceId, rawJson);
                    }
                    else
                    {
                        Console.WriteLine("[Security Alert] TERMINAL_OUTPUT frame dropped: missing target deviceId. Refusing to broadcast.");
                    }
                    return;
                }

                _sessionManager.BroadcastRawFrame(rawJson);
            }
            catch (Exception ex)
            {
                if (rawJson != null && (rawJson.Contains("TERMINAL_OUTPUT", StringComparison.OrdinalIgnoreCase) ||
                                       rawJson.Contains("terminalId", StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"[Security Alert] Rejected unparseable terminal frame: {ex.Message}");
                    return;
                }

                Console.WriteLine($"[PacketRouter] Error processing helper event: {ex.Message}");
            }
        };
    }

    public async Task RouteFrameAsync(JsonDocument doc, TetherSession session, TetherDevice device, Stream stream, CancellationToken ct)
    {
        string type;
        try { type = doc.RootElement.GetProperty("type").GetString() ?? ""; }
        catch { return; }

        string reqId = doc.RootElement.TryGetProperty("requestId", out var rProp) ? (rProp.GetString() ?? "") : "";
        string originalReqId = reqId;
        long frameTimestamp = doc.RootElement.TryGetProperty("timestamp", out var tsProp) &&
                              tsProp.ValueKind == JsonValueKind.Number &&
                              tsProp.TryGetInt64(out long parsedTs)
            ? parsedTs
            : 0;
        if (string.IsNullOrEmpty(reqId) || reqId.Length > 64)
        {
            reqId = Guid.NewGuid().ToString("N")[..8];
        }

        // COMMAND_EXECUTE is validated inside HandleCommandAsync where its timestamp is available.
        // Every other state-changing frame must carry a unique, non-replayed requestId.
        if (type != "COMMAND_EXECUTE" && IsProtectedFrame(type))
        {
            bool requireTimestamp = type == "FILE_TRANSFER_TOKEN_REQUEST";
            if (!session.TryAcceptRequest(originalReqId, frameTimestamp, requireTimestamp, out string replayReason))
            {
                _logger.Warning($"PacketRouter: Rejected '{type}' from '{device.DisplayName}': {replayReason}.");
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CONFIRM_ACTION",
                    requestId = reqId,
                    success = false,
                    reason = replayReason
                }, ct);
                return;
            }
        }

        switch (type)
        {
            case "UNLOCK_KEY_ENROLL_REQUEST":
            {
                // The phone's biometric-gated unlock key is enrolled only over an authenticated
                // paired session and only with a fresh identity-key signature binding the exact
                // key to this device and request.
                string enrollReason = "Unlock key enrollment requires a paired device";
                bool enrolled = false;

                if (!IsAttestationSatisfiedForSensitiveOp(session))
                {
                    enrollReason = "Remote hardware attestation is required before enrolling biometric unlock";
                }
                else if (!_capabilityManager.HasCapability(device, "POWER_ELEVATED"))
                {
                    enrollReason = "Unauthorized: Unlock key enrollment requires POWER_ELEVATED capability";
                }
                else if (device.TrustState == DeviceTrustState.Paired && _deviceManager != null)
                {
                    string unlockSpki = doc.RootElement.TryGetProperty("unlockPublicKey", out var upProp) &&
                                        upProp.ValueKind == JsonValueKind.String
                        ? (upProp.GetString() ?? "")
                        : "";
                    string signatureB64 = doc.RootElement.TryGetProperty("signature", out var sigProp) &&
                                          sigProp.ValueKind == JsonValueKind.String
                        ? (sigProp.GetString() ?? "")
                        : "";
                    string pqcSignatureB64 = doc.RootElement.TryGetProperty("pqcSignature", out var pqcEnrollProp) &&
                                             pqcEnrollProp.ValueKind == JsonValueKind.String
                        ? (pqcEnrollProp.GetString() ?? "")
                        : "";
                    long enrollTs = doc.RootElement.TryGetProperty("timestamp", out var etProp) &&
                                    etProp.ValueKind == JsonValueKind.Number &&
                                    etProp.TryGetInt64(out long parsedEnrollTs)
                        ? parsedEnrollTs
                        : 0;

                    bool enrollTimestampFresh = false;
                    try
                    {
                        if (enrollTs > 0)
                        {
                            enrollTimestampFresh =
                                Math.Abs((DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(enrollTs)).TotalSeconds)
                                <= UnlockAuthorizationService.ProofMaxAge.TotalSeconds;
                        }
                    }
                    catch (ArgumentOutOfRangeException) { }

                    if (!UnlockAuthorizationService.IsValidUnlockPublicKey(unlockSpki, device.PublicKeySpkiBase64))
                    {
                        enrollReason = "Unlock key must be a distinct, well-formed P-256 public key";
                    }
                    else if (!enrollTimestampFresh)
                    {
                        enrollReason = "Unlock key enrollment timestamp outside freshness window";
                    }
                    else
                    {
                        byte[] transcript = System.Text.Encoding.UTF8.GetBytes(
                            $"{UnlockAuthorizationService.EnrollTranscriptDomain}:{device.Fingerprint}:{originalReqId}:{unlockSpki}:{enrollTs}");

                        bool signatureValid = false;
                        bool pqcSignatureValid = false;
                        try
                        {
                            signatureValid = UnlockAuthorizationService.VerifyEcdsaSignature(
                                device.PublicKeySpkiBase64, transcript, Convert.FromBase64String(signatureB64));
                            if (!string.IsNullOrWhiteSpace(pqcSignatureB64) && pqcSignatureB64.Length <= 8192 &&
                                !string.IsNullOrWhiteSpace(device.PqcPublicKeyBase64))
                            {
                                byte[] pub = Convert.FromBase64String(device.PqcPublicKeyBase64);
                                byte[] sig = Convert.FromBase64String(pqcSignatureB64);
                                try { pqcSignatureValid = MlDsa87Signature.Verify(pub, transcript, sig); }
                                finally { CryptographicOperations.ZeroMemory(sig); CryptographicOperations.ZeroMemory(pub); }
                            }
                        }
                        catch (FormatException) { }

                        if (!signatureValid)
                        {
                            enrollReason = "Unlock key enrollment signature verification failed";
                        }
                        else if (!pqcSignatureValid)
                        {
                            enrollReason = "Unlock key enrollment ML-DSA-87 signature verification failed";
                        }
                        else if (_deviceManager.SetUnlockPublicKey(device.Fingerprint, unlockSpki))
                        {
                            enrolled = true;
                            enrollReason = "OK";
                        }
                        else
                        {
                            enrollReason = "Unlock key could not be persisted";
                        }
                    }
                }

                if (!enrolled)
                {
                    _logger.Warning($"PacketRouter: Unlock key enrollment denied for '{device.DisplayName}': {enrollReason}.");
                }

                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "UNLOCK_KEY_ENROLL_RESPONSE",
                    requestId = reqId,
                    success = enrolled,
                    reason = enrollReason
                }, ct);
                break;
            }

            case "UNLOCK_CHALLENGE_REQUEST":
            {
                if (device.TrustState != DeviceTrustState.Paired ||
                    !_capabilityManager.HasCapability(device, "POWER_ELEVATED"))
                {
                    _audit?.UnlockDenied(device.Fingerprint, "challenge_prerequisite_failed");
                    await session.WriteJsonFrameSafeAsync(new
                    {
                        type = "UNLOCK_CHALLENGE_RESPONSE",
                        requestId = reqId,
                        success = false,
                        reason = "Unlock authorization requires a paired device with POWER_ELEVATED"
                    }, ct);
                    break;
                }

                string? challenge = _unlockAuthorization.IssueChallenge(session.SessionId, device.Fingerprint, originalReqId);
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "UNLOCK_CHALLENGE_RESPONSE",
                    requestId = reqId,
                    success = challenge != null,
                    challenge = challenge ?? "",
                    expiresAt = DateTimeOffset.UtcNow.Add(UnlockAuthorizationService.ChallengeLifetime).ToUnixTimeMilliseconds(),
                    reason = challenge == null ? "Unable to issue unlock challenge" : "OK"
                }, ct);
                break;
            }

            case "PING":
                _logger.Debug($"PacketRouter: Received PING from '{device.DisplayName}'. Responding with PONG.");
                await session.WriteJsonFrameSafeAsync(new { type = "PONG", timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, ct);
                break;

            case "PONG":
                _logger.Debug($"PacketRouter: Received PONG from '{device.DisplayName}'.");
                session.RecordPongReceived();
                break;

            case "HANDSHAKE_PROOF":
                _logger.Debug($"PacketRouter: Received HANDSHAKE_PROOF from '{device.DisplayName}'. Responding with HANDSHAKE_VERIFIED.");
                await session.WriteJsonFrameSafeAsync(new { type = "HANDSHAKE_VERIFIED", status = "OK" }, ct);
                break;

            case "HANDSHAKE_VERIFIED":
                _logger.Debug($"PacketRouter: Received HANDSHAKE_VERIFIED from '{device.DisplayName}'.");
                break;

            case "COMMAND_EXECUTE":
                await HandleCommandAsync(doc, session, device, stream, ct);
                break;

            case "FILE_TRANSFER_TOKEN_REQUEST":
                _logger.Info($"PacketRouter: Received FILE_TRANSFER_TOKEN_REQUEST from '{device.DisplayName}'. Generating token for fingerprint '{device.Fingerprint}'.");
                if (!IsAttestationSatisfiedForSensitiveOp(session))
                {
                    _logger.Warning($"PacketRouter: Device '{device.DisplayName}' denied file transfer token (remote attestation required or failed).");
                    await session.WriteJsonFrameSafeAsync(new { type = "FILE_TRANSFER_TOKEN_RESPONSE", requestId = reqId, success = false, reason = "Remote hardware attestation required" }, ct);
                    break;
                }
                if (!_capabilityManager.HasCapability(device, "FILES"))
                {
                    _logger.Warning($"PacketRouter: Device '{device.DisplayName}' denied file transfer token (missing FILES capability).");
                    await session.WriteJsonFrameSafeAsync(new { type = "FILE_TRANSFER_TOKEN_RESPONSE", requestId = reqId, success = false, reason = "FILES capability required" }, ct);
                    break;
                }
                var token = _tokenStore.GenerateToken(TimeSpan.FromMinutes(60), device.Fingerprint, device.Capabilities);
                await session.WriteJsonFrameSafeAsync(new { type = "FILE_TRANSFER_TOKEN_RESPONSE", requestId = reqId, success = true, token = token, validForMinutes = 60 }, ct);
                break;

            case "ATTESTATION_CHALLENGE_REQUEST":
            {
                if (device.TrustState != DeviceTrustState.Paired && !session.HasPendingPairingCommit)
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "ATTESTATION_CHALLENGE", requestId = reqId, success = false, reason = "A paired device is required for remote attestation" }, ct);
                    break;
                }
                byte[]? challenge = _attestationChallenges.IssueChallenge(device.Fingerprint);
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
                var result = VerifyRemoteAttestation(doc.RootElement, device.Fingerprint, device.PublicKeySpkiBase64);
                session.Attestation.RecordResult(result);
                if (!result.IsValid)
                {
                    session.CancelPendingPairing();
                    _tokenStore.RevokeTokensForDevice(device.Fingerprint);
                    _logger.Warning($"PacketRouter: Remote attestation failed for '{device.DisplayName}': {result.Reason}");
                    _audit?.AttestationFailed(device.Fingerprint, "attestation_verification_failed");
                }
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "ATTESTATION_RESULT",
                    requestId = reqId,
                    success = result.IsValid,
                    reason = result.Reason,
                    securityLevel = result.AttestationSecurityLevel.ToString()
                }, ct);

                // Android persists both host identity keys and then acknowledges the
                // pairing commit. Do not send unsolicited frames before that acknowledgement.
                break;
            }

            case "PAIRING_COMMIT_ACK":
            {
                bool committed = session.HasPendingPairingCommit &&
                                 session.Attestation.IsCurrentlyValid() &&
                                 session.CommitPendingPairing();
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "PAIRING_COMMIT_RESULT",
                    requestId = reqId,
                    success = committed,
                    reason = committed ? "OK" : "Pairing commit rejected"
                }, ct);
                if (committed)
                    await session.SendInitialLaptopStateAsync(ct);
                else
                    session.CancelPendingPairing();
                break;
            }

            case "FS_LIST_RESULT":
            case "FS_DOWNLOAD_RESULT":
            case "FS_UPLOAD_RESULT":
            case "FS_TRANSFER_STATUS":
                FileTransferServer.HandleRemoteResponse(type, doc.RootElement.GetRawText(), session.Device?.Fingerprint, session.SessionId);
                break;

            // Terminal Frames
            case "TERMINAL_START":
            case "TERMINAL_INPUT":
            case "TERMINAL_CLOSE":
            case "TERMINAL_LIST":
                if (!IsAttestationSatisfiedForSensitiveOp(session))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Remote hardware attestation required" }, ct);
                    return;
                }
                if (!_capabilityManager.CanDeviceExecuteCommand(device, "terminal_input"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Terminal capability required" }, ct);
                    return;
                }

                var termPayload = JsonSerializer.Deserialize<Dictionary<string, object>>(doc.RootElement.GetRawText()) ?? new();
                termPayload["deviceId"] = device.DeviceId;

                if (type == "TERMINAL_START" || type == "TERMINAL_LIST")
                {
                    string? tRes = await _inputForwarder.RequestAsync(termPayload, reqId, TimeSpan.FromSeconds(5), ct);
                    if (tRes != null)
                    {
                        await session.WriteRawFrameSafeAsync(System.Text.Encoding.UTF8.GetBytes(tRes), ct);
                    }
                }
                else
                {
                    _inputForwarder.PostToHelper(termPayload);
                }
                break;

            // Notification Frames
            case "NOTIFICATION_EVENT": // Mirrored from phone to PC
                if (!_capabilityManager.HasCapability(device, "NOTIFICATIONS"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Notifications capability required" }, ct);
                    break;
                }
                string nTitle = doc.RootElement.TryGetProperty("title", out var ntProp) ? (ntProp.GetString() ?? "") : "";
                string nBody = doc.RootElement.TryGetProperty("body", out var nbProp) ? (nbProp.GetString() ?? "") : "";
                string nApp = doc.RootElement.TryGetProperty("app", out var naProp) ? (naProp.GetString() ?? "") : "Phone";
                _inputForwarder.PostToHelper(new { type = "NOTIFICATION_SHOW_DESKTOP", title = nTitle, body = nBody, app = nApp });
                break;

            case "NOTIFICATION_DISMISS":
                if (!_capabilityManager.HasCapability(device, "NOTIFICATIONS"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Notifications capability required" }, ct);
                    break;
                }
                _inputForwarder.PostToHelper(JsonSerializer.Deserialize<object>(doc.RootElement.GetRawText())!);
                break;

            // Fast-path Media & Audio Setters (Instant Fire-and-Forget, zero socket latency)
            case "MEDIA_CONTROL":
            case "AUDIO_APP_VOLUME_SET":
            case "SET_APP_VOLUME":
            case "AUDIO_APP_MUTE_SET":
            case "SET_APP_MUTE":
            case "AUDIO_DEFAULT_DEVICE_SET":
            case "SET_AUDIO_DEVICE":
            case "MIC_SET_STATE":
            case "SET_MIC_GAIN":
            case "SET_MIC_MUTE":
                if (!_capabilityManager.HasCapability(device, "MEDIA"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Media capability required" }, ct);
                    break;
                }
                _inputForwarder.PostToHelper(JsonSerializer.Deserialize<object>(doc.RootElement.GetRawText())!);
                break;

            // Media & Audio Queries (Asynchronous, Non-Blocking)
            case "MEDIA_GET_METADATA":
            case "AUDIO_SESSIONS_GET":
            case "AUDIO_DEVICES_GET":
            case "MIC_GET_STATE":
                if (!_capabilityManager.HasCapability(device, "MEDIA"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Media capability required" }, ct);
                    break;
                }
                {
                    var reqPayload = JsonSerializer.Deserialize<Dictionary<string, object>>(doc.RootElement.GetRawText()) ?? new();
                    reqPayload["requestId"] = reqId;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            string? mRes = await _inputForwarder.RequestAsync(reqPayload, reqId, TimeSpan.FromSeconds(5), ct);
                            if (mRes != null)
                            {
                                await session.WriteRawFrameSafeAsync(System.Text.Encoding.UTF8.GetBytes(mRes), ct);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.Warning($"Audio query {type} error: {ex.Message}");
                        }
                    }, ct);
                }
                break;

            // Fast-path Window Setters (Instant Fire-and-Forget)
            case "APP_LAUNCH":
            case "APP_SWITCH_WINDOW":
            case "WINDOW_FOCUS":
            case "WINDOW_SNAP":
            case "APP_SET_WINDOW_STATE":
            case "WINDOW_STATE":
            case "APP_CLOSE_WINDOW":
            case "WINDOW_CLOSE":
                if (!_capabilityManager.HasCapability(device, "APP_MANAGEMENT"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "App management capability required" }, ct);
                    break;
                }
                _inputForwarder.PostToHelper(JsonSerializer.Deserialize<object>(doc.RootElement.GetRawText())!);
                break;

            // App Management Queries (Asynchronous, Non-Blocking)
            case "APP_GET_INSTALLED":
            case "APP_GET_WINDOWS":
            case "GET_RUNNING_WINDOWS":
                if (!_capabilityManager.HasCapability(device, "APP_MANAGEMENT"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "App management capability required" }, ct);
                    break;
                }
                {
                    var reqPayload = JsonSerializer.Deserialize<Dictionary<string, object>>(doc.RootElement.GetRawText()) ?? new();
                    reqPayload["requestId"] = reqId;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            string? aRes = await _inputForwarder.RequestAsync(reqPayload, reqId, TimeSpan.FromSeconds(5), ct);
                            if (aRes != null)
                            {
                                await session.WriteRawFrameSafeAsync(System.Text.Encoding.UTF8.GetBytes(aRes), ct);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.Warning($"App query {type} error: {ex.Message}");
                        }
                    }, ct);
                }
                break;

            // Windows Administration Frames
            case "ADMIN_TELEMETRY_GET":
            case "GET_ADMIN_TELEMETRY":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                var telemetry = _adminManager.GetSystemTelemetry();
                await session.WriteJsonFrameSafeAsync(new { type = "ADMIN_TELEMETRY_RESPONSE", requestId = reqId, telemetry }, ct);
                break;

            case "HARDWARE_SPECS_GET":
            case "GET_HARDWARE_SPECS":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                var specs = _adminManager.GetHardwareSpecs();
                await session.WriteJsonFrameSafeAsync(new { type = "HARDWARE_SPECS_RESPONSE", requestId = reqId, specs }, ct);
                break;

            case "BATTERY_HEALTH_GET":
            case "GET_BATTERY_HEALTH":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                var bHealth = _adminManager.GetBatteryHealth();
                await session.WriteJsonFrameSafeAsync(new { type = "BATTERY_HEALTH_RESPONSE", requestId = reqId, batteryHealth = bHealth }, ct);
                break;

            case "BATTERY_REPORT_GENERATE":
            case "GENERATE_BATTERY_REPORT":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var bReport = _adminManager.GenerateBatteryReport();
                        await session.WriteJsonFrameSafeAsync(new { type = "BATTERY_REPORT_RESPONSE", requestId = reqId, batteryReport = bReport }, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning($"Battery report generation error: {ex.Message}");
                    }
                }, ct);
                break;

            case "POWER_PLANS_GET":
            case "GET_POWER_PLANS":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                var plans = _adminManager.GetPowerPlans();
                await session.WriteJsonFrameSafeAsync(new { type = "POWER_PLANS_RESPONSE", requestId = reqId, powerPlans = plans, plans }, ct);
                break;

            case "POWER_PLAN_SET":
            case "SET_POWER_PLAN":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                string pGuid = doc.RootElement.TryGetProperty("guid", out var gProp) ? (gProp.GetString() ?? "") : (doc.RootElement.TryGetProperty("planId", out var piProp) ? (piProp.GetString() ?? "") : "");
                bool pOk = _adminManager.SetActivePowerPlan(pGuid);
                await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = pOk }, ct);
                break;

            case "PRINTERS_GET":
            case "GET_PRINTERS":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                var printers = _adminManager.GetPrinters();
                await session.WriteJsonFrameSafeAsync(new { type = "PRINTERS_RESPONSE", requestId = reqId, printers }, ct);
                break;

            case "USB_DEVICES_GET":
            case "GET_USB_DEVICES":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                var usbList = _adminManager.GetUsbDevices();
                await session.WriteJsonFrameSafeAsync(new { type = "USB_DEVICES_RESPONSE", requestId = reqId, usbDevices = usbList, devices = usbList }, ct);
                break;

            case "SERVICES_GET":
            case "GET_SERVICES":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                string? sFilter = doc.RootElement.TryGetProperty("filter", out var fProp) ? fProp.GetString() : (doc.RootElement.TryGetProperty("search", out var sfProp) ? sfProp.GetString() : null);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var services = _adminManager.GetServices(sFilter);
                        await session.WriteJsonFrameSafeAsync(new { type = "SERVICES_RESPONSE", requestId = reqId, services }, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning($"Services get error: {ex.Message}");
                    }
                }, ct);
                break;

            case "SERVICE_CONTROL":
            case "CONTROL_SERVICE":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                string sName = doc.RootElement.TryGetProperty("serviceName", out var snProp) ? (snProp.GetString() ?? "") : (doc.RootElement.TryGetProperty("service", out var sProp) ? (sProp.GetString() ?? "") : "");
                string sAction = doc.RootElement.GetProperty("action").GetString() ?? "";
                bool sOk = _adminManager.ControlService(sName, sAction);
                await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = sOk }, ct);
                break;

            case "UPDATES_CHECK":
            case "CHECK_UPDATES":
                if (!_capabilityManager.HasCapability(device, "WINDOWS_ADMIN"))
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Windows admin capability required" }, ct);
                    break;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var updates = _adminManager.CheckWindowsUpdates();
                        await session.WriteJsonFrameSafeAsync(new { type = "UPDATES_RESPONSE", requestId = reqId, updates }, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning($"Windows update check error: {ex.Message}");
                    }
                }, ct);
                break;

            case "WORKFLOW_LIST":
            case "GET_WORKFLOWS":
            case "WORKFLOW_SAVE":
            case "SAVE_WORKFLOW":
            case "WORKFLOW_DELETE":
            case "DELETE_WORKFLOW":
            case "WORKFLOW_RUN":
            case "RUN_WORKFLOW":
                _logger.Warning($"PacketRouter: Workflow protocol '{type}' rejected — workflow feature removed.");
                await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_ACTION", requestId = reqId, success = false, reason = "Workflow feature not supported" }, ct);
                break;

            default:
                _logger.Debug($"PacketRouter: Unhandled frame type '{type}' from '{device.DisplayName}'.");
                break;
        }
    }

    private static bool IsProtectedFrame(string type) =>
        // Multi-frame challenge protocols correlate their response with the original requestId.
        // Their one-time challenge stores provide replay protection for the response itself.
        type is not ("PING" or "PONG" or "HANDSHAKE_PROOF" or "HANDSHAKE_VERIFIED" or
                     "UNLOCK_CHALLENGE_REQUEST" or "ATTESTATION_RESPONSE");

    private async Task HandleCommandAsync(JsonDocument doc, TetherSession session, TetherDevice device, Stream stream, CancellationToken ct)
    {
        CommandExecute? cmd;
        try { cmd = JsonSerializer.Deserialize<CommandExecute>(doc.RootElement.GetRawText()); }
        catch { return; }

        if (cmd == null || string.IsNullOrEmpty(cmd.Command)) return;

        // Device-scoped replay protection survives reconnects, so a captured command cannot be
        // replayed from a fresh session within the freshness window. The number of device guards
        // is itself bounded so an authenticated device flood cannot grow state without limit.
        if (!_deviceReplayGuards.TryGetValue(device.Fingerprint, out var deviceReplayGuard))
        {
            if (_deviceReplayGuards.Count >= MaxDeviceReplayGuards)
            {
                _logger.Warning($"PacketRouter: Replay guard capacity exhausted; rejecting command from '{device.DisplayName}'.");
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CONFIRM_COMMAND",
                    requestId = cmd.RequestId,
                    confirmedCommand = cmd.Command,
                    success = false,
                    reason = "Replay protection capacity exhausted"
                }, ct);
                return;
            }
            deviceReplayGuard = _deviceReplayGuards.GetOrAdd(device.Fingerprint, _ => new ReplayGuard());
        }

        if (!deviceReplayGuard.TryAccept(cmd.RequestId, cmd.Timestamp, requireTimestamp: true, out string replayReason))
        {
            _logger.Warning($"PacketRouter: Command replay protection rejected '{cmd.Command}' from '{device.DisplayName}': {replayReason}.");
            await session.WriteJsonFrameSafeAsync(new
            {
                type = "CONFIRM_COMMAND",
                requestId = cmd.RequestId,
                confirmedCommand = cmd.Command,
                success = false,
                reason = $"Replay protection: {replayReason}"
            }, ct);
            return;
        }

        if (!_capabilityManager.CanDeviceExecuteCommand(device, cmd.Command))
        {
            _logger.Warning($"PacketRouter: Capability check failed for command '{cmd.Command}' from '{device.DisplayName}'.");
            await session.WriteJsonFrameSafeAsync(new
            {
                type = "CONFIRM_COMMAND",
                confirmedCommand = cmd.Command,
                success = false,
                reason = "Capability check failed"
            }, ct);
            return;
        }

        string? requiredCap = CapabilityManager.MapCommandToCapability(cmd.Command);
        if (requiredCap is not (null or "MEDIA" or "NOTIFICATIONS") && !IsAttestationSatisfiedForSensitiveOp(session))
        {
            _logger.Warning($"PacketRouter: Remote attestation check failed for sensitive command '{cmd.Command}' from '{device.DisplayName}'.");
            await session.WriteJsonFrameSafeAsync(new
            {
                type = "CONFIRM_COMMAND",
                requestId = cmd.RequestId,
                confirmedCommand = cmd.Command,
                success = false,
                reason = "Remote hardware attestation required"
            }, ct);
            return;
        }

        _logger.Info($"PacketRouter: Command accepted for '{device.DisplayName}': {cmd.Command} (requestId={cmd.RequestId}).");

        string cmdLower = cmd.Command.Trim().ToLowerInvariant();
        if (cmdLower is "clipboard_copy" || cmdLower is "clipboard_paste")
        {
            await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_COMMAND", confirmedCommand = cmd.Command, success = false, reason = "Clipboard sync removed" }, ct);
            return;
        }
        if (cmdLower is "notification_dismiss")
        {
            _inputForwarder.PostToHelper(JsonSerializer.Deserialize<object>(doc.RootElement.GetRawText())!);
            await session.WriteJsonFrameSafeAsync(new { type = "CONFIRM_COMMAND", confirmedCommand = cmd.Command, success = true, reason = "OK" }, ct);
            return;
        }

        if (cmdLower is "laptop_state_get" or "get_laptop_state" or "laptop_state")
        {
            _logger.Info($"PacketRouter: Building LAPTOP_STATE snapshot for '{device.DisplayName}'.");

            LaptopSnapshot snap;
            try
            {
                snap = LaptopStateCollector.GetLaptopSnapshot(_logger);
            }
            catch (Exception ex)
            {
                _logger.Warning($"PacketRouter: LaptopSnapshot collection failed: {ex.Message}");
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CONFIRM_COMMAND",
                    confirmedCommand = cmd.Command,
                    success = false,
                    reason = "Laptop state collection failed"
                }, ct);
                return;
            }

            await session.WriteJsonFrameSafeAsync(new
            {
                type = "LAPTOP_STATE",
                batteryLevel = snap.BatteryLevel,
                batteryPercent = snap.BatteryLevel,
                isCharging = snap.IsCharging,
                lockState = snap.LockState,
                wallpaperB64 = snap.WallpaperB64,
                wallpaperHash = snap.WallpaperHash,
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            }, ct);

            await session.WriteJsonFrameSafeAsync(new
            {
                type = "CONFIRM_COMMAND",
                confirmedCommand = cmd.Command,
                success = true,
                reason = "OK"
            }, ct);

            return;
        }

        if (cmdLower == "unlock")
        {
            string unlockReason;
            bool unlockAuthorized;

            if (device.TrustState != DeviceTrustState.Paired)
            {
                unlockReason = "Device is not paired";
                unlockAuthorized = false;
            }
            else if (string.IsNullOrWhiteSpace(device.UnlockPublicKeySpkiBase64))
            {
                unlockReason = "No biometric unlock key is enrolled for this device";
                unlockAuthorized = false;
            }
            else
            {
                unlockAuthorized = _unlockAuthorization.TryAuthorize(
                    session.SessionId,
                    device.Fingerprint,
                    cmd.RequestId,
                    cmd.UnlockChallenge,
                    cmd.UnlockProof,
                    cmd.Timestamp,
                    device.UnlockPublicKeySpkiBase64,
                    device.PqcPublicKeyBase64,
                    cmd.PqcUnlockProof,
                    out unlockReason,
                    identityPublicKeySpkiBase64: device.PublicKeySpkiBase64);
            }

            if (!unlockAuthorized)
            {
                _logger.Warning($"PacketRouter: Unlock denied for '{device.DisplayName}': {unlockReason}.");
                _audit?.UnlockDenied(device.Fingerprint, unlockReason);
                await session.WriteJsonFrameSafeAsync(new
                {
                    type = "CONFIRM_COMMAND",
                    requestId = cmd.RequestId,
                    confirmedCommand = cmd.Command,
                    success = false,
                    reason = $"Unlock authorization failed: {unlockReason}"
                }, ct);
                return;
            }
        }

        bool executed = HardwareExecutor.ExecuteCommand(cmd.Command, _logger, out int currentVol);
        int currentBri = -1;

        _eventBus.Publish(new TetherEvent
        {
            EventType = TetherEventType.HARDWARE_SYNC_REQUESTED,
            Source = "PacketRouter",
            PayloadJson = JsonSerializer.Serialize(new
            {
                HardwareAction = cmd.Command,
                ExecutedBy = device.DisplayName,
                Success = executed
            })
        });

        if (cmdLower == "unlock" && !executed)
        {
            _audit?.UnlockDenied(device.Fingerprint, "unlock_execution_failed");
        }

        if (cmdLower == "panic")
        {
            long.TryParse(cmd.RequestId, out long seq);
            string panicSessionId = _panicManager.TriggerPanic(sequenceNumber: seq);
            _logger.Warning($"PacketRouter: Triggered panic lock with session {panicSessionId}");
        }
        else if (cmdLower == "unlock" && executed)
        {
            _eventBus.Publish(new TetherEvent
            {
                EventType = TetherEventType.PHONE_UNLOCKED,
                Source = "PacketRouter",
                PayloadJson = JsonSerializer.Serialize(new { command = "unlock" })
            });

            if (_panicManager.ActivePanicSessionId != null)
            {
                long.TryParse(cmd.RequestId, out long seq);
                _panicManager.ClearPanic(_panicManager.ActivePanicSessionId, sequenceNumber: seq);
                _logger.Info("PacketRouter: Cleared panic lock upon workstation unlock.");
            }
        }
        else if (cmdLower.StartsWith("deny_provider:") || cmdLower.StartsWith("deny_cred_provider:"))
        {
            string guidStr = cmd.Command.Substring(cmd.Command.IndexOf(':') + 1).Trim();
            if (Guid.TryParse(guidStr, out var provGuid))
            {
                _panicManager.RecordIndependentDenial(provGuid);
                _logger.Warning($"PacketRouter: Recorded independent denial for provider {provGuid}");
            }
        }

        if (cmdLower.StartsWith("volume_") || cmdLower.StartsWith("set_volume:") || cmdLower.StartsWith("vol_") ||
            cmdLower.StartsWith("brightness_") || cmdLower.StartsWith("set_brightness:") || cmdLower.StartsWith("bright_") ||
            cmd.Command.Equals("volume_get", StringComparison.OrdinalIgnoreCase) ||
            cmd.Command.Equals("vol_get", StringComparison.OrdinalIgnoreCase) ||
            cmd.Command.Equals("get_volume", StringComparison.OrdinalIgnoreCase) ||
            cmd.Command.Equals("brightness_get", StringComparison.OrdinalIgnoreCase) ||
            cmd.Command.Equals("bright_get", StringComparison.OrdinalIgnoreCase) ||
            cmd.Command.Equals("get_brightness", StringComparison.OrdinalIgnoreCase) ||
            cmd.Command.Equals("laptop_state_get", StringComparison.OrdinalIgnoreCase) ||
            cmd.Command.Equals("get_laptop_state", StringComparison.OrdinalIgnoreCase))
        {
            if (currentVol < 0) currentVol = HardwareExecutor.GetSystemVolumeLevel(_logger);
            currentBri = HardwareExecutor.GetSystemBrightnessLevelInUserSession(_logger);
            bool isMuted = HardwareExecutor.GetSystemMuteInUserSession(_logger);

            var snap = LaptopStateCollector.GetLaptopSnapshot(_logger);
            await session.WriteJsonFrameSafeAsync(new
            {
                type = "HARDWARE_METRICS",
                volumeLevel = currentVol,
                isMuted = isMuted,
                brightnessLevel = currentBri,
                batteryLevel = snap.BatteryLevel,
                batteryPercent = snap.BatteryLevel,
                isCharging = snap.IsCharging,
                lockState = snap.LockState,
                wallpaperB64 = snap.WallpaperB64
            }, ct);
        }

        await session.WriteJsonFrameSafeAsync(new
        {
            type = "CONFIRM_COMMAND",
            requestId = cmd.RequestId,
            confirmedCommand = cmd.Command,
            success = executed,
            reason = executed ? "OK" : "Hardware execution failed",
            volumeLevel = currentVol,
            isMuted = HardwareExecutor.GetSystemMuteInUserSession(_logger),
            brightnessLevel = currentBri
        }, ct);
    }

    private AndroidAttestationResult VerifyRemoteAttestation(JsonElement root, string deviceFingerprint, string deviceSpkiBase64)
    {
        try
        {
            string challengeB64 = root.TryGetProperty("challenge", out var cProp) ? (cProp.GetString() ?? "") : "";
            string sigB64 = root.TryGetProperty("signature", out var sProp) ? (sProp.GetString() ?? "") : "";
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

            var chain = new System.Collections.Generic.List<byte[]>();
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
