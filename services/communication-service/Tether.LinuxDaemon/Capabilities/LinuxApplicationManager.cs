using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Desktop;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Capabilities;

public sealed record LinuxInstalledApp
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("path")] public string Path { get; init; } = "";
    [JsonPropertyName("iconB64")] public string? IconB64 { get; init; }
}

public sealed record LinuxRunningWindow
{
    [JsonPropertyName("hwnd")] public long Hwnd { get; init; }
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonPropertyName("processName")] public string ProcessName { get; init; } = "";
    [JsonPropertyName("pid")] public int Pid { get; init; }
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("isMinimized")] public bool IsMinimized { get; init; }
    [JsonPropertyName("isMaximized")] public bool IsMaximized { get; init; }
    [JsonPropertyName("iconB64")] public string? IconB64 { get; init; }
}

public static class LinuxApplicationManager
{
    public static List<LinuxInstalledApp> GetInstalledApps(ITetherLogger logger)
    {
        var apps = new Dictionary<string, LinuxInstalledApp>(StringComparer.OrdinalIgnoreCase);

        var searchDirs = new List<string>
        {
            "/usr/share/applications",
            "/usr/local/share/applications",
            "/var/lib/flatpak/exports/share/applications"
        };
        var session = PlatformDetection.GetActiveSessionInfo();
        if (!string.IsNullOrEmpty(session.UserName))
        {
            string? home = PlatformDetection.GetUserHomeDirectory(session.UserName);
            if (!string.IsNullOrWhiteSpace(home))
            {
                searchDirs.Add(Path.Combine(home, ".local", "share", "applications"));
                searchDirs.Add(Path.Combine(home, ".local", "share", "flatpak", "exports", "share", "applications"));
            }
        }

        foreach (var dir in searchDirs)
        {
            if (!Directory.Exists(dir)) continue;

            try
            {
                foreach (var file in Directory.GetFiles(dir, "*.desktop"))
                {
                    try
                    {
                        var app = ParseDesktopFile(file);
                        if (app != null && !string.IsNullOrWhiteSpace(app.Name) && IsValidDesktopEntryId(app.Path) && !apps.ContainsKey(app.Name))
                        {
                            apps[app.Name] = app;
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                logger.Debug($"LinuxApplicationManager: Failed reading {dir}: {ex.Message}");
            }
        }

        return apps.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static LinuxInstalledApp? ParseDesktopFile(string path)
    {
        string? name = null;
        string? icon = null;
        bool noDisplay = false;
        bool isApplication = false;

        foreach (var rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("[") && line != "[Desktop Entry]")
            {
                break; // only parse [Desktop Entry] section
            }

            if (line.StartsWith("Type=", StringComparison.OrdinalIgnoreCase))
            {
                if (line.Substring(5).Trim().Equals("Application", StringComparison.OrdinalIgnoreCase))
                {
                    isApplication = true;
                }
            }
            else if (line.StartsWith("Name=", StringComparison.OrdinalIgnoreCase) && name == null)
            {
                name = line.Substring(5).Trim();
            }
            else if (line.StartsWith("Icon=", StringComparison.OrdinalIgnoreCase) && icon == null)
            {
                icon = line.Substring(5).Trim();
            }
            else if (line.StartsWith("NoDisplay=", StringComparison.OrdinalIgnoreCase))
            {
                if (bool.TryParse(line.Substring(10).Trim(), out bool nd) && nd)
                {
                    noDisplay = true;
                }
            }
        }

        if (!isApplication || noDisplay || string.IsNullOrEmpty(name))
        {
            return null;
        }

        string? iconB64 = ResolveIconBase64(icon);

        return new LinuxInstalledApp
        {
            Name = name,
            // Send a desktop-entry identifier to the phone, never an executable command line.
            // Launch requests are resolved by the desktop shell and cannot supply arbitrary argv.
            Path = System.IO.Path.GetFileNameWithoutExtension(path),
            IconB64 = iconB64
        };
    }

    private static readonly Regex SafeIconNamePattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.Compiled);

    private static string? ResolveIconBase64(string? iconName)
    {
        if (string.IsNullOrWhiteSpace(iconName)) return null;
        string icon = iconName.Trim();
        if (icon.Contains("..", StringComparison.Ordinal) || icon.Contains('/') || icon.Contains('\\')) return null;
        if (!SafeIconNamePattern.IsMatch(icon)) return null;

        var session = PlatformDetection.GetActiveSessionInfo();
        try
        {
            var candidates = new List<string> { $"/usr/share/pixmaps/{icon}.png" };
            if (!string.IsNullOrEmpty(session.UserName))
            {
                string? home = PlatformDetection.GetUserHomeDirectory(session.UserName);
                if (!string.IsNullOrWhiteSpace(home))
                {
                    candidates.Add(Path.Combine(home, ".local", "share", "icons", $"{icon}.png"));
                }
            }

            foreach (string candidate in candidates)
            {
                if (!SessionFileReader.TryNormalizeSafePath(candidate, out string safePath)) continue;
                byte[]? data = SessionFileReader.ReadBoundedAsync(
                    safePath, 200_000, session, null, requireImageMagic: false).GetAwaiter().GetResult();
                if (SessionFileReader.HasPngMagic(data))
                    return Convert.ToBase64String(data!);
            }
        }
        catch { }

        return null;
    }

    private static readonly Regex WindowIdPattern = new(@"^(0x[0-9a-fA-F]{1,16}|[0-9]{1,10})$", RegexOptions.Compiled);

    public static List<LinuxRunningWindow> GetRunningWindows(ITetherLogger logger)
    {
        var windows = new List<LinuxRunningWindow>();

        var session = PlatformDetection.GetActiveSessionInfo();
        if (session.DisplayServer != DisplayServer.X11 || string.IsNullOrEmpty(session.DisplayName))
        {
            // Native Wayland deliberately does not expose global window enumeration; XWayland's
            // DISPLAY must not masquerade as full X11 window management support.
            logger.Info($"LinuxApplicationManager: Window enumeration is not supported on {session.DisplayServer}.");
            return windows;
        }

        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo("wmctrl", new[] { "-l", "-p", "-G", "-x" }, redirectOutput: true);
            using var p = Process.Start(psi);
            if (p != null)
            {
                // Drain output while the process runs; waiting before reading can deadlock
                // when wmctrl fills its redirected stdout pipe.
                var outputTask = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                bool exited = p.WaitForExit(1500);
                if (!exited)
                {
                    try { p.Kill(true); } catch { }
                    try { p.WaitForExit(500); } catch { }
                    logger.Warning("LinuxApplicationManager: wmctrl timed out.");
                    return windows;
                }
                string output = outputTask.GetAwaiter().GetResult();
                if (p.ExitCode != 0)
                {
                    logger.Warning($"LinuxApplicationManager: wmctrl failed (exit {p.ExitCode}); window list unavailable.");
                    return windows;
                }

                // Format with -G: <winId> <desk> <pid> <x> <y> <w> <h> <class> <client> <title>
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = Regex.Split(line.Trim(), @"\s+");
                    if (parts.Length >= 9)
                    {
                        string idHex = parts[0];
                        long hwnd = 0;
                        if (idHex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        {
                            long.TryParse(idHex.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hwnd);
                        }

                        int.TryParse(parts[2], out int pid);
                        int.TryParse(parts[5], out int width);
                        int.TryParse(parts[6], out int height);
                        string procName = parts[7];
                        string title = string.Join(" ", parts.Skip(9));

                        windows.Add(new LinuxRunningWindow
                        {
                            Hwnd = hwnd > 0 ? hwnd : (pid > 0 ? pid : 1),
                            Title = string.IsNullOrWhiteSpace(title) ? procName : title,
                            ProcessName = procName,
                            Pid = pid,
                            Width = Math.Max(0, width),
                            Height = Math.Max(0, height),
                            IsMinimized = false,
                            IsMaximized = false
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.Debug($"LinuxApplicationManager: wmctrl error: {ex.Message}");
        }

        return windows;
    }

    /// <summary>
    /// Accepts only a desktop-entry ID. Executable paths, shell fragments, and arbitrary
    /// arguments are intentionally rejected; the desktop shell resolves the trusted entry.
    /// </summary>
    public static bool IsValidDesktopEntryId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string id = value.Trim();
        if (id.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase))
            id = id[..^8];

        return id.Length is > 0 and <= 255 &&
            !id.Contains("..", StringComparison.Ordinal) &&
            Regex.IsMatch(id, @"^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);
    }

    private static string? ResolveDesktopEntryFile(string desktopId)
    {
        var searchDirs = new List<string>
        {
            "/usr/share/applications",
            "/usr/local/share/applications",
            "/var/lib/flatpak/exports/share/applications"
        };

        var session = PlatformDetection.GetActiveSessionInfo();
        if (!string.IsNullOrWhiteSpace(session.UserName))
        {
            string? home = PlatformDetection.GetUserHomeDirectory(session.UserName);
            if (!string.IsNullOrWhiteSpace(home))
            {
                searchDirs.Add(Path.Combine(home, ".local", "share", "applications"));
                searchDirs.Add(Path.Combine(home, ".local", "share", "flatpak", "exports", "share", "applications"));
            }
        }

        foreach (string directory in searchDirs)
        {
            string candidate = Path.Combine(directory, desktopId + ".desktop");
            try
            {
                if (File.Exists(candidate) && !Directory.Exists(candidate))
                    return candidate;
            }
            catch { }
        }

        return null;
    }

    private static async Task<bool> TryLaunchDesktopToolAsync(
        string tool,
        IReadOnlyList<string> args,
        ITetherLogger logger)
    {
        using var process = Process.Start(PlatformDetection.CreateSessionProcessInfo(tool, args));
        if (process == null) return false;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
            logger.Warning($"LinuxApplicationManager: '{tool}' timed out while launching a desktop entry.");
            return false;
        }

        return process.ExitCode == 0;
    }

    public static async Task<bool> LaunchAppAsync(string appNameOrExec, ITetherLogger logger)
    {
        if (!IsValidDesktopEntryId(appNameOrExec))
        {
            logger.Warning("LinuxApplicationManager: rejected application launch without a valid desktop-entry ID.");
            return false;
        }

        string desktopId = appNameOrExec.Trim();
        if (desktopId.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase))
            desktopId = desktopId[..^8];

        try
        {
            // gtk-launch resolves the desktop-entry ID without interpreting client-provided
            // executable paths or arguments.
            try
            {
                if (await TryLaunchDesktopToolAsync("gtk-launch", new[] { desktopId }, logger))
                    return true;
            }
            catch (FileNotFoundException) { }
            catch (System.ComponentModel.Win32Exception) { }

            // KDE/minimal desktops may not ship gtk-launch. Fall back to gio launch, but only
            // with an exact desktop file found in trusted system or active-user application dirs.
            string? desktopFile = ResolveDesktopEntryFile(desktopId);
            if (desktopFile == null) return false;
            return await TryLaunchDesktopToolAsync("gio", new[] { "launch", desktopFile }, logger);
        }
        catch (Exception ex)
        {
            logger.Warning($"LinuxApplicationManager: desktop-entry launch '{desktopId}' failed: {ex.Message}");
            return false;
        }
    }

    private static bool WindowExists(string id, ITetherLogger logger)
    {
        if (!TryParseWindowId(id, out long targetHwnd)) return false;
        var windows = GetRunningWindows(logger);
        return windows.Any(w => w.Hwnd == targetHwnd);
    }

    private static bool TryParseWindowId(string id, out long hwnd)
    {
        hwnd = 0;
        if (string.IsNullOrWhiteSpace(id)) return false;
        string trimmed = id.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hwnd) && hwnd > 0;
        return long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out hwnd) && hwnd > 0;
    }

    private static async Task<bool> RunWmctrlActionAsync(string[] args, ITetherLogger logger)
    {
        var psi = PlatformDetection.CreateSessionProcessInfo("wmctrl", args);
        using var p = Process.Start(psi);
        if (p == null) return false;

        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await p.WaitForExitAsync(timeout.Token);
            return p.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            try { await p.WaitForExitAsync(System.Threading.CancellationToken.None); } catch { }
            logger.Warning("LinuxApplicationManager: wmctrl action timed out.");
            return false;
        }
    }

