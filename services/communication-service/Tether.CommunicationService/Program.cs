using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using System;
using System.ServiceProcess;
using Tether.CommunicationService;
using Tether.CommunicationService.Capabilities;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.Discovery;
using Tether.CommunicationService.FileTransfer;
using Tether.CommunicationService.Ipc;
using Tether.CommunicationService.Pairing;
using Tether.CommunicationService.Protocol;
using Tether.CommunicationService.Power;
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Sessions;
using Tether.CommunicationService.Transport;
using Tether.CommunicationService.Trust;
using Tether.EventBus;
using Tether.Shared.Logging;
using Tether.TrustEngine;
using Tether.PanicEngine;

// Purge legacy pairing identities and saved credentials before any trust/identity
// singletons are constructed. A failed purge prevents the service from starting.
FreshPairingMigration.Apply();

var builder = Host.CreateDefaultBuilder(args);

bool runningAsService = WindowsServiceHelpers.IsWindowsService();

if (runningAsService)
{
    builder.UseContentRoot(AppContext.BaseDirectory);

    builder.ConfigureLogging(logging =>
    {
        logging.AddEventLog(settings =>
        {
            settings.SourceName = "TetherCommService";
            settings.LogName = "Application";
        });
        logging.AddFilter<EventLogLoggerProvider>("Tether.CommunicationService.Security.TetherSecurityAudit", LogLevel.Information);
    });
}

var host = builder
    .ConfigureServices((ctx, services) =>
    {
        services.AddSingleton<ITetherLogger, SerilogTetherLogger>();
        services.AddSingleton<TetherSecurityAudit>();
        services.AddSingleton<IEventBus>(sp =>
            new InMemoryEventBus(sp.GetRequiredService<ITetherLogger>()));

        services.AddSingleton<WindowsIdentity>();
        services.AddSingleton<TrustStore>();
        services.AddSingleton<DeviceManager>();
        services.AddSingleton<SessionManager>();
        services.AddSingleton<PairingManager>();
        services.AddSingleton<CapabilityManager>();
        services.AddSingleton<UnlockAuthorizationService>();
        services.AddSingleton<PacketRouter>();
        services.AddSingleton<MdnsAdvertiser>();
        services.AddSingleton<UdpDiscovery>();
        services.AddSingleton<TetherTcpServer>();
        services.AddSingleton<PowerEventWatcher>();
        services.AddSingleton<PowerEventNotifier>();
        services.AddSingleton<WindowsAdminManager>();
        services.AddSingleton<TokenStore>();
        services.AddHostedService<FileTransferServer>();

        services.AddSingleton<ITrustStoreProvider, TrustStoreProviderBridge>();

        services.AddSingleton<InputForwarder>();
        services.AddHostedService(sp => sp.GetRequiredService<InputForwarder>());

        services.AddHostedService<SessionHelperDaemon>();

        services.AddSingleton<TrustStateManager>();
        services.AddSingleton<SafeCredentialFilterManager>();
        services.AddSingleton<PanicManager>();

        services.AddSingleton<PipeServer>();
        services.AddSingleton<IpcEventRelay>();
        services.AddHostedService<Worker>();
    })
    .Build();

if (runningAsService)
{
    ServiceBase.Run(new TetherWindowsService(host));
}
else
{
    await host.RunAsync();
}
