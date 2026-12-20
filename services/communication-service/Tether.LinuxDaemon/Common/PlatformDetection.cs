using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Tether.LinuxDaemon.Common;

public enum DisplayServer
{
    Unknown,
    Wayland,
    X11,
    Headless
}

public enum DesktopEnvironment
{
    Unknown,
    Gnome,
    Kde,
    Xfce,
    Other
}

public sealed class LinuxSessionInfo
{
    public string SessionId { get; init; } = "";
    public uint Uid { get; init; }
    public uint Gid { get; init; }
    public string UserName { get; init; } = "";
    public DisplayServer DisplayServer { get; init; } = DisplayServer.Unknown;
    public DesktopEnvironment DesktopEnvironment { get; init; } = DesktopEnvironment.Unknown;
    public string? DisplayName { get; init; }
    public string? WaylandDisplay { get; init; }
    public string? XdgRuntimeDir { get; init; }
    public string? XAuthority { get; init; }
    public string? DesktopName { get; init; }
    public string? SessionClass { get; init; }
    public string? Seat { get; init; }
    public bool IsLocked { get; init; }
    public bool IsActive { get; init; }
    public bool IsRemote { get; init; }
    public int LeaderProcessId { get; init; }
}

public static class PlatformDetection
{
    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();

    [DllImport("libc", EntryPoint = "getpwuid")]
    private static extern IntPtr getpwuid(uint uid);

    [DllImport("libc", EntryPoint = "getpwnam")]
    private static extern IntPtr getpwnam(string name);

    internal static readonly object NssLock = new();

    public static bool IsLinux => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

    public static bool IsRoot => IsLinux && geteuid() == 0;

    public static string GetDistributionName()
    {
        if (!IsLinux) return "Non-Linux";

        try
        {
            if (File.Exists("/etc/os-release"))
            {
                foreach (var line in File.ReadAllLines("/etc/os-release"))
                {
                    if (line.StartsWith("PRETTY_NAME=", StringComparison.OrdinalIgnoreCase))
                    {
                        return line.Substring("PRETTY_NAME=".Length).Trim('"', '\'');
                    }
                }
            }
        }
        catch { }

        return "Linux (Generic)";
    }

    /// <summary>Returns the primary gid for a user, or 0 when it cannot be resolved.</summary>
    public static uint GetUserPrimaryGid(string? userName)
    {
        if (!IsLinux || string.IsNullOrWhiteSpace(userName)) return 0;
        try
        {
            lock (NssLock)
            {
                IntPtr ptr = getpwnam(userName);
                if (ptr != IntPtr.Zero)
                {
                    return unchecked((uint)Marshal.ReadInt32(ptr, 2 * IntPtr.Size + 4));
                }
            }
        }
        catch { }
        return 0;
    }