    public static async Task<bool> ActivateWindowAsync(string windowIdOrPid, ITetherLogger logger)
    {
        if (string.IsNullOrWhiteSpace(windowIdOrPid)) return false;

        try
        {
            string id = windowIdOrPid.Trim();
            if (!WindowIdPattern.IsMatch(id) || !WindowExists(id, logger)) return false;
            return await RunWmctrlActionAsync(new[] { "-i", "-a", id }, logger);
        }
        catch (Exception ex)
        {
            logger.Debug($"LinuxApplicationManager: ActivateWindowAsync '{windowIdOrPid}' error: {ex.Message}");
        }

        return false;
    }

    public static async Task<bool> CloseWindowAsync(string windowId, ITetherLogger logger)
    {
        if (string.IsNullOrWhiteSpace(windowId)) return false;

        try
        {
            string id = windowId.Trim();
            if (!WindowIdPattern.IsMatch(id) || !WindowExists(id, logger)) return false;

            // Ask the window manager to close the window. Never kill an arbitrary pid:
            // the value is a window id from the enumeration, not a process id.
            return await RunWmctrlActionAsync(new[] { "-i", "-c", id }, logger);
        }
        catch (Exception ex)
        {
            logger.Debug($"LinuxApplicationManager: CloseWindowAsync '{windowId}' error: {ex.Message}");
        }

        return false;
    }

