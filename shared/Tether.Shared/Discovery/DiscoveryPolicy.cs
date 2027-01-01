using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tether.Shared.Network;

namespace Tether.Shared.Discovery;

public static class DiscoveryPolicy
{
    public const int MaxPayloadBytes = 1024;
    public const int MinPayloadBytes = 10;
    public const int MaxProbesPerSecondPerIp = DiscoveryRateLimiter.DefaultMaxPerIpPerSecond;
    public const int MaxProbesPerSecondGlobal = DiscoveryRateLimiter.DefaultMaxGlobalPerSecond;
    public const string ProbeMessageType = "TETHER_DISCOVERY_PROBE";

    private static readonly Regex DeviceIdRegex = new(@"^[a-zA-Z0-9_\-\.:]{1,128}$", RegexOptions.Compiled);

    public static bool IsValidDeviceId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 128 && DeviceIdRegex.IsMatch(id);

    public static bool IsPrivateIpv4(IPAddress addr)
    {
        if (addr.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = addr.GetAddressBytes();
        if (b[0] == 10) return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
        if (b[0] == 192 && b[1] == 168) return true;
        if (b[0] == 169 && b[1] == 254) return true;
        return false;
    }

    public static bool IsPrivateOrLinkLocalAddress(IPAddress addr)
    {
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        if (addr.AddressFamily == AddressFamily.InterNetwork) return IsPrivateIpv4(addr);
        if (addr.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(addr)) return false;
            byte[] b = addr.GetAddressBytes();
            if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80) return true;
            if ((b[0] & 0xfe) == 0xfc) return true;
        }
        return false;
    }

    public static bool ValidateProbe(
        byte[] buffer,
        IPEndPoint remoteEndPoint,
        DiscoveryRateLimiter rateLimiter,
        out string? probeDeviceId)
    {
        probeDeviceId = null;
        if (buffer.Length < MinPayloadBytes || buffer.Length > MaxPayloadBytes)
            return false;

        var remoteIp = remoteEndPoint.Address;
        if (remoteIp.IsIPv4MappedToIPv6) remoteIp = remoteIp.MapToIPv4();
        if (!IsPrivateOrLinkLocalAddress(remoteIp))
            return false;

        if (!rateLimiter.CheckAllowed(remoteIp.ToString()))
            return false;

        try
        {
            string jsonStr = Encoding.UTF8.GetString(buffer);
            using var doc = JsonDocument.Parse(jsonStr);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp))
                return false;
            if (!string.Equals(typeProp.GetString(), ProbeMessageType, StringComparison.Ordinal))
                return false;

            if (doc.RootElement.TryGetProperty("deviceId", out var devIdProp))
            {
                string devId = devIdProp.GetString() ?? "";
                if (!string.IsNullOrEmpty(devId))
                {
                    if (!IsValidDeviceId(devId)) return false;
                    probeDeviceId = devId;
                }
            }
            if (doc.RootElement.TryGetProperty("tcpPort", out var portProp))
            {
                if (!portProp.TryGetInt32(out int port) || port != NetworkConstants.ControlPort)
                    return false;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
