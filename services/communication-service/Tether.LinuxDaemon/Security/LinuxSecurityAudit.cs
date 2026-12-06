using System;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Logging;
using Tether.EventBus;
using Tether.Shared.Events;

namespace Tether.LinuxDaemon.Security;

/// <summary>Sanitized security audit output for journald/syslog; never read as authorization state.</summary>
public sealed class LinuxSecurityAudit
{
    private readonly ILogger<LinuxSecurityAudit> _logger;

    public LinuxSecurityAudit(ILogger<LinuxSecurityAudit> logger, IEventBus eventBus)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(eventBus);
        eventBus.Subscribe(ObserveEvent);
    }

    public void PairingAttempt(string? remoteAddress, string fingerprint) =>
        _logger.LogInformation(new EventId(6100, "PairingAttempt"),
            "TETHER SECURITY AUDIT 6100 | Pairing attempt | Remote={RemoteAddress} | Device={DeviceFingerprint}",
            SafeAddress(remoteAddress), SafeFingerprint(fingerprint));

    public void PairingDenied(string? remoteAddress, string fingerprint, string reasonCode) =>
        _logger.LogWarning(new EventId(6101, "PairingDenied"),
            "TETHER SECURITY AUDIT 6101 | Pairing denied | Remote={RemoteAddress} | Device={DeviceFingerprint} | Reason={ReasonCode}",
            SafeAddress(remoteAddress), SafeFingerprint(fingerprint), SafeReason(reasonCode));

    public void PairingSucceeded(string fingerprint) =>
        _logger.LogInformation(new EventId(6102, "PairingSucceeded"),
            "TETHER SECURITY AUDIT 6102 | Pairing completed | Device={DeviceFingerprint}",
            SafeFingerprint(fingerprint));

    public void UnlockDenied(string fingerprint, string reasonCode) =>
        _logger.LogWarning(new EventId(6201, "UnlockDenied"),
            "TETHER SECURITY AUDIT 6201 | Phone unlock denied | Device={DeviceFingerprint} | Reason={ReasonCode}",
            SafeFingerprint(fingerprint), SafeReason(reasonCode));

    public void AttestationFailed(string fingerprint, string reasonCode) =>
        _logger.LogWarning(new EventId(6204, "AttestationFailed"),
            "TETHER SECURITY AUDIT 6204 | Remote attestation failed | Device={DeviceFingerprint} | Reason={ReasonCode}",
            SafeFingerprint(fingerprint), SafeReason(reasonCode));

    private void ObserveEvent(TetherEvent evt)
    {
        if (evt is null || string.Equals(evt.Source, nameof(LinuxSecurityAudit), StringComparison.Ordinal)) return;
        string session = SafeIdentifier(evt.SessionId);
        switch (evt.EventType)
        {
            case TetherEventType.PHONE_UNLOCKED:
                _logger.LogInformation(new EventId(6202, "UnlockSucceeded"), "TETHER SECURITY AUDIT 6202 | Phone unlock completed | Session={SessionId}", session);
                break;
            case TetherEventType.PANIC_TRIGGERED:
                _logger.LogWarning(new EventId(6301, "PanicTriggered"), "TETHER SECURITY AUDIT 6301 | Panic lockdown activated | Session={SessionId}", session);
                break;
            case TetherEventType.PANIC_CLEARED:
                _logger.LogInformation(new EventId(6302, "PanicCleared"), "TETHER SECURITY AUDIT 6302 | Panic lockdown cleared | Session={SessionId}", session);
                break;
            case TetherEventType.AUTH_FAILURE:
                _logger.LogWarning(new EventId(6203, "AuthenticationDenied"), "TETHER SECURITY AUDIT 6203 | Authentication failure recorded | Session={SessionId}", session);
                break;
            case TetherEventType.PAIRING_INVALIDATED:
                _logger.LogWarning(new EventId(6103, "PairingInvalidated"), "TETHER SECURITY AUDIT 6103 | Paired-device trust invalidated | Session={SessionId}", session);
                break;
            case TetherEventType.FORGET_PHONE:
                _logger.LogInformation(new EventId(6104, "DeviceForgotten"), "TETHER SECURITY AUDIT 6104 | Paired device forgotten | Session={SessionId}", session);
                break;
        }
    }

    private static string SafeAddress(string? value) => IPAddress.TryParse(value, out var ip) ? ip.ToString() : "unknown";

    private static string SafeFingerprint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "unknown";
        string safe = new(value.Where(Uri.IsHexDigit).Take(16).ToArray());
        return safe.Length == 0 ? "unknown" : safe;
    }

    private static string SafeReason(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "unspecified";
        string safe = new(value.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_').Take(64).ToArray());
        return safe.Length == 0 ? "unspecified" : safe;
    }

    private static string SafeIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "none";
        string safe = new(value.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_').Take(48).ToArray());
        return safe.Length == 0 ? "none" : safe;
    }
}