    public static async Task<bool> SetWindowStateAsync(string windowId, string state, ITetherLogger logger)
    {
        if (string.IsNullOrWhiteSpace(windowId) || string.IsNullOrWhiteSpace(state)) return false;
        string id = windowId.Trim();
        if (!WindowIdPattern.IsMatch(id) || !WindowExists(id, logger)) return false;

        string normalized = state.Trim().ToLowerInvariant();
        if (normalized is "snap_left" or "left") normalized = "left";
        else if (normalized is "snap_right" or "right") normalized = "right";

        string[] args;
        switch (normalized)
        {
            case "left":
            case "right":
                var (desktopW, desktopH) = new LinuxDesktopManager(logger).GetDesktopGeometry();
                if (desktopW <= 0 || desktopH <= 0) return false;
                int x = normalized == "left" ? 0 : desktopW / 2;
                args = new[] { "-i", "-r", id, "-e", $"0,{x},0,{desktopW / 2},{desktopH}" };
                break;
            case "maximize":
                args = new[] { "-i", "-r", id, "-b", "add,maximized_vert,maximized_horz" };
                break;
            case "minimize":
                args = new[] { "-i", "-r", id, "-b", "add,hidden" };
                break;
            case "restore":
                args = new[] { "-i", "-r", id, "-b", "remove,maximized_vert,maximized_horz" };
                break;
            default:
                return false;
        }

        try
        {
            return await RunWmctrlActionAsync(args, logger);
        }
        catch (Exception ex)
        {
            logger.Debug($"LinuxApplicationManager: SetWindowStateAsync '{windowId}' error: {ex.Message}");
        }
        return false;
    }
}
