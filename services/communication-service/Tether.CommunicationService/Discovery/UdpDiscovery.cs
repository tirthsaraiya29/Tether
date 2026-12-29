using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Tether.CommunicationService.Security;
using Tether.Shared.Logging;
using Tether.Shared.Network;

namespace Tether.CommunicationService.Discovery;

/// <summary>
/// Fast UDP Broadcast Discovery Listener & Responder (KDE Connect Style).
/// Listens on UDP port for discovery probes from Tether Android devices
/// and broadcasts discovery pongs over local subnets, directed broadcasts,
/// and default gateways (supporting Android mobile hotspot networks).
/// Enforces local-subnet isolation, rate limiting, and strict packet validation.
/// </summary>
public sealed class UdpDiscovery : IDisposable
{
    public const int UdpPort = NetworkConstants.DiscoveryPort;
    public const int TcpPort = NetworkConstants.ControlPort;
    public const int MaxPayloadBytes = 1024;
    public const int MinPayloadBytes = 10;
    public const int MaxProbesPerSecondPerIp = 5;
    public const int MaxProbesPerSecondGlobal = 30;

    private static readonly Regex DeviceIdRegex = new(@"^[a-zA-Z0-9_\-\.:]{1,128}$", RegexOptions.Compiled);

    private readonly ITetherLogger _logger;
    private readonly WindowsIdentity _identity;
    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private readonly List<Task> _sendTasks = new();
    private readonly object _sendTasksLock = new();
    private readonly NetworkAddressChangedEventHandler _addressChangedHandler;
    private readonly NetworkAvailabilityChangedEventHandler _availabilityChangedHandler;
    private Action? _triggerBurst;

    private readonly DiscoveryRateLimiter _rateLimiter = new();

    public string? LastDiscoveryIp { get; private set; }

    public UdpDiscovery(ITetherLogger logger, WindowsIdentity identity)
    {
        _logger = logger;
        _identity = identity;
        _addressChangedHandler = (_, _) => _triggerBurst?.Invoke();
        _availabilityChangedHandler = (_, _) => _triggerBurst?.Invoke();
    }

    public static bool IsValidDeviceId(string? id)
    {
        return !string.IsNullOrWhiteSpace(id) && id.Length <= 128 && DeviceIdRegex.IsMatch(id);
    }

