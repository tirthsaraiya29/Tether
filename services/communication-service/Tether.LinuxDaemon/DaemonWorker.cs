using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Tether.EventBus;
using Tether.LinuxDaemon.Capabilities;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Desktop;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Discovery;
using Tether.LinuxDaemon.FileTransfer;
using Tether.LinuxDaemon.Input;
using Tether.LinuxDaemon.Pairing;
using Tether.LinuxDaemon.Protocol;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Sessions;
using Tether.LinuxDaemon.Terminal;
using Tether.LinuxDaemon.Transport;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Network;
using Tether.Shared.Protocol;
using Tether.Shared.Security;
namespace Tether.LinuxDaemon;
public sealed class DaemonWorker : BackgroundService
{
    private static string ServerCapabilities => TetherCapabilities.FormatLinuxSupported();
    private readonly ITetherLogger _logger;
    private readonly IEventBus _eventBus;
    public DaemonWorker(ITetherLogger logger, IEventBus eventBus)
    {
        _logger = logger;
        _eventBus = eventBus;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.Info($"DaemonWorker: Initializing Tether Linux Daemon ({BuildProfile.DisplayLabel})...");
        var config = LinuxDaemonConfig.Load();
#if TETHER_DEV_BUILD
        _logger.Warning($"DaemonWorker: [DEV BUILD] Running development profile. DataDir={config.DataDir}, AllowDevelopmentPairing={config.AllowDevelopmentPairing}.");
#endif
        FreshPairingMigration.Apply(config, _logger);
        var sessionInfo = PlatformDetection.GetActiveSessionInfo();
        _logger.Info($"DaemonWorker: Running on {PlatformDetection.GetDistributionName()} ({sessionInfo.DisplayServer}).");
        using var identity = new LinuxIdentity(_logger, config);
        var trustStore = new LinuxTrustStore(_logger, config);
        identity.RetireLegacySealingKeyIfMigrated();
        var deviceManager = new LinuxDeviceManager(_logger, trustStore);
        var pairingManager = new LinuxPairingManager(_eventBus, _logger, identity, deviceManager, trustStore);
        var sessionManager = new LinuxSessionManager(_logger);
        var tokenStore = new LinuxTokenStore();
        using var inputInjector = new LinuxUinputInjector(_logger);
        using var terminalManager = new LinuxTerminalManager(_logger);
        var adminManager = new LinuxAdminManager(_logger);
        LinuxPamAuthServer? pamServerRef = null;
        using var pamServer = new LinuxPamAuthServer(_logger, config)
        {
            PhoneConnectedProvider = () => sessionManager.GetAllSessions().Count > 0,
            ConnectedDeviceNameProvider = () => sessionManager.GetAllSessions()
                .Where(s => !s.HasPendingPairingCommit && s.Device != null)
                .OrderByDescending(s => s.Device!.DisplayName)
                .FirstOrDefault()?.Device?.DisplayName ?? "",
            ConnectedDeviceFingerprintProvider = () => sessionManager.GetAllSessions()
                .Where(s => !s.HasPendingPairingCommit && s.Device != null)
                .OrderByDescending(s => s.Device!.Fingerprint)
                .FirstOrDefault()?.Device?.Fingerprint ?? "",
            RequestPhoneAuthHandler = (user) =>
            {
                var unlockChallenge = new
                {
                    type = "UNLOCK_CHALLENGE",
                    targetUser = user,
                    hostname = Environment.MachineName,
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                _ = sessionManager.BroadcastToAuthorizedAsync(
                    s => s.Device != null &&
                         !s.HasPendingPairingCommit &&
                         TetherCapabilities.HasExactCapability(s.Device.Capabilities, TetherCapabilities.Lock),
                    unlockChallenge,
                    CancellationToken.None);
            },
            ListDevicesProvider = () => trustStore.All()
                .Select(d => new AdminDeviceInfo(d.DeviceId, d.DisplayName, d.Fingerprint, d.PairedAtUtc))
                .ToList(),
            UnpairDeviceHandler = target =>
            {
                var record = trustStore.All().FirstOrDefault(d =>
                    string.Equals(d.DeviceId, target, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.Fingerprint, target, StringComparison.OrdinalIgnoreCase));
                if (record == null) return null;
                if (!trustStore.Remove(record.Fingerprint)) return null;
                var removed = new AdminDeviceInfo(record.DeviceId, record.DisplayName, record.Fingerprint, record.PairedAtUtc);
                sessionManager.RemoveSessionsForDevice(record.Fingerprint, "Device unpaired via tetherctl");
                pamServerRef?.InvalidateDeviceGrants(record.Fingerprint);
                deviceManager.ReloadFromTrustStore();
                return removed;
            }
        };
        pamServerRef = pamServer;
        var router = new LinuxPacketRouter(
            sessionManager,
            tokenStore,
            inputInjector,
            terminalManager,
            adminManager,
            pamServer,
            _logger,
            trustStore,
            config);
        sessionManager.OnSessionRemoved = sess =>
        {
            string? fp = sess.Device?.Fingerprint;
            if (!string.IsNullOrWhiteSpace(fp))
            {
                pamServer.InvalidateDeviceGrants(fp);
            }
        };
        using var tcpServer = new LinuxTcpServer(
            _eventBus,
            _logger,
            identity,
            config,
            deviceManager,
            sessionManager,
            pairingManager,
            trustStore,
            (rawFrame, sess, ct) => router.RouteFrameAsync(rawFrame, sess, ct));
        using var udpDiscovery = new LinuxUdpDiscovery(
            _logger,
            identity);
        using var mdns = new LinuxMdnsAdvertiser(_logger);
        var desktopManager = new LinuxDesktopManager(_logger, config.DataDir);
        var fileTransferServer = new LinuxFileTransferServer(
            _logger,
            identity,
            config,
            tokenStore,
            trustStore,
            desktopManager,
            sessionManager);
        try
        {
            pamServer.Start();
            await fileTransferServer.StartAsync(stoppingToken);
            tcpServer.Start();
            udpDiscovery.Start();
            mdns.Start(config.ControlPort, identity.DeviceId, identity.DeviceName, ServerCapabilities, pqc: true, ftPort: config.FileTransferPort);
            _logger.Info("DaemonWorker: All network and IPC services started successfully.");
            using var notificationListenerCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _ = Task.Run(() => LinuxNotificationController.ListenForDesktopNotificationsAsync(
                _logger,
                (app, title, body, timestamp) => sessionManager.BroadcastToAuthorizedAsync(
                    s => s.Device != null &&
                         !s.HasPendingPairingCommit &&
                         TetherCapabilities.HasExactCapability(s.Device.Capabilities, TetherCapabilities.Notifications),
                    new
                    {
                        type = "NOTIFICATION_EVENT",
                        requestId = $"pc-{timestamp}-{Guid.NewGuid():N}"[..24],
                        action = "POSTED",
                        id = timestamp,
                        app,
                        title,
                        body,
                        timestamp
                    },
                    notificationListenerCts.Token),
                notificationListenerCts.Token));
            int loopCount = 0;
            LaptopStateFrame? lastState = null;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(3000, stoppingToken);
                    loopCount++;
                    bool hasTelemetrySubscribers = sessionManager.GetAllSessions().Any(s =>
                        s.Device != null &&
                        !s.HasPendingPairingCommit &&
                        TetherCapabilities.HasExactCapability(s.Device.Capabilities, TetherCapabilities.Media));
                    if (hasTelemetrySubscribers)
                    {
                        var currentState = await Task.Run(
                                () => LinuxLaptopStateCollector.GetLaptopState(_logger),
                                CancellationToken.None)
                            .WaitAsync(TimeSpan.FromSeconds(10), stoppingToken);
                        bool shouldBroadcast = lastState == null ||
                                               loopCount % 5 == 0 ||
                                               lastState.BatteryPercent != currentState.BatteryPercent ||
                                               lastState.IsCharging != currentState.IsCharging ||
                                               lastState.LockState != currentState.LockState ||
                                               lastState.VolumeLevel != currentState.VolumeLevel ||
                                               lastState.IsMuted != currentState.IsMuted ||
                                               lastState.BrightnessLevel != currentState.BrightnessLevel;
                        if (shouldBroadcast)
                        {
                            lastState = currentState;
                            await sessionManager.BroadcastToAuthorizedAsync(
                                s => s.Device != null &&
                                     !s.HasPendingPairingCommit &&
                                     TetherCapabilities.HasExactCapability(s.Device.Capabilities, TetherCapabilities.Media),
                                currentState,
                                stoppingToken);
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Warning($"DaemonWorker telemetry broadcast error: {ex.Message}");
                }
            }
        }
        finally
        {
            _logger.Info("DaemonWorker: Stopping all network services...");
            try { mdns.Stop(); } catch { }
            try { udpDiscovery.Stop(); } catch { }
            try { tcpServer.Stop(); } catch { }
            try { await fileTransferServer.StopAsync(CancellationToken.None); } catch { }
            try { fileTransferServer.Dispose(); } catch { }
            try { pamServer.Stop(); } catch { }
            _logger.Info("DaemonWorker: Graceful shutdown complete.");
        }
    }
}
