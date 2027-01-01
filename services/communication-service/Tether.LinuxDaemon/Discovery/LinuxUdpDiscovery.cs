using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Tether.Shared.Discovery;
using Tether.Shared.Logging;
using Tether.Shared.Network;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.Discovery;

public sealed class LinuxUdpDiscovery : IDisposable
{
    public const int UdpPort = NetworkConstants.DiscoveryPort;
    public const int TcpPort = NetworkConstants.ControlPort;
    public const int MaxPayloadBytes = DiscoveryPolicy.MaxPayloadBytes;
    public const int MinPayloadBytes = DiscoveryPolicy.MinPayloadBytes;

    private static readonly LinuxInterfaceProvider InterfaceProvider = new();
    private readonly UdpDiscoveryHost _host;

    public string? LastDiscoveryIp => _host.LastDiscoveryIp;

    public LinuxUdpDiscovery(ITetherLogger logger, IHostIdentity identity)
    {
        _host = new UdpDiscoveryHost(
            logger,
            InterfaceProvider,
            () => new DiscoveryHostConfig(
                DeviceId: identity.DeviceId,
                DeviceName: identity.DeviceName,
                OsName: "linux",
                Capabilities: TetherCapabilities.FormatLinuxSupported(),
                PqcSupported: true,
                UdpPort: UdpPort,
                TcpPort: TcpPort,
                FileTransferPort: NetworkConstants.FileTransferPort,
                IncludeSubnetGateways: true));
    }

    public static bool IsValidDeviceId(string? id) => DiscoveryPolicy.IsValidDeviceId(id);
    public static bool IsPrivateIpv4(IPAddress addr) => DiscoveryPolicy.IsPrivateIpv4(addr);
    public static bool IsPrivateOrLinkLocalAddress(IPAddress addr) => DiscoveryPolicy.IsPrivateOrLinkLocalAddress(addr);

    public static bool IsAllowedInterface(string name, string description, NetworkInterfaceType type, OperationalStatus status) =>
        InterfaceProvider.IsAllowedInterface(name, description, type, status);

    public static bool IsAllowedInterface(NetworkInterface ni) =>
        InterfaceProvider.IsAllowedInterface(ni.Name, ni.Description, ni.NetworkInterfaceType, ni.OperationalStatus);

    public static List<IPEndPoint> GetDiscoveryTargetEndPoints(int port) =>
        UdpDiscoveryHost.GetDiscoveryTargetEndPoints(port, InterfaceProvider, includeSubnetGateways: true);

    public bool ValidateInboundProbe(byte[] buffer, IPEndPoint remoteEndPoint, out string? probeDeviceId) =>
        _host.ValidateInboundProbe(buffer, remoteEndPoint, out probeDeviceId);

    public void Start() => _host.Start();
    public void Stop() => _host.Stop();
    public void Dispose() => _host.Dispose();

    private sealed class LinuxInterfaceProvider : INetworkInterfaceProvider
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
            string desc = (description + " " + name).ToLowerInvariant();
            if (desc.Contains("virtual") || desc.Contains("docker") || desc.Contains("virbr") ||
                desc.Contains("vbox") || desc.Contains("tap") || desc.Contains("tun") ||
                desc.Contains("wireguard") || desc.Contains("tailscale") ||
                desc.Contains("zerotier") || desc.Contains("dummy") || desc.Contains("cni") ||
                Regex.IsMatch(desc, @"(^|[\s,;:_-])wg\d*($|[\s,;:_-])"))
            {
                return false;
            }
            return true;
        }
    }
}