    public static bool IsPrivateIpv4(IPAddress addr)
    {
        if (addr.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = addr.GetAddressBytes();

        // 10.0.0.0/8
        if (b[0] == 10) return true;
        // 172.16.0.0/12
        if (b[0] == 172 && (b[1] >= 16 && b[1] <= 31)) return true;
        // 192.168.0.0/16
        if (b[0] == 192 && b[1] == 168) return true;
        // Link-local 169.254.0.0/16
        if (b[0] == 169 && b[1] == 254) return true;

        // Reject 100.64.0.0/10 (CGNAT), 127.0.0.0/8 (loopback), 224+/multicast, 0.0.0.0, 255.255.255.255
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
            // fe80::/10 link-local
            if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80) return true;
            // fc00::/7 unique local
            if ((b[0] & 0xfe) == 0xfc) return true;
        }
        return false;
    }

    public static bool IsAllowedInterface(string name, string description, NetworkInterfaceType type, OperationalStatus status)
    {
        if (status != OperationalStatus.Up) return false;
        if (type is NetworkInterfaceType.Loopback or
            NetworkInterfaceType.Tunnel or
            NetworkInterfaceType.Ppp or
            NetworkInterfaceType.Slip)
        {
            return false;
        }

        // Exclude WWAN / Cellular interface type IDs if present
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

    public static bool IsAllowedInterface(NetworkInterface ni)
    {
        return IsAllowedInterface(ni.Name, ni.Description, ni.NetworkInterfaceType, ni.OperationalStatus);
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        try
        {
            NetworkChange.NetworkAddressChanged += _addressChangedHandler;
            NetworkChange.NetworkAvailabilityChanged += _availabilityChangedHandler;
        }
        catch { }
        _workerTask = Task.Run(() => RunDiscoveryLoopAsync(_cts.Token));
        _logger.Info($"UDP Discovery (KDE Connect style) active on port {UdpPort}.");
    }

    public void Stop()
    {
        try
        {
            NetworkChange.NetworkAddressChanged -= _addressChangedHandler;
            NetworkChange.NetworkAvailabilityChanged -= _availabilityChangedHandler;
        }
        catch { }
        _triggerBurst = null;
        try { _cts?.Cancel(); } catch { }
        try { _workerTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        Task[] pendingSends;
        lock (_sendTasksLock)
        {
            pendingSends = _sendTasks.ToArray();
            _sendTasks.Clear();
        }
        try { Task.WhenAll(pendingSends).Wait(TimeSpan.FromSeconds(2)); } catch { }
        try { _udpClient?.Close(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        _udpClient = null;
        _rateLimiter.Reset();
    }

    public void Dispose() => Stop();

    internal DiscoveryRateLimiter RateLimiter => _rateLimiter;

    public static List<IPEndPoint> GetDiscoveryTargetEndPoints(int port)
    {
        var targets = new List<IPEndPoint>();

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!IsAllowedInterface(ni)) continue;

                var ipProps = ni.GetIPProperties();
                var subnets = new List<(byte[] netBytes, byte[] maskBytes)>();

                // 1. Unicast addresses and directed subnet broadcasts
                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (!IsPrivateIpv4(unicast.Address)) continue;

                    if (unicast.IPv4Mask != null)
                    {
                        var ipBytes = unicast.Address.GetAddressBytes();
                        var maskBytes = unicast.IPv4Mask.GetAddressBytes();
                        var bcastBytes = new byte[4];
                        var netBytes = new byte[4];
                        for (int i = 0; i < 4; i++)
                        {
                            netBytes[i] = (byte)(ipBytes[i] & maskBytes[i]);
                            bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                        }
                        subnets.Add((netBytes, maskBytes));

                        var subnetBcast = new IPAddress(bcastBytes);
                        if (!targets.Any(t => t.Address.Equals(subnetBcast)))
                        {
                            targets.Add(new IPEndPoint(subnetBcast, port));
                        }
                    }
                }

                // 2. Default Gateways (on an Android mobile hotspot, the gateway is the phone itself)
                // Associate gateway strictly with the interface subnet
                foreach (var gw in ipProps.GatewayAddresses)
                {
                    if (IsPrivateIpv4(gw.Address))
                    {
                        var gwBytes = gw.Address.GetAddressBytes();
                        bool inSubnet = false;
                        foreach (var (netBytes, maskBytes) in subnets)
                        {
                            bool match = true;
                            for (int i = 0; i < 4; i++)
                            {
                                if ((gwBytes[i] & maskBytes[i]) != netBytes[i])
                                {
                                    match = false;
                                    break;
                                }
                            }
                            if (match)
                            {
                                inSubnet = true;
                                break;
                            }
                        }

                        if (inSubnet && !targets.Any(t => t.Address.Equals(gw.Address)))
                        {
                            targets.Add(new IPEndPoint(gw.Address, port));
                        }
                    }
                }
            }
        }
        catch
        {
            // Do not use global broadcast fallback
        }

        return targets;
    }

    internal bool CheckRateLimit(IPAddress remoteIp)
    {
        return _rateLimiter.CheckAllowed(remoteIp.ToString());
    }

    internal bool ValidateInboundProbe(byte[] buffer, IPEndPoint remoteEndPoint, out string? probeDeviceId)
    {
        probeDeviceId = null;
        if (buffer.Length < MinPayloadBytes || buffer.Length > MaxPayloadBytes)
        {
            return false;
        }

        var remoteIp = remoteEndPoint.Address;
        if (remoteIp.IsIPv4MappedToIPv6) remoteIp = remoteIp.MapToIPv4();
        if (!IsPrivateOrLinkLocalAddress(remoteIp))
        {
            return false;
        }

        if (!CheckRateLimit(remoteIp))
        {
            return false;
        }

        try
        {
            string jsonStr = Encoding.UTF8.GetString(buffer);
            using var doc = JsonDocument.Parse(jsonStr);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp))
            {
                return false;
            }

            string type = typeProp.GetString() ?? "";
            if (type != "TETHER_DISCOVERY_PROBE")
            {
                return false;
            }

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
                if (!portProp.TryGetInt32(out int port) || port != TcpPort)
                {
                    return false;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private void TrackSendTask(Task task)
    {
        lock (_sendTasksLock)
        {
            _sendTasks.RemoveAll(t => t.IsCompleted);
            _sendTasks.Add(task);
        }
    }

    private async Task RunDiscoveryLoopAsync(CancellationToken ct)
    {
        // A transient bind failure must not permanently disable discovery while the
        // Windows service remains healthy. This can happen during service restarts,
        // installer upgrades, or while another process is releasing the discovery port.
        // Retry without broadening the bind address or weakening packet validation.
        while (!ct.IsCancellationRequested)
        {
            UdpClient? client = null;
            try
            {
                try
                {
                    client = new UdpClient(AddressFamily.InterNetworkV6);
                    client.Client.DualMode = true;
                    client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    client.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, UdpPort));
                    client.EnableBroadcast = true;
                    _udpClient = client;
                    _logger.Info($"UDP discovery socket successfully bound to DualMode [::]:{UdpPort}.");
                }
                catch
                {
                    client?.Dispose();
                    client = new UdpClient(AddressFamily.InterNetwork);
                    client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    client.Client.Bind(new IPEndPoint(IPAddress.Any, UdpPort));
                    client.EnableBroadcast = true;
                    _udpClient = client;
                    _logger.Info($"UDP discovery socket successfully bound to 0.0.0.0:{UdpPort}.");
                }
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                _udpClient = null;
                _logger.Warning($"Could not bind UDP discovery socket on port {UdpPort}: {ex.Message}. Retrying in 5 seconds.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        if (ct.IsCancellationRequested || _udpClient == null)
        {
            _udpClient?.Dispose();
            _udpClient = null;
            return;
        }

        var responsePayload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "TETHER_DISCOVERY_RESPONSE",
            deviceId = _identity.DeviceId,
            deviceName = _identity.DeviceName,
            tcpPort = TcpPort,
            ft_port = NetworkConstants.FileTransferPort,
            pqc = true,
            os = "windows",
            capabilities = Worker.AdvertisedCaps,
            capabilityVersion = Tether.Shared.Security.TetherCapabilities.ModelVersion
        });

        bool loggedTargets = false;
        bool loggedNoTargets = false;
        async Task SendDiscoveryToTargetsAsync()
        {
            if (_udpClient == null) return;
            var targets = GetDiscoveryTargetEndPoints(UdpPort);
            if (targets.Count == 0)
            {
                if (!loggedNoTargets)
                {
                    loggedNoTargets = true;
                    _logger.Warning("UDP Discovery: No eligible private LAN targets found (check active network adapter).");
                }
                return;
            }
            if (!loggedTargets)
            {
                loggedTargets = true;
                _logger.Info($"UDP Discovery: Broadcasting to {targets.Count} target(s): {string.Join(", ", targets.Select(t => t.Address))}");
            }
            foreach (var target in targets)
            {
                try
                {
                    await _udpClient.SendAsync(responsePayload, responsePayload.Length, target);
                }
                catch (Exception ex)
                {
                    _logger.Debug($"UDP Discovery send to {target} failed: {ex.Message}");
                }
            }
        }

        _triggerBurst = () =>
        {
            TrackSendTask(Task.Run(async () =>
            {
                for (int i = 0; i < 3 && !ct.IsCancellationRequested; i++)
                {
                    await SendDiscoveryToTargetsAsync();
                    try { await Task.Delay(500, ct); } catch { break; }
                }
            }, ct));
        };

        // Start background periodic broadcast loop across subnet broadcasts and default gateways
        TrackSendTask(Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                await SendDiscoveryToTargetsAsync();
                try { await Task.Delay(2500, ct); } catch { break; }
            }
        }, ct));

        // Immediate burst on startup to announce to local network
        _triggerBurst();

        // Inbound UDP packet listener loop
        var loggedProbes = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await _udpClient.ReceiveAsync(ct);

                if (!ValidateInboundProbe(result.Buffer, result.RemoteEndPoint, out string? probeDeviceId))
                {
                    continue;
                }

                var senderIp = result.RemoteEndPoint.Address;
                if (senderIp.IsIPv4MappedToIPv6) senderIp = senderIp.MapToIPv4();
                LastDiscoveryIp = senderIp.ToString();
                if (loggedProbes.TryAdd(LastDiscoveryIp, 1))
                {
                    _logger.Info($"UDP Discovery: Received valid probe from {LastDiscoveryIp} (deviceId={probeDeviceId ?? "unknown"}). Responding...");
                }
                else
                {
                    _logger.Debug($"UDP Discovery: Received valid probe from {LastDiscoveryIp}. Responding...");
                }
                await _udpClient.SendAsync(responsePayload, responsePayload.Length, result.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch (JsonException)
            {
                // Discard malformed JSON probe frames safely
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) break;
                _logger.Debug($"UDP Discovery receive error: {ex.Message}");
                try { await Task.Delay(1000, ct); } catch { break; }
            }
        }
    }
}
