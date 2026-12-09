using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Tether.EventBus;
using Tether.LinuxDaemon.Config;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--print-profile", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(BuildProfile.Name);
            return 0;
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        try
        {
            Log.Information("Starting Tether Linux Daemon ({Profile} v2.0)...", BuildProfile.DisplayLabel);
#if TETHER_DEV_BUILD
            Log.Warning("=== DEVELOPMENT BUILD (TETHER_DEV_BUILD) ACTIVE — DO NOT USE IN PRODUCTION ===");
#endif

            var builder = Host.CreateDefaultBuilder(args)
                .UseSerilog()
                .ConfigureServices((hostContext, services) =>
                {
                    services.AddSingleton<ITetherLogger, SerilogTetherLogger>();
                    services.AddSingleton<IEventBus, InMemoryEventBus>();
                    services.AddHostedService<DaemonWorker>();
                });

            var host = builder.Build();
            await host.RunAsync();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Tether Linux Daemon terminated unexpectedly.");
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }
}
