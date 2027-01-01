using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Tether.Shared.Protocol;

namespace Tether.Shared.Sessions;

public static class SessionPolicy
{
    public const int MaxConcurrentSessions = 16;
    public const int MaxSessionsPerIp = 5;
    public const int MaxConnectionsPerMinutePerIp = 60;
    public const int MaxTrackedIps = 1024;

    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan ProofTimeout = TimeSpan.FromSeconds(15);

    private static readonly Regex DeviceIdRegex = new(@"^[a-zA-Z0-9_\-\.:]{1,128}$", RegexOptions.Compiled);

    public static bool IsValidDeviceId(string? deviceId) =>
        string.IsNullOrEmpty(deviceId) || DeviceIdRegex.IsMatch(deviceId);

    public static bool ValidateHandshakeInit([NotNullWhen(true)] HandshakeInit? init, out string reason)
    {
        reason = "";
        if (init == null ||
            !string.Equals(init.Type, "HANDSHAKE_INIT", StringComparison.Ordinal) ||
            string.IsNullOrEmpty(init.PublicKey) ||
            string.IsNullOrWhiteSpace(init.PqcPublicKey) ||
            string.IsNullOrWhiteSpace(init.Nonce))
        {
            reason = "bad type or missing identity fields";
            return false;
        }
        if (!ProtocolVersion.IsSupported(init.Version))
        {
            reason = $"unsupported protocol version '{init.Version}' (expected '{ProtocolVersion.Current}')";
            return false;
        }
        if (!IsValidDeviceId(init.DeviceId))
        {
            reason = "invalid deviceId format";
            return false;
        }
        return true;
    }
}
