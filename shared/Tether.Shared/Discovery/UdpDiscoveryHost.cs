using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.Shared.Logging;
using Tether.Shared.Network;
using Tether.Shared.Security;

namespace Tether.Shared.Discovery;

public sealed record DiscoveryHostConfig(
    string DeviceId,
    string DeviceName,
    string OsName,
    string Capabilities,
    bool PqcSupported = true,
    int UdpPort = NetworkConstants.DiscoveryPort,
    int TcpPort = NetworkConstants.ControlPort,
    int FileTransferPort = NetworkConstants.FileTransferPort,
    bool IncludeSubnetGateways = false);

public sealed class UdpDiscoveryHost : IDisposable
{
    private readonly ITetherLogger _logger;
    private readonly INetworkInterfaceProvider _interfaceProvider;
    private readonly Func<DiscoveryHostConfig> _configFactory;
    private readonly DiscoveryRateLimiter _rateLimiter = new();
    private readonly List<Task> _sendTasks = new();
    private readonly object _sendTasksLock = new();
    private readonly NetworkAddressChangedEventHandler _addressChangedHandler;
    private readonly NetworkAvailabilityChangedEventHandler _availabilityChangedHandler;
    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private Action? _triggerBurst;

    public string? LastDiscoveryIp { get; private set; }
    public DiscoveryRateLimiter RateLimiter => _rateLimiter;

    public UdpDiscoveryHost(
        ITetherLogger logger,
        INetworkInterfaceProvider interfaceProvider,
        Func<DiscoveryHostConfig> configFactory)
    {
        _logger = logger;
        _interfaceProvider = interfaceProvider;
        _configFactory = configFactory;
        _addressChangedHandler = (_, _) => _triggerBurst?.Invoke();
        _availabilityChangedHandler = (_, _) => _triggerBurst?.Invoke();
    }

    public bool CheckRateLimit(IPAddress remoteIp) =>
        _rateLimiter.CheckAllowed(remoteIp.ToString());

    public bool ValidateInboundProbe(byte[] buffer, IPEndPoint remoteEndPoint, out string? probeDeviceId) =>
        DiscoveryPolicy.ValidateProbe(buffer, remoteEndPoint, _rateLimiter, out probeDeviceId);

    public static List<IPEndPoint> GetDiscoveryTargetEndPoints(
        int port,
        INetworkInterfaceProvider interfaceProvider,
        bool includeSubnetGateways = false)
    {
        var targets = new List<IPEndPoint>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!interfaceProvider.IsAllowedInterface(ni)) continue;
                var ipProps = ni.GetIPProperties();
                var subnets = new List<(byte[] netBytes, byte[] maskBytes)>();
                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (!DiscoveryPolicy.IsPrivateIpv4(unicast.Address)) continue;
                    if (unicast.IPv4Mask == null) continue;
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
                if (!includeSubnetGateways) continue;
                foreach (var gw in ipProps.GatewayAddresses)
                {
                    if (!DiscoveryPolicy.IsPrivateIpv4(gw.Address)) continue;
                    var gwBytes = gw.Address.GetAddressBytes();
                    bool inSubnet = subnets.Any(s =>
                    {
                        for (int i = 0; i < 4; i++)
                        {
                            if ((gwBytes[i] & s.maskBytes[i]) != s.netBytes[i]) return false;
                        }
                        return true;
                    });
                    if (inSubnet && !targets.Any(t => t.Address.Equals(gw.Address)))
                    {
                        targets.Add(new IPEndPoint(gw.Address, port));
                    }
                }
            }
        }
        catch { }
        return targets;
    }

    public void Start()
    {
        Stop();
        var config = _configFactory();
        _cts = new CancellationTokenSource();
        try
        {
            NetworkChange.NetworkAddressChanged += _addressChangedHandler;
            NetworkChange.NetworkAvailabilityChanged += _availabilityChangedHandler;
        }
        catch { }
        _workerTask = Task.Run(() => RunLoopAsync(config, _cts.Token));
        _logger.Info($"UDP Discovery active on port {config.UdpPort} (os={config.OsName}).");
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

    private void TrackSendTask(Task task)
    {
        lock (_sendTasksLock)
        {
            _sendTasks.RemoveAll(t => t.IsCompleted);
            _sendTasks.Add(task);
        }
    }

    private async Task<UdpClient?> BindSocketAsync(int udpPort, CancellationToken ct)
    {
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
                    client.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, udpPort));
                    client.EnableBroadcast = true;
                    _logger.Info($"UDP discovery socket bound to DualMode [::]:{udpPort}.");
                    return client;
                }
                catch
                {
                    client?.Dispose();
                    client = new UdpClient(AddressFamily.InterNetwork);
                    client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    client.Client.Bind(new IPEndPoint(IPAddress.Any, udpPort));
                    client.EnableBroadcast = true;
                    _logger.Info($"UDP discovery socket bound to 0.0.0.0:{udpPort}.");
                    return client;
                }
            }
            catch (Exception ex)
            {
                client?.Dispose();
                _logger.Warning($"Could not bind UDP discovery socket on port {udpPort}: {ex.Message}. Retrying in 5 seconds.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
        }
        return null;
    }

    private async Task RunLoopAsync(DiscoveryHostConfig config, CancellationToken ct)
    {
        _udpClient = await BindSocketAsync(config.UdpPort, ct);
        if (ct.IsCancellationRequested || _udpClient == null)
        {
            _udpClient?.Dispose();
            _udpClient = null;
            return;
        }

        byte[] responsePayload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "TETHER_DISCOVERY_RESPONSE",
            deviceId = config.DeviceId,
            deviceName = config.DeviceName,
            tcpPort = config.TcpPort,
            ft_port = config.FileTransferPort,
            pqc = config.PqcSupported,
            os = config.OsName,
            capabilities = config.Capabilities,
            capabilityVersion = TetherCapabilities.ModelVersion
        });

        bool loggedTargets = false;
        bool loggedNoTargets = false;

        async Task SendToTargetsAsync()
        {
            if (_udpClient == null) return;
            var targets = GetDiscoveryTargetEndPoints(config.UdpPort, _interfaceProvider, config.IncludeSubnetGateways);
            if (targets.Count == 0)
            {
                if (!loggedNoTargets)
                {
                    loggedNoTargets = true;
                    _logger.Warning("UDP Discovery: No eligible private LAN targets found.");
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
                    await SendToTargetsAsync();
                    try { await Task.Delay(500, ct); } catch { break; }
                }
            }, ct));
        };

        TrackSendTask(Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                await SendToTargetsAsync();
                try { await Task.Delay(2500, ct); } catch { break; }
            }
        }, ct));

        _triggerBurst();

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
            catch (JsonException) { }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) break;
                _logger.Debug($"UDP Discovery receive error: {ex.Message}");
                try { await Task.Delay(1000, ct); } catch { break; }
            }
        }
    }
}
