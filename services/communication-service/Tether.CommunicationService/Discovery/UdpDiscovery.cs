using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using Tether.CommunicationService.Security;
using Tether.Shared.Discovery;
using Tether.Shared.Logging;
using Tether.Shared.Network;
using Tether.Shared.Security;

namespace Tether.CommunicationService.Discovery;

public sealed class UdpDiscovery : IDisposable
{
    public const int UdpPort = NetworkConstants.DiscoveryPort;
    public const int TcpPort = NetworkConstants.ControlPort;
    public const int MaxPayloadBytes = DiscoveryPolicy.MaxPayloadBytes;
    public const int MinPayloadBytes = DiscoveryPolicy.MinPayloadBytes;
    public const int MaxProbesPerSecondPerIp = DiscoveryPolicy.MaxProbesPerSecondPerIp;
    public const int MaxProbesPerSecondGlobal = DiscoveryPolicy.MaxProbesPerSecondGlobal;

    private static readonly WindowsInterfaceProvider InterfaceProvider = new();
    private readonly UdpDiscoveryHost _host;

    public string? LastDiscoveryIp => _host.LastDiscoveryIp;
    internal DiscoveryRateLimiter RateLimiter => _host.RateLimiter;

    public UdpDiscovery(ITetherLogger logger, WindowsIdentity identity)
    {
        _host = new UdpDiscoveryHost(
            logger,
            InterfaceProvider,
            () => new DiscoveryHostConfig(
                DeviceId: identity.DeviceId,
                DeviceName: identity.DeviceName,
                OsName: "windows",
                Capabilities: Worker.AdvertisedCaps,
                PqcSupported: true,
                UdpPort: UdpPort,
                TcpPort: TcpPort,
                FileTransferPort: NetworkConstants.FileTransferPort,
                IncludeSubnetGateways: false));
    }

    public static bool IsValidDeviceId(string? id) => DiscoveryPolicy.IsValidDeviceId(id);
    public static bool IsPrivateIpv4(IPAddress addr) => DiscoveryPolicy.IsPrivateIpv4(addr);
    public static bool IsPrivateOrLinkLocalAddress(IPAddress addr) => DiscoveryPolicy.IsPrivateOrLinkLocalAddress(addr);

    public static bool IsAllowedInterface(string name, string description, NetworkInterfaceType type, OperationalStatus status) =>
        InterfaceProvider.IsAllowedInterface(name, description, type, status);

    public static bool IsAllowedInterface(NetworkInterface ni) =>
        InterfaceProvider.IsAllowedInterface(ni.Name, ni.Description, ni.NetworkInterfaceType, ni.OperationalStatus);

    public static List<IPEndPoint> GetDiscoveryTargetEndPoints(int port) =>
        UdpDiscoveryHost.GetDiscoveryTargetEndPoints(port, InterfaceProvider, includeSubnetGateways: false);

    public void Start() => _host.Start();
    public void Stop() => _host.Stop();
    public void Dispose() => _host.Dispose();

    internal bool CheckRateLimit(IPAddress remoteIp) => _host.CheckRateLimit(remoteIp);

    internal bool ValidateInboundProbe(byte[] buffer, IPEndPoint remoteEndPoint, out string? probeDeviceId) =>
        _host.ValidateInboundProbe(buffer, remoteEndPoint, out probeDeviceId);

    private sealed class WindowsInterfaceProvider : INetworkInterfaceProvider
    {
        public bool IsAllowedInterface(string name, string description, NetworkInterfaceType type, OperationalStatus status)
        {
            if (status != OperationalStatus.Up) return false;
            if (type is NetworkInterfaceType.Loopback or
                NetworkInterfaceType.Tunnel or
                NetworkInterfaceType.Ppp or
                NetworkInterfaceType.Slip)
            {
                return false;
            }
            int typeVal = (int)type;
            if (typeVal is 243 or 244) return false;
            string desc = (description + " " + name).ToLowerInvariant();
            if (desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("vmware") ||
                desc.Contains("wsl") || desc.Contains("tap-") || desc.Contains("wireguard") ||
                desc.Contains("tailscale") || desc.Contains("zerotier") || desc.Contains("cisco") ||
                desc.Contains("cellular") || desc.Contains("mobile broadband") || desc.Contains("wwan"))
            {
                return false;
            }
            return true;
        }
    }
}
