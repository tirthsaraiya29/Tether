using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Tether.Cli;

public static class Program
{
    private sealed class CliConfig
    {
        public int ControlPort { get; set; } = 37123;
        public int DiscoveryPort { get; set; } = 37124;
        public int FileTransferPort { get; set; } = 37124;
        public string DataDir { get; set; } = "";
        public string RunDir { get; set; } = "";
        public string LogDir { get; set; } = "";
        public string PamSocketPath { get; set; } = "";

        public static CliConfig Load()
        {
            string systemConfigPath = CliBuildProfile.DefaultSystemConfigPath;
            string userConfigName = CliBuildProfile.IsDevelopmentBuild ? "tether.dev.conf" : "tether.conf";
            string path = File.Exists(systemConfigPath)
                ? systemConfigPath
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "tether", userConfigName);

            CliConfig? cfg = null;
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    cfg = JsonSerializer.Deserialize<CliConfig>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    }) ?? throw new InvalidDataException("Configuration file deserialized to null.");
                }
                catch (UnauthorizedAccessException) when (!CliPlatform.IsRoot && string.Equals(path, systemConfigPath, StringComparison.Ordinal))
                {
                    // System config may be 0640 root:root; fall back to system defaults so non-root status/CLI commands still work.
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException($"Invalid Tether configuration file '{path}': {ex.Message}", ex);
                }
            }
            cfg ??= new CliConfig
            {
                DataDir = CliBuildProfile.DefaultSystemDataDir,
                RunDir = CliBuildProfile.DefaultSystemRunDir,
                LogDir = CliBuildProfile.DefaultSystemLogDir,
                PamSocketPath = Path.Combine(CliBuildProfile.DefaultSystemRunDir, "auth.sock")
            };

            if (string.IsNullOrWhiteSpace(cfg.RunDir)) cfg.RunDir = CliBuildProfile.DefaultSystemRunDir;
            if (string.IsNullOrWhiteSpace(cfg.PamSocketPath))
                cfg.PamSocketPath = Path.Combine(cfg.RunDir, "auth.sock");

            if (!CliPlatform.IsRoot && !File.Exists(systemConfigPath))
            {
                string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string profileSuffix = CliBuildProfile.IsDevelopmentBuild ? "tether-dev" : "tether";
                cfg.DataDir = Path.Combine(userHome, ".local", "share", profileSuffix);
                cfg.RunDir = Path.Combine(userHome, ".local", "run", profileSuffix);
                cfg.LogDir = Path.Combine(userHome, ".local", "state", profileSuffix);
                cfg.PamSocketPath = File.Exists("/run/tether/auth.sock")
                    ? "/run/tether/auth.sock"
                    : Path.Combine(cfg.RunDir, "auth.sock");
            }

            return cfg;
        }
    }

    private static class CliBuildProfile
    {
#if TETHER_DEV_BUILD
        public const bool IsDevelopmentBuild = true;
        public const string Name = "development";
        public const string DefaultSystemConfigPath = "/etc/tether/tether.dev.conf";
        public const string DefaultSystemDataDir = "/var/lib/tether-dev";
        public const string DefaultSystemLogDir = "/var/log/tether-dev";
        public const string DefaultSystemRunDir = "/run/tether-dev";
#else
        public const bool IsDevelopmentBuild = false;
        public const string Name = "production";
        public const string DefaultSystemConfigPath = "/etc/tether/tether.conf";
        public const string DefaultSystemDataDir = "/var/lib/tether";
        public const string DefaultSystemLogDir = "/var/log/tether";
        public const string DefaultSystemRunDir = "/run/tether";
#endif
    }

    private sealed class CliSessionInfo
    {
        public string SessionId { get; init; } = "";
        public uint Uid { get; init; }
        public string UserName { get; init; } = "";
        public string DisplayServer { get; init; } = "Headless";
        public string DesktopEnvironment { get; init; } = "Unknown";
    }

    private static class CliPlatform
    {
        [DllImport("libc", SetLastError = true)]
        private static extern uint geteuid();

        [DllImport("libc", EntryPoint = "getpwuid")]
        private static extern IntPtr getpwuid(uint uid);

        public static bool IsLinux => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
        public static bool IsRoot => IsLinux && geteuid() == 0;

        public static string GetDistributionName()
        {
            if (!IsLinux) return "Non-Linux";
            try
            {
                if (File.Exists("/etc/os-release"))
                {
                    foreach (string line in File.ReadAllLines("/etc/os-release"))
                    {
                        if (line.StartsWith("PRETTY_NAME=", StringComparison.OrdinalIgnoreCase))
                            return line.Substring("PRETTY_NAME=".Length).Trim('"', '\'');
                    }
                }
            }
            catch { }
            return "Linux (Generic)";
        }

        private static string? GetUserNameForUid(uint uid)
        {
            if (!IsLinux) return null;
            try
            {
                IntPtr ptr = getpwuid(uid);
                if (ptr != IntPtr.Zero)
                {
                    IntPtr namePtr = Marshal.ReadIntPtr(ptr, 0);
                    if (namePtr != IntPtr.Zero)
                    {
                        string? name = Marshal.PtrToStringUTF8(namePtr);
                        if (!string.IsNullOrWhiteSpace(name)) return name;
                    }
                }
            }
            catch { }
            return null;
        }

        public static CliSessionInfo GetActiveSessionInfo()
        {
            try
            {
                string sessions = RunCommand("loginctl", "list-sessions", "--no-legend", "--no-pager");
                foreach (string line in sessions.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] fields = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length == 0) continue;
                    string id = fields[0];
                    if (string.IsNullOrWhiteSpace(id) || id.Length > 64 ||
                        !id.All(c => char.IsAsciiLetterOrDigit(c))) continue;

                    string output = RunCommand("loginctl", "show-session", id, "--no-pager");
                    if (string.IsNullOrWhiteSpace(output)) continue;
                    var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string raw in output.Split('\n'))
                    {
                        int equals = raw.IndexOf('=');
                        if (equals > 0) values[raw[..equals].Trim()] = raw[(equals + 1)..].Trim();
                    }

                    if (!Value(values, "Active").Equals("yes", StringComparison.OrdinalIgnoreCase) &&
                        !Value(values, "State").Equals("active", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (Value(values, "Remote").Equals("yes", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string sessionClass = Value(values, "Class");
                    if (!string.IsNullOrWhiteSpace(sessionClass) &&
                        !sessionClass.Equals("user", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string type = Value(values, "Type");
                    string server = type.ToLowerInvariant() switch
                    {
                        "wayland" => "Wayland",
                        "x11" => "X11",
                        "tty" => "Headless",
                        _ => "Unknown"
                    };
                    if (server != "Wayland" && server != "X11") continue;

                    uint.TryParse(Value(values, "User"), out uint uid);
                    string user = Value(values, "Name");
                    if (string.IsNullOrWhiteSpace(user)) user = GetUserNameForUid(uid) ?? "";
                    string desktop = Value(values, "Desktop");
                    if (string.IsNullOrWhiteSpace(desktop))
                        desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";

                    return new CliSessionInfo
                    {
                        SessionId = id,
                        Uid = uid,
                        UserName = user,
                        DisplayServer = server,
                        DesktopEnvironment = desktop
                    };
                }
            }
            catch { }

            uint currentUid = IsLinux ? geteuid() : 0;
            string? display = Environment.GetEnvironmentVariable("DISPLAY");
            string? wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            string desktopEnv = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
            string fallbackServer = !string.IsNullOrWhiteSpace(wayland) ? "Wayland"
                : !string.IsNullOrWhiteSpace(display) ? "X11"
                : "Headless";
            return new CliSessionInfo
            {
                SessionId = "",
                Uid = currentUid,
                UserName = GetUserNameForUid(currentUid) ?? Environment.UserName,
                DisplayServer = fallbackServer,
                DesktopEnvironment = string.IsNullOrWhiteSpace(desktopEnv) ? "Unknown" : desktopEnv
            };
        }

        private static string Value(Dictionary<string, string> values, string key) =>
            values.TryGetValue(key, out string? value) ? value : "";

        private static string RunCommand(string fileName, params string[] args) => RunCommand(fileName, TimeSpan.FromMilliseconds(1500), args);

        private static string RunCommand(string fileName, TimeSpan timeout, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                foreach (string arg in args) psi.ArgumentList.Add(arg);
                psi.Environment["LC_ALL"] = "C";
                using var process = Process.Start(psi);
                if (process == null) return "";
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(timeout);
                try
                {
                    process.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
                }
                catch
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    try { process.WaitForExit(500); } catch { }
                    return "";
                }
                return stdoutTask.GetAwaiter().GetResult();
            }
            catch
            {
                return "";
            }
        }
    }

    private static class CliDiscovery
    {
        public static List<IPEndPoint> GetDiscoveryTargetEndPoints(int port)
        {
            var targets = new List<IPEndPoint>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        !IsAllowedInterface(ni))
                        continue;

                    var ipProps = ni.GetIPProperties();
                    var subnets = new List<(byte[] netBytes, byte[] maskBytes)>();
                    foreach (var unicast in ipProps.UnicastAddresses)
                    {
                        if (!IsPrivateIpv4(unicast.Address)) continue;
                        if (unicast.IPv4Mask != null)
                        {
                            byte[] ipBytes = unicast.Address.GetAddressBytes();
                            byte[] maskBytes = unicast.IPv4Mask.GetAddressBytes();
                            byte[] bcastBytes = new byte[4];
                            byte[] netBytes = new byte[4];
                            for (int i = 0; i < 4; i++)
                            {
                                netBytes[i] = (byte)(ipBytes[i] & maskBytes[i]);
                                bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                            }
                            subnets.Add((netBytes, maskBytes));
                            var subnetBcast = new IPAddress(bcastBytes);
                            if (!targets.Any(t => t.Address.Equals(subnetBcast)))
                                targets.Add(new IPEndPoint(subnetBcast, port));
                        }
                    }

                    foreach (var gw in ipProps.GatewayAddresses)
                    {
                        if (!IsPrivateIpv4(gw.Address)) continue;
                        byte[] gwBytes = gw.Address.GetAddressBytes();
                        bool inSubnet = subnets.Any(s =>
                        {
                            for (int i = 0; i < 4; i++)
                                if ((gwBytes[i] & s.maskBytes[i]) != s.netBytes[i]) return false;
                            return true;
                        });
                        if (inSubnet && !targets.Any(t => t.Address.Equals(gw.Address)))
                            targets.Add(new IPEndPoint(gw.Address, port));
                    }
                }
            }
            catch { }
            return targets;
        }

        private static bool IsAllowedInterface(NetworkInterface ni)
        {
            string name = ni.Name ?? "";
            string desc = ni.Description ?? "";
            if (name.Equals("lo", StringComparison.OrdinalIgnoreCase)) return false;
            if (desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase)) return false;
            string[] excludedPrefixes = { "docker", "veth", "br-", "virbr", "vmnet", "tun", "tap", "wg", "tailscale", "zt" };
            if (excludedPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return false;
            if (desc.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Tailscale", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private static bool IsPrivateIpv4(IPAddress addr)
        {
            if (addr.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = addr.GetAddressBytes();
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            return false;
        }
    }

    private sealed class ConsoleLogger
    {
        public void Info(string message) => Console.WriteLine(message);
        public void Warning(string message) => Console.Error.WriteLine($"[WARN] {message}");
        public void Error(string message) => Console.Error.WriteLine($"[ERROR] {message}");
    }

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            PrintUsage();
            return 0;
        }

        string cmd = args[0].ToLowerInvariant();
        var logger = new ConsoleLogger();
        CliConfig config;
        try
        {
            config = CliConfig.Load();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error loading configuration: {ex.Message}");
            return 1;
        }

        try
        {
            switch (cmd)
            {
                case "status":
                    return await HandleStatusAsync(config, logger);

                case "devices":
                    return HandleDevices(config, logger);

                case "pairing" or "pair":
                    return HandlePairing(config);

                case "unpair":
                    if (args.Length < 2)
                    {
                        Console.Error.WriteLine("Error: Device ID or fingerprint is required. Example: tetherctl unpair <deviceId>");
                        return 1;
                    }
                    return HandleUnpair(args[1], config, logger);

                case "lock":
                    return HandleLock(logger);

                case "unlock":
                    return HandleUnlock(config, logger);

                case "restart":
                    return HandleRestart(config);

                case "greeter" or "tile":
                    return HandleGreeter(args.Skip(1).ToArray());

                case "recover" or "recovery":
                    return HandleRecovery(args.Skip(1).ToArray(), logger);

                case "pam-status":
                    return HandlePamStatus(config);

                case "pam-restore":
                    return HandlePamRestore();

                case "logs":
                    return HandleLogs(args.Skip(1).ToArray());

                case "version" or "--version" or "-v":
                    Console.WriteLine($"Tether Linux CLI (tetherctl) v2.0-{CliBuildProfile.Name}");
                    return 0;

                case "--print-profile":
                    Console.WriteLine(CliBuildProfile.Name);
                    return 0;

                default:
                    Console.Error.WriteLine($"Unknown command '{cmd}'. Run 'tetherctl help' for available commands.");
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error executing command: {ex.Message}");
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine(@"Tether Linux Command-Line Utility (tetherctl)
Usage: tetherctl <command> [arguments]

Commands:
  status        Display daemon status, session info, and hardware metrics
  devices       List all paired Android companion devices (requires root)
  unpair <id>   Unpair and revoke a trusted device by Device ID or Fingerprint (requires root)
  pairing       Show pairing instructions and local discovery network endpoints
  lock          Immediately lock the current graphical desktop session
  unlock        Arm a one-time workstation unlock grant for PAM
  greeter       Launch the graphical or CLI Tether Login & Greeter tile
  restart       Restart the background Tether systemd daemon
  recover       Check PAM configuration health or restore pristine PAM files
  pam-status    Show PAM module/config/socket diagnostics
  pam-restore   Restore pristine PAM configuration files
  logs [-f]     Show recent daemon logs from systemd journal
  version       Show version information");
    }

    private static async Task<int> HandleStatusAsync(CliConfig config, ConsoleLogger logger)
    {
        var session = CliPlatform.GetActiveSessionInfo();
        Console.WriteLine("=== Tether Linux Host Status ===");
        Console.WriteLine($"Distribution:      {CliPlatform.GetDistributionName()}");
        Console.WriteLine($"Display Server:    {session.DisplayServer}");
        Console.WriteLine($"Desktop Env:       {session.DesktopEnvironment}");
        Console.WriteLine($"Active Session:    User={session.UserName} (Id={session.SessionId}, Uid={session.Uid})");

        bool isServiceRunning = false;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "systemctl",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("is-active");
            psi.ArgumentList.Add("tether");
            using var p = Process.Start(psi);
            if (p != null)
            {
                string outStr = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(1000);
                isServiceRunning = outStr == "active";
            }
        }
        catch { }

        Console.WriteLine($"Daemon Service:    {(isServiceRunning ? "ACTIVE (Running)" : "INACTIVE (Stopped)")}");
        Console.WriteLine($"PAM Auth Socket:   {(File.Exists(config.PamSocketPath) ? "ONLINE" : "OFFLINE")}");

        if (File.Exists(config.PamSocketPath))
        {
            try
            {
                byte[]? body = SendUnixRequest(config.PamSocketPath, new { action = "STATUS_REQUEST" });
                if (body != null)
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        ReadString(doc.RootElement, "status").Equals("ONLINE", StringComparison.OrdinalIgnoreCase))
                    {
                        bool phoneConnected = ReadBool(doc.RootElement, "phoneConnected");
                        string devName = ReadString(doc.RootElement, "connectedDeviceName");
                        bool grantActive = ReadBool(doc.RootElement, "grantActive");
                        Console.WriteLine($"Phone Connection:  {(phoneConnected ? $"CONNECTED ({devName})" : "DISCONNECTED")}");
                        Console.WriteLine($"Mobile Unlock:     {(grantActive ? "ARMED (Grant Active)" : (phoneConnected ? "READY" : "STANDBY"))}");
                        if (TryReadInt64(doc.RootElement, "pairedDeviceCount", out long pairedCount))
                            Console.WriteLine($"Paired Devices:    {pairedCount}");
                    }
                }
            }
            catch { }
        }

        PrintLocalTelemetry();
        await Task.CompletedTask;
        return 0;
    }

    private static void PrintLocalTelemetry()
    {
        try
        {
            long totalKb = 0, availKb = 0;
            if (File.Exists("/proc/meminfo"))
            {
                foreach (string line in File.ReadAllLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                        long.TryParse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1), out totalKb);
                    else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                        long.TryParse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1), out availKb);
                }
            }
            if (totalKb > 0)
            {
                long usedMb = (totalKb - availKb) / 1024;
                long totalMb = totalKb / 1024;
                int pct = totalKb > 0 ? (int)Math.Round((double)(totalKb - availKb) * 100.0 / totalKb) : 0;
                Console.WriteLine($"Memory Usage:      {usedMb} MB / {totalMb} MB ({pct}%)");
            }

            if (double.TryParse(File.ReadAllText("/proc/uptime").Split(' ')[0],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double uptimeSeconds))
            {
                Console.WriteLine($"System Uptime:     {TimeSpan.FromSeconds(uptimeSeconds):d\\d\\ hh\\:mm\\:ss}");
            }

            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady &&
                         (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable)))
            {
                double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                double totalGb = drive.TotalSize / (1024.0 * 1024 * 1024);
                Console.WriteLine($"Disk {drive.Name,-12} {freeGb:F1} GB free / {totalGb:F1} GB");
            }
        }
        catch { }
    }

    private static int HandleDevices(CliConfig config, ConsoleLogger logger)
    {
        byte[]? body = SendUnixRequest(config.PamSocketPath, new { action = "LIST_DEVICES" });
        if (body == null)
        {
            Console.Error.WriteLine("Error: Unable to query paired devices. Is the Tether daemon running and are you running as root?");
            return 1;
        }

        using var doc = JsonDocument.Parse(body);
        string status = ReadString(doc.RootElement, "status");
        if (!status.Equals("ONLINE", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Error: {ReadString(doc.RootElement, "reason")}");
            return 1;
        }

        var devices = new List<(string DeviceId, string DisplayName, string Fingerprint, string PairedAt)>();
        if (doc.RootElement.TryGetProperty("devices", out var devicesProp) && devicesProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var dev in devicesProp.EnumerateArray())
            {
                devices.Add((
                    ReadString(dev, "DeviceId"),
                    ReadString(dev, "DisplayName"),
                    ReadString(dev, "Fingerprint"),
                    ReadString(dev, "PairedAtUtc")));
            }
        }

        Console.WriteLine($"=== Paired Android Devices ({devices.Count}) ===");
        if (devices.Count == 0)
        {
            Console.WriteLine("No Android devices are currently paired.");
            return 0;
        }

        foreach (var dev in devices)
        {
            Console.WriteLine($"- Name:        {dev.DisplayName}");
            Console.WriteLine($"  Device ID:   {dev.DeviceId}");
            Console.WriteLine($"  Fingerprint: {dev.Fingerprint}");
            Console.WriteLine($"  Paired At:   {FormatUtc(dev.PairedAt)} UTC");
            Console.WriteLine();
        }

        return 0;
    }

    private static string FormatUtc(string raw) =>
        DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
            out DateTime parsed)
            ? parsed.ToString("yyyy-MM-dd HH:mm:ss")
            : raw;

    private static int HandlePairing(CliConfig config)
    {
        Console.WriteLine("=== Tether Linux Pairing Guide ===");
        Console.WriteLine("1. Ensure your Android phone and Linux machine are on the same local network or hotspot.");
        Console.WriteLine("2. Open the Tether Android app and tap 'INITIATE PAIRING' or enter the host IP.");
        Console.WriteLine("3. When prompted on your phone, enter the 6-digit PIN displayed on the daemon console screen or in desktop notification.");
        Console.WriteLine();
        Console.WriteLine("=== Active Discovery Network Endpoints ===");
        var targets = CliDiscovery.GetDiscoveryTargetEndPoints(config.DiscoveryPort);
        foreach (var t in targets)
        {
            Console.WriteLine($"  - Directed Broadcast: {t.Address}:{t.Port}");
        }
        Console.WriteLine($"  Control Port: {config.ControlPort} (TLS 1.3)");
        Console.WriteLine();
        return 0;
    }

    private static int HandleUnpair(string target, CliConfig config, ConsoleLogger logger)
    {
        byte[]? body = SendUnixRequest(config.PamSocketPath, new { action = "UNPAIR_DEVICE", target });
        if (body == null)
        {
            Console.Error.WriteLine("Error: Unable to contact the Tether daemon. Ensure the service is running and run as root.");
            return 1;
        }

        using var doc = JsonDocument.Parse(body);
        string status = ReadString(doc.RootElement, "status");
        if (status.Equals("REMOVED", StringComparison.OrdinalIgnoreCase))
        {
            string name = doc.RootElement.TryGetProperty("device", out var dev) ? ReadString(dev, "DisplayName") : "";
            string fp = doc.RootElement.TryGetProperty("device", out var dev2) ? ReadString(dev2, "Fingerprint") : "";
            Console.WriteLine($"Successfully removed and revoked device '{name}' ({fp}).");
            return 0;
        }

        string reason = ReadString(doc.RootElement, "reason");
        Console.Error.WriteLine($"Error: {(string.IsNullOrWhiteSpace(reason) ? status : reason)}");
        return 1;
    }

    private static int HandleLock(ConsoleLogger logger)
    {
        Console.WriteLine("Locking graphical session...");
        var session = CliPlatform.GetActiveSessionInfo();
        if (!string.IsNullOrWhiteSpace(session.SessionId) &&
            TryRun("loginctl", new[] { "lock-session", session.SessionId }))
        {
            Console.WriteLine("Workstation session locked.");
            return 0;
        }
        if (TryRun("loginctl", new[] { "lock-sessions" }))
        {
            Console.WriteLine("Workstation session locked.");
            return 0;
        }

        Console.Error.WriteLine("Failed to lock session via loginctl.");
        return 1;
    }

    private static bool TryRun(string fileName, string[] args, int timeoutMs = 3000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi);
            bool exited = p != null && p.WaitForExit(timeoutMs);
            if (!exited && p != null)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
            }
            return exited && p != null && p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static int HandleUnlock(CliConfig config, ConsoleLogger logger)
    {
        var session = CliPlatform.GetActiveSessionInfo();
        if (string.IsNullOrEmpty(session.UserName))
        {
            Console.Error.WriteLine("Error: Unable to identify active user session.");
            return 1;
        }

        if (!File.Exists(config.PamSocketPath))
        {
            Console.Error.WriteLine($"Error: PAM auth socket '{config.PamSocketPath}' is not active. Is tether.service running?");
            return 1;
        }

        try
        {
            byte[]? body = SendUnixRequest(config.PamSocketPath, new
            {
                action = "REQUEST_PHONE_AUTH",
                user = session.UserName
            });
            if (body == null)
            {
                Console.Error.WriteLine("Failed to request phone unlock authorization.");
                return 1;
            }
            using var doc = JsonDocument.Parse(body);
            string status = ReadString(doc.RootElement, "status");
            string message = ReadString(doc.RootElement, "message");
            string reason = ReadString(doc.RootElement, "reason");

            if (status == "PROMPTED")
            {
                Console.WriteLine($"Unlock authorization request dispatched to connected phone for user '{session.UserName}'.");
                Console.WriteLine("Please approve the unlock request on your phone.");
                return 0;
            }
            Console.Error.WriteLine($"Error: Unlock request rejected: {(!string.IsNullOrEmpty(reason) ? reason : (!string.IsNullOrEmpty(message) ? message : status))}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error communicating with PAM auth socket: {ex.Message}");
            return 1;
        }
    }

    private static int HandleRestart(CliConfig config)
    {
        Console.WriteLine("Requesting tether.service restart...");
        if (File.Exists(config.PamSocketPath))
        {
            try
            {
                byte[]? body = SendUnixRequest(config.PamSocketPath, new { action = "RESTART_REQUEST" });
                if (body != null)
                {
                    using var doc = JsonDocument.Parse(body);
                    if (ReadString(doc.RootElement, "status") == "RESTARTING")
                    {
                        Console.WriteLine("Tether background daemon restart signal accepted via secure IPC.");
                        return 0;
                    }
                }
            }
            catch { }
        }

        if (TryRun("systemctl", new[] { "restart", "tether.service" }, 10000))
        {
            Console.WriteLine("Tether Linux Daemon successfully restarted.");
            return 0;
        }
        Console.Error.WriteLine("Failed to restart tether.service.");
        return 1;
    }

    private static int HandleGreeter(string[] args)
    {
        string greeterPath = "/usr/local/bin/tether-greeter";
        if (!File.Exists(greeterPath))
        {
            // Relative fallback in repo
            greeterPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../tools/tether-greeter/tether-greeter"));
        }
        if (!File.Exists(greeterPath))
        {
            Console.Error.WriteLine("Error: tether-greeter helper was not found.");
            return 1;
        }

        try
        {
            bool isExecutable = OperatingSystem.IsLinux() &&
                (File.GetUnixFileMode(greeterPath) & UnixFileMode.UserExecute) != 0;
            var psi = new ProcessStartInfo
            {
                FileName = isExecutable ? greeterPath : "python3",
                UseShellExecute = false
            };
            if (!isExecutable)
                psi.ArgumentList.Add(greeterPath);
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            using var p = Process.Start(psi);
            p?.WaitForExit();
            return p?.ExitCode ?? 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error launching greeter tile: {ex.Message}");
            return 1;
        }
    }

    private static int HandleLogs(string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "journalctl",
            UseShellExecute = false
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add("tether.service");
        if (args.Contains("-f") || args.Contains("--follow"))
        {
            psi.ArgumentList.Add("-f");
        }
        else
        {
            psi.ArgumentList.Add("-n");
            psi.ArgumentList.Add("50");
            psi.ArgumentList.Add("--no-pager");
        }

        try
        {
            using var p = Process.Start(psi);
            p?.WaitForExit();
            return p?.ExitCode ?? 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error reading logs: {ex.Message}");
            return 1;
        }
    }

    private static int HandleRecovery(string[] args, ConsoleLogger logger)
    {
        if (args.Length > 0 && args[0] is "--restore-pam" or "restore" or "restore-pam")
        {
            return HandlePamRestore();
        }

        return HandlePamStatus(CliConfig.Load());
    }

    private static int HandlePamStatus(CliConfig config)
    {
        Console.WriteLine("=== Tether PAM & Authentication Health Check ===");

        var searchPaths = new List<string>
        {
            "/usr/lib64/security/pam_tether.so",
            "/usr/lib/x86_64-linux-gnu/security/pam_tether.so",
            "/lib/x86_64-linux-gnu/security/pam_tether.so",
            "/usr/lib/aarch64-linux-gnu/security/pam_tether.so",
            "/lib/aarch64-linux-gnu/security/pam_tether.so",
            "/usr/lib/security/pam_tether.so",
            "/lib/security/pam_tether.so"
        };
        foreach (string baseDir in new[] { "/usr/lib", "/usr/lib64", "/lib" })
        {
            try
            {
                if (!Directory.Exists(baseDir)) continue;
                foreach (string d in Directory.GetDirectories(baseDir))
                {
                    string candidate = Path.Combine(d, "security", "pam_tether.so");
                    if (File.Exists(candidate)) searchPaths.Add(candidate);
                }
            }
            catch { }
        }
        string? foundSo = searchPaths.Distinct().FirstOrDefault(File.Exists);
        if (foundSo != null)
        {
            Console.WriteLine($"[OK] Native PAM module found: {foundSo}");
        }
        else
        {
            Console.WriteLine("[WARN] Native pam_tether.so shared library not found in standard security paths!");
        }

        string[] pamConfigs = new[]
        {
            "/etc/pam.d/gdm-password",
            "/etc/pam.d/sddm",
            "/etc/pam.d/lightdm"
        };

        foreach (var file in pamConfigs)
        {
            if (File.Exists(file))
            {
                bool hasTether = false;
                try
                {
                    hasTether = File.ReadAllLines(file).Any(l =>
                    {
                        string trimmed = l.TrimStart();
                        return !trimmed.StartsWith('#') && trimmed.Contains("pam_tether.so");
                    });
                }
                catch { }

                bool hasBackup = File.Exists(file + ".tether-orig");
                Console.WriteLine($"[INFO] {file}: Configured={hasTether}, Pristine Backup Present={hasBackup}");
            }
        }

        if (File.Exists(config.PamSocketPath))
        {
            Console.WriteLine($"[OK] PAM auth socket present: {config.PamSocketPath}");
        }
        else
        {
            Console.WriteLine($"[INFO] PAM auth socket '{config.PamSocketPath}' not active (starts when daemon is running).");
        }

        Console.WriteLine("\nTo restore pristine PAM configs: sudo tetherctl recover --restore-pam");
        return 0;
    }

    private static int HandlePamRestore()
    {
        if (CliPlatform.IsLinux && !CliPlatform.IsRoot)
        {
            Console.Error.WriteLine("Error: Restoring PAM configuration requires root privileges. Please run: sudo tetherctl recover --restore-pam");
            return 1;
        }

        Console.WriteLine("=== Restoring Pristine PAM Configurations ===");

        string[] pamConfigs = new[]
        {
            "/etc/pam.d/gdm-password",
            "/etc/pam.d/sddm",
            "/etc/pam.d/lightdm"
        };

        int restoredCount = 0;
        int failureCount = 0;
        foreach (var file in pamConfigs)
        {
            string backup = file + ".tether-orig";
            try
            {
                if (File.Exists(backup))
                {
                    string? dir = Path.GetDirectoryName(file);
                    string tmp = Path.Combine(dir ?? "/etc/pam.d", $".{Path.GetFileName(file)}.tether-restore.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        File.Copy(backup, tmp, overwrite: false);
                        if (!OperatingSystem.IsLinux() || (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                        {
                            if (OperatingSystem.IsLinux())
                                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                        }
                        File.Move(tmp, file, overwrite: true);
                        RunRestorecon(file);
                        File.Delete(backup);
                        Console.WriteLine($"[OK] Restored pristine backup: {backup} -> {file}");
                        restoredCount++;
                    }
                    finally
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    }
                }
                else if (File.Exists(file))
                {
                    var lines = File.ReadAllLines(file).Where(l => !(l.Contains("pam_tether.so") && !l.TrimStart().StartsWith('#'))).ToArray();
                    string? dir = Path.GetDirectoryName(file);
                    string tmp = Path.Combine(dir ?? "/etc/pam.d", $".{Path.GetFileName(file)}.tether-clean.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        File.WriteAllLines(tmp, lines);
                        if (OperatingSystem.IsLinux())
                            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                        File.Move(tmp, file, overwrite: true);
                        RunRestorecon(file);
                        Console.WriteLine($"[OK] Stripped pam_tether.so entries from: {file}");
                        restoredCount++;
                    }
                    finally
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                failureCount++;
                Console.Error.WriteLine($"[ERROR] Failed to restore {file}: {ex.Message}");
            }
        }

        Console.WriteLine($"PAM restoration complete. ({restoredCount} file(s) processed, {failureCount} failure(s))");
        return failureCount == 0 ? 0 : 1;
    }

    private static void RunRestorecon(string path)
    {
        Process? p = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "restorecon",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-F");
            psi.ArgumentList.Add(path);
            p = Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // restorecon is absent on non-SELinux distributions; nothing to relabel.
            return;
        }

        if (p == null) return;
        using (p)
        {
            bool exited = p.WaitForExit(3000);
            if (!exited)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                throw new IOException($"restorecon timed out for '{path}'.");
            }
            if (p.ExitCode != 0)
            {
                string stderr = p.StandardError.ReadToEnd().Trim();
                throw new IOException($"restorecon failed for '{path}' (exit {p.ExitCode}): {stderr}");
            }
        }
    }

    /// <summary>Bounded synchronous Unix-socket IPC helper with explicit timeouts.</summary>
    private static byte[]? SendUnixRequest(string socketPath, object payload, int timeoutMs = 3000, int maxResponseBytes = 262144)
    {
        if (!File.Exists(socketPath)) return null;
        try
        {
            using var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            sock.ReceiveTimeout = timeoutMs;
            sock.SendTimeout = timeoutMs;
            using var cts = new CancellationTokenSource(timeoutMs);
            sock.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cts.Token).AsTask().GetAwaiter().GetResult();

            byte[] reqBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            if (reqBytes.Length <= 0 || reqBytes.Length > 4096) return null;
            byte[] packet = new byte[4 + reqBytes.Length];
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(0, 4), reqBytes.Length);
            reqBytes.CopyTo(packet.AsSpan(4));
            SendAll(sock, packet);

            byte[] lenBytes = new byte[4];
            ReadExactly(sock, lenBytes, timeoutMs);
            int respLen = BinaryPrimitives.ReadInt32BigEndian(lenBytes);
            if (respLen <= 0 || respLen > maxResponseBytes) return null;
            byte[] body = new byte[respLen];
            ReadExactly(sock, body, timeoutMs);
            return body;
        }
        catch
        {
            return null;
        }
    }

    private static void SendAll(Socket sock, byte[] data)
    {
        int sent = 0;
        while (sent < data.Length)
        {
            int n = sock.Send(data, sent, data.Length - sent, SocketFlags.None);
            if (n <= 0) throw new IOException("Socket closed while sending.");
            sent += n;
        }
    }

    private static void ReadExactly(Socket sock, byte[] buffer, int timeoutMs)
    {
        int total = 0;
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (total < buffer.Length)
        {
            int remaining = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
            if (remaining <= 1) throw new TimeoutException("Timed out waiting for daemon IPC response.");
            sock.ReceiveTimeout = remaining;
            int n = sock.Receive(buffer, total, buffer.Length - total, SocketFlags.None);
            if (n <= 0) throw new IOException("Socket closed while receiving.");
            total += n;
        }
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return "";
        foreach (var prop in element.EnumerateObject())
        {
            if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            return prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString() ?? "",
                JsonValueKind.Number => prop.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => ""
            };
        }
        return "";
    }

    private static bool ReadBool(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.True)
                return true;
        }
        return false;
    }

    private static bool TryReadInt64(JsonElement element, string name, out long value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var prop in element.EnumerateObject())
        {
            if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt64(out value)) return true;
        }
        return false;
    }
}