    public static string? GetUserHomeDirectory(string? userName)
    {
        if (string.IsNullOrEmpty(userName)) return null;

        if (IsLinux)
        {
            try
            {
                lock (NssLock)
                {
                    IntPtr ptr = getpwnam(userName);
                    if (ptr != IntPtr.Zero)
                    {
                        IntPtr dirPtr = Marshal.ReadIntPtr(ptr, 4 * IntPtr.Size);
                        if (dirPtr != IntPtr.Zero)
                        {
                            string? dir = Marshal.PtrToStringUTF8(dirPtr);
                            if (!string.IsNullOrEmpty(dir) && Path.IsPathRooted(dir) &&
                                dir != "/" && !dir.Contains("..", StringComparison.Ordinal) &&
                                Directory.Exists(dir))
                            {
                                return dir;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        foreach (var candidate in new[] { $"/home/{userName}", $"/var/home/{userName}" })
        {
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>
    /// Populates the environment a desktop tool needs to reach the user's session
    /// (display, X authorisation cookie, session bus, runtime dir).
    /// </summary>
    public static void ApplySessionEnvironment(ProcessStartInfo psi, LinuxSessionInfo session)
    {
        string runtimeDir = !string.IsNullOrEmpty(session.XdgRuntimeDir) && IsSafeDirectoryPath(session.XdgRuntimeDir)
            ? session.XdgRuntimeDir
            : $"/run/user/{session.Uid}";

        psi.Environment["XDG_RUNTIME_DIR"] = runtimeDir;
        psi.Environment["DBUS_SESSION_BUS_ADDRESS"] = $"unix:path={runtimeDir}/bus";
        if (!string.IsNullOrEmpty(session.DisplayName)) psi.Environment["DISPLAY"] = session.DisplayName;
        if (!string.IsNullOrEmpty(session.WaylandDisplay)) psi.Environment["WAYLAND_DISPLAY"] = session.WaylandDisplay;
        if (session.DisplayServer == DisplayServer.Wayland)
            psi.Environment["XDG_SESSION_TYPE"] = "wayland";
        else if (session.DisplayServer == DisplayServer.X11)
            psi.Environment["XDG_SESSION_TYPE"] = "x11";
        if (!string.IsNullOrWhiteSpace(session.DesktopName))
            psi.Environment["XDG_CURRENT_DESKTOP"] = session.DesktopName;

        string? xauth = session.XAuthority ?? Path.Combine(runtimeDir, "Xauthority");
        if (!File.Exists(xauth))
        {
            string? home = GetUserHomeDirectory(session.UserName);
            string? homeXauth = home != null ? Path.Combine(home, ".Xauthority") : null;
            xauth = homeXauth != null && File.Exists(homeXauth) ? homeXauth : null;
        }
        if (xauth != null) psi.Environment["XAUTHORITY"] = xauth;
    }

    private static bool IsSafeDirectoryPath(string path)
    {
        try
        {
            if (!Path.IsPathRooted(path) || path.Contains("..", StringComparison.Ordinal))
                return false;
            var info = new DirectoryInfo(path);
            return info.Exists && info.LinkTarget == null && (info.Attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Returns true only for an identified, active, non-root graphical login session.
    /// This predicate is shared by privileged desktop and audio operations.
    /// </summary>
    public static bool IsSafeNonRootDesktopSession(LinuxSessionInfo? session)
    {
        return session != null &&
            session.Uid != 0 &&
            !string.IsNullOrWhiteSpace(session.UserName) &&
            !string.Equals(session.UserName, "root", StringComparison.OrdinalIgnoreCase) &&
            session.IsActive &&
            !session.IsRemote &&
            session.DisplayServer is DisplayServer.X11 or DisplayServer.Wayland;
    }

    /// <summary>
    /// Returns true only when an active, local, non-root, unlocked user graphical session
    /// is available to receive an interactive consent or pairing prompt.
    /// </summary>
    public static bool IsSafeUnlockedDesktopSessionForConsent(LinuxSessionInfo? session)
    {
        return IsSafeNonRootDesktopSession(session) &&
               !session!.IsLocked &&
               (string.IsNullOrWhiteSpace(session.SessionClass) ||
                string.Equals(session.SessionClass, "user", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Builds a ProcessStartInfo that runs a tool as the active desktop user. The daemon is
    /// root, so running display/audio clients directly would target root's empty session.
    /// </summary>
    public static ProcessStartInfo CreateSessionProcessInfo(string tool, IReadOnlyList<string> args, bool redirectOutput = false)
    {
        return CreateSessionProcessInfo(tool, args, GetActiveSessionInfo(), redirectOutput);
    }

    public static ProcessStartInfo CreateSessionProcessInfo(
        string tool,
        IReadOnlyList<string> args,
        LinuxSessionInfo session,
        bool redirectOutput = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirectOutput,
            RedirectStandardError = redirectOutput
        };
        // Never leak the daemon's root environment (secrets, LD_*, TETHER_*, etc.) into
        // user-session child processes.
        psi.Environment.Clear();
        psi.Environment["PATH"] = "/usr/local/bin:/usr/bin:/bin";
        psi.Environment["LANG"] = "C.UTF-8";
        if (!string.IsNullOrEmpty(session.UserName))
        {
            psi.Environment["HOME"] = GetUserHomeDirectory(session.UserName) ?? "/";
            psi.Environment["USER"] = session.UserName;
            psi.Environment["LOGNAME"] = session.UserName;
        }

        if (IsRoot)
        {
            // This helper is exclusively for desktop-session operations. A privileged daemon
            // must never fall back to launching a desktop-facing process as root when logind
            // cannot identify a non-root graphical session.
            if (!IsSafeNonRootDesktopSession(session))
            {
                throw new InvalidOperationException(
                    "Refusing desktop process launch: no active non-root graphical session was identified.");
            }

            psi.FileName = File.Exists("/usr/sbin/runuser") ? "/usr/sbin/runuser" : "/sbin/runuser";
            if (!File.Exists(psi.FileName))
            {
                throw new FileNotFoundException("runuser is required to safely enter the desktop user's session.");
            }
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(session.UserName);
            psi.ArgumentList.Add("--");
        }
        else
        {
            psi.FileName = tool;
        }

        // FileName already supplies argv[0] for direct execution. Only runuser
        // needs the target tool inserted as its command argument.
        if (IsRoot)
        {
            psi.ArgumentList.Add(tool);
        }
        foreach (var a in args) psi.ArgumentList.Add(a);
        ApplySessionEnvironment(psi, session);
        return psi;
    }

    public static LinuxSessionInfo GetActiveSessionInfo()
    {
        var candidates = new List<LinuxSessionInfo>();
        try
        {
            string sessions = RunLoginCtl("list-sessions", "--no-legend", "--no-pager");
            foreach (string line in sessions.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] fields = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length == 0) continue;
                string id = fields[0];
                if (string.IsNullOrWhiteSpace(id) || id.Length > 64 ||
                    !id.All(c => char.IsAsciiLetterOrDigit(c))) continue;
                var candidate = QuerySessionDetails(id);
                if (candidate != null && candidate.IsActive && !candidate.IsRemote &&
                    (string.IsNullOrWhiteSpace(candidate.SessionClass) ||
                     string.Equals(candidate.SessionClass, "user", StringComparison.OrdinalIgnoreCase)) &&
                    (candidate.DisplayServer == DisplayServer.Wayland || candidate.DisplayServer == DisplayServer.X11))
                    candidates.Add(candidate);
            }
        }
        catch { }

        // Prefer an unlocked session on seat0 with a real display endpoint and a live session leader.
        var selected = candidates
            .OrderByDescending(s => !s.IsLocked)
            .ThenByDescending(s => string.Equals(s.Seat, "seat0", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.DisplayServer == DisplayServer.Wayland
                ? !string.IsNullOrWhiteSpace(s.WaylandDisplay)
                : !string.IsNullOrWhiteSpace(s.DisplayName))
            .ThenByDescending(s => s.LeaderProcessId > 0)
            .FirstOrDefault();
        if (selected != null) return selected;

        // No logind session (containers/minimal systems): use the daemon's real UID and
        // inherited environment. Never guess UID 1000, :0, wayland-0, or GNOME.
        uint uid = IsLinux ? geteuid() : 0;
        string user = GetUserNameForUid(uid) ?? Environment.UserName;
        string? display = Environment.GetEnvironmentVariable("DISPLAY");
        string? wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        string desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
        var server = !string.IsNullOrWhiteSpace(wayland) ? DisplayServer.Wayland
            : !string.IsNullOrWhiteSpace(display) ? DisplayServer.X11
            : DisplayServer.Headless;

        return new LinuxSessionInfo
        {
            SessionId = "",
            Uid = uid,
            Gid = GetUserPrimaryGid(user),
            UserName = user,
            DisplayServer = server,
            DesktopEnvironment = ParseDesktopEnvironment(desktop),
            DesktopName = desktop,
            DisplayName = display,
            WaylandDisplay = wayland,
            XdgRuntimeDir = runtime ?? (Directory.Exists($"/run/user/{uid}") ? $"/run/user/{uid}" : null),
            IsActive = server != DisplayServer.Headless
        };
    }

    private static LinuxSessionInfo? QuerySessionDetails(string sessionId)
    {
        try
        {
            string output = RunLoginCtl("show-session", sessionId, "--no-pager");
            if (string.IsNullOrWhiteSpace(output)) return null;

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in output.Split('\n'))
            {
                int equals = raw.IndexOf('=');
                if (equals > 0) values[raw[..equals].Trim()] = raw[(equals + 1)..].Trim();
            }

            uint.TryParse(Value(values, "User"), out uint uid);
            int.TryParse(Value(values, "Leader"), out int leader);
            string name = Value(values, "Name");
            string type = Value(values, "Type");
            string state = Value(values, "State");
            string sessionClass = Value(values, "Class");
            string seat = Value(values, "Seat");
            bool active = Value(values, "Active").Equals("yes", StringComparison.OrdinalIgnoreCase)
                || state.Equals("active", StringComparison.OrdinalIgnoreCase);
            bool remote = Value(values, "Remote").Equals("yes", StringComparison.OrdinalIgnoreCase);
            bool locked = Value(values, "LockedHint").Equals("yes", StringComparison.OrdinalIgnoreCase);

            var env = leader > 0 ? ReadProcessEnvironment(leader) : new Dictionary<string, string>();
            string? runtime = EnvironmentValue(env, "XDG_RUNTIME_DIR");
            if (string.IsNullOrWhiteSpace(runtime) && Directory.Exists($"/run/user/{uid}"))
                runtime = $"/run/user/{uid}";

            string? display = EnvironmentValue(env, "DISPLAY") ?? NullIfEmpty(Value(values, "Display"));
            string? wayland = EnvironmentValue(env, "WAYLAND_DISPLAY");
            if (type.Equals("wayland", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(wayland))
                wayland = FindWaylandSocket(runtime);

            string desktop = Value(values, "Desktop");
            if (string.IsNullOrWhiteSpace(desktop))
                desktop = EnvironmentValue(env, "XDG_CURRENT_DESKTOP") ?? EnvironmentValue(env, "DESKTOP_SESSION") ?? "";

            string? xauth = EnvironmentValue(env, "XAUTHORITY");
            var server = type.ToLowerInvariant() switch
            {
                "wayland" => DisplayServer.Wayland,
                "x11" => DisplayServer.X11,
                "tty" => DisplayServer.Headless,
                _ => !string.IsNullOrWhiteSpace(wayland) ? DisplayServer.Wayland
                    : !string.IsNullOrWhiteSpace(display) ? DisplayServer.X11
                    : DisplayServer.Unknown
            };

            string resolvedUser = string.IsNullOrWhiteSpace(name) ? GetUserNameForUid(uid) ?? "" : name;
            return new LinuxSessionInfo
            {
                SessionId = sessionId,
                Uid = uid,
                Gid = GetUserPrimaryGid(resolvedUser),
                UserName = resolvedUser,
                DisplayServer = server,
                DesktopEnvironment = ParseDesktopEnvironment(desktop),
                DesktopName = desktop,
                SessionClass = NullIfEmpty(sessionClass),
                Seat = NullIfEmpty(seat),
                DisplayName = display,
                WaylandDisplay = wayland,
                XdgRuntimeDir = runtime,
                XAuthority = xauth,
                IsLocked = locked,
                IsActive = active,
                IsRemote = remote,
                LeaderProcessId = leader
            };
        }
        catch { return null; }
    }

    private static string RunLoginCtl(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "loginctl",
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
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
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
        catch { return ""; }
    }

    private static Dictionary<string, string> ReadProcessEnvironment(int pid)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            byte[] bytes = File.ReadAllBytes($"/proc/{pid}/environ");
            foreach (string entry in Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = entry.IndexOf('=');
                if (equals > 0) result[entry[..equals]] = entry[(equals + 1)..];
            }
        }
        catch { }
        return result;
    }

    private static string? FindWaylandSocket(string? runtime)
    {
        if (string.IsNullOrWhiteSpace(runtime) || !Directory.Exists(runtime)) return null;
        try
        {
            return Directory.GetFiles(runtime, "wayland-*", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name) &&
                                        !name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) &&
                                        !name.Contains(".lock.", StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    private static string Value(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? value) ? value : "";

    private static string? EnvironmentValue(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? GetUserNameForUid(uint uid)
    {
        if (!IsLinux) return null;
        try
        {
            lock (NssLock)
            {
                IntPtr ptr = getpwuid(uid);
                if (ptr != IntPtr.Zero)
                {
                    IntPtr namePtr = Marshal.ReadIntPtr(ptr, 0);
                    if (namePtr != IntPtr.Zero)
                    {
                        string? name = Marshal.PtrToStringUTF8(namePtr);
                        if (!string.IsNullOrEmpty(name)) return name;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static DesktopEnvironment ParseDesktopEnvironment(string desktop)
    {
        if (desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase)) return DesktopEnvironment.Gnome;
        if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase) || desktop.Contains("PLASMA", StringComparison.OrdinalIgnoreCase)) return DesktopEnvironment.Kde;
        if (desktop.Contains("XFCE", StringComparison.OrdinalIgnoreCase)) return DesktopEnvironment.Xfce;
        if (desktop.Contains("SWAY", StringComparison.OrdinalIgnoreCase) ||
            desktop.Contains("HYPRLAND", StringComparison.OrdinalIgnoreCase) ||
            desktop.Contains("I3", StringComparison.OrdinalIgnoreCase) ||
            desktop.Contains("CINNAMON", StringComparison.OrdinalIgnoreCase) ||
            desktop.Contains("MATE", StringComparison.OrdinalIgnoreCase) ||
            desktop.Contains("COSMIC", StringComparison.OrdinalIgnoreCase))
            return DesktopEnvironment.Other;
        return string.IsNullOrWhiteSpace(desktop) ? DesktopEnvironment.Unknown : DesktopEnvironment.Other;
    }
}
