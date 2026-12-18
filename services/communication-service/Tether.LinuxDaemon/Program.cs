using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
    private const int O_RDWR = 0x2;
    private const int O_CREAT = 0x40;
    private const int O_CLOEXEC = 0x80000;
    private const int LOCK_EX = 2;
    private const int LOCK_NB = 4;

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string pathname, int flags, uint mode);

    [DllImport("libc", SetLastError = true)]
    private static extern int flock(int fd, int operation);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--print-profile", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(BuildProfile.Name);
            return 0;
        }

        string logLevel = Environment.GetEnvironmentVariable("TETHER_LOG_LEVEL") ?? "Information";
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(Enum.TryParse<Serilog.Events.LogEventLevel>(logLevel, true, out var parsedLevel)
                ? parsedLevel
                : Serilog.Events.LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        int lockFd = -1;
        try
        {
            Log.Information("Starting Tether Linux Daemon ({Profile} v2.0)...", BuildProfile.DisplayLabel);
#if TETHER_DEV_BUILD
            Log.Warning("=== DEVELOPMENT BUILD (TETHER_DEV_BUILD) ACTIVE — DO NOT USE IN PRODUCTION ===");
#endif

            var config = LinuxDaemonConfig.Load();
            if (OperatingSystem.IsLinux())
            {
                config.EnsureDirectories();
                string lockPath = Path.Combine(config.RunDir, "tether.lock");
                lockFd = open(lockPath, O_RDWR | O_CREAT | O_CLOEXEC, 0x180);
                if (lockFd < 0)
                {
                    Log.Fatal("Could not open daemon single-instance lock {LockPath} (errno={Errno}).", lockPath, Marshal.GetLastWin32Error());
                    return 1;
                }
                if (flock(lockFd, LOCK_EX | LOCK_NB) != 0)
                {
                    Log.Fatal("Another Tether Linux Daemon instance already holds {LockPath}.", lockPath);
                    return 1;
                }
            }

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
            if (lockFd >= 0)
            {
                try { close(lockFd); } catch { }
            }
            await Log.CloseAndFlushAsync();
        }
    }
}
