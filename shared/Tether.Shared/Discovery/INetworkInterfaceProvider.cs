using System.Net.NetworkInformation;

namespace Tether.Shared.Discovery;

public interface INetworkInterfaceProvider
{
    bool IsAllowedInterface(string name, string description, NetworkInterfaceType type, OperationalStatus status);
    bool IsAllowedInterface(NetworkInterface ni) =>
        IsAllowedInterface(ni.Name, ni.Description, ni.NetworkInterfaceType, ni.OperationalStatus);
}
