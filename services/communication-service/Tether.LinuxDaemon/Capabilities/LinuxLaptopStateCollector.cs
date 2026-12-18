using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Protocol;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Capabilities;

public static class LinuxLaptopStateCollector
{
    private static readonly object _wallpaperLock = new();
    private static string? _cachedWallpaperPath;
    private static DateTime _cachedWallpaperMtime;
    private static string? _cachedWallpaperB64;
    private static string? _cachedWallpaperHash;

    public static (int batteryLevel, bool isCharging) GetBatteryInfo(ITetherLogger? logger = null)
    {
        int batteryLevel = -1;
        bool isCharging = false;
        bool batteryExplicitlyNotCharging = false;

        try
        {
            if (Directory.Exists("/sys/class/power_supply"))
            {
                var dirs = Directory.GetDirectories("/sys/class/power_supply");

                foreach (var dir in dirs)
                {
                    string name = Path.GetFileName(dir);
                    if (name.StartsWith("BAT", StringComparison.OrdinalIgnoreCase))
                    {
                        string capFile = Path.Combine(dir, "capacity");
                        if (File.Exists(capFile))
                        {
                            string capStr = File.ReadAllText(capFile).Trim();
                            if (int.TryParse(capStr, out int cap))
                            {
                                batteryLevel = Math.Clamp(cap, 0, 100);
                            }
                        }

                        string statFile = Path.Combine(dir, "status");
                        if (File.Exists(statFile))
                        {
                            string status = File.ReadAllText(statFile).Trim();
                            if (status.Equals("Charging", StringComparison.OrdinalIgnoreCase) ||
                                status.Equals("Full", StringComparison.OrdinalIgnoreCase))
                            {
                                isCharging = true;
                            }
                            else if (status.Equals("Discharging", StringComparison.OrdinalIgnoreCase) ||
                                     status.Equals("Not charging", StringComparison.OrdinalIgnoreCase))
                            {
                                batteryExplicitlyNotCharging = true;
                            }
                        }
                        break;
                    }
                }

                if (!isCharging && !batteryExplicitlyNotCharging)
                {
                    foreach (var dir in dirs)
                    {
                        string name = Path.GetFileName(dir);
                        if (name.StartsWith("AC", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("ADP", StringComparison.OrdinalIgnoreCase))
                        {
                            string onlineFile = Path.Combine(dir, "online");
                            if (File.Exists(onlineFile) && File.ReadAllText(onlineFile).Trim() == "1")
                            {
                                isCharging = true;
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger?.Debug($"LinuxLaptopStateCollector: Battery probe failed: {ex.Message}");
        }

        return (batteryLevel, isCharging);
    }

    public static string GetLockState(ITetherLogger? logger = null)
    {
        try
        {
            var session = PlatformDetection.GetActiveSessionInfo();
            if (session.SessionId == 0) return "UNKNOWN";
            string? output = RunBoundedCapture(
                "loginctl",
                new[] { "show-session", session.SessionId.ToString(CultureInfo.InvariantCulture), "-p", "LockedHint", "--value" },
                TimeSpan.FromSeconds(2), 4096);
            if (output != null)
            {
                string trimmed = output.Trim();
                if (trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase)) return "LOCKED";
                if (trimmed.Equals("no", StringComparison.OrdinalIgnoreCase)) return "UNLOCKED";
            }
        }
        catch (Exception ex)
        {
            logger?.Debug($"LinuxLaptopStateCollector: Lock state check failed: {ex.Message}");
        }
        return "UNKNOWN";
    }

    private static bool IsSupportedImageFile(string path) =>
        path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);

    public static string? DetectWallpaperPath(ITetherLogger? logger = null)
    {
        var session = PlatformDetection.GetActiveSessionInfo();

        if (!string.IsNullOrEmpty(session.UserName) && PlatformDetection.IsSafeNonRootDesktopSession(session))
        {
            try
            {
                foreach (string key in new[] { "picture-uri-dark", "picture-uri" })
                {
                    var psi = PlatformDetection.CreateSessionProcessInfo(
                        "gsettings",
                        new[] { "get", "org.gnome.desktop.background", key },
                        session,
                        redirectOutput: true);
                    string? outStr = RunProcessCapture(psi, TimeSpan.FromSeconds(2), 8192)?.Trim();
                    if (string.IsNullOrEmpty(outStr)) continue;
                    outStr = outStr.Trim('\'', '"');
                    if (outStr.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                        outStr = Uri.UnescapeDataString(outStr.Substring(7));
                    if (!IsSupportedImageFile(outStr)) continue;
                    if (SessionFileReader.TryNormalizeSafePath(outStr, out string safePath) && File.Exists(safePath))
                        return safePath;
                }
            }
            catch { }
        }

        try
        {
            string? home = !string.IsNullOrEmpty(session.UserName)
                ? PlatformDetection.GetUserHomeDirectory(session.UserName)
                : null;
            if (!string.IsNullOrEmpty(home))
            {
                string plasmaConfig = Path.Combine(home, ".config/plasma-org.kde.plasma.desktop-appletsrc");
                if (SessionFileReader.TryNormalizeSafePath(plasmaConfig, out string safeConfig) && File.Exists(safeConfig))
                {
                    foreach (var line in File.ReadLines(safeConfig))
                    {
                        if (line.TrimStart().StartsWith("Image=", StringComparison.OrdinalIgnoreCase))
                        {
                            string path = line.Substring(line.IndexOf('=') + 1).Trim();
                            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                                path = Uri.UnescapeDataString(path.Substring(7));
                            if (!IsSupportedImageFile(path)) continue;
                            if (SessionFileReader.TryNormalizeSafePath(path, out string safePath) && File.Exists(safePath))
                                return safePath;
                        }
                    }
                }
            }
        }
        catch { }

        string[] searchDirs = { "/usr/share/backgrounds/gnome", "/usr/share/backgrounds", "/usr/share/wallpapers" };
        foreach (var sDir in searchDirs)
        {
            if (Directory.Exists(sDir))
            {
                var files = Directory.GetFiles(sDir);
                var validFile = files.FirstOrDefault(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                                          f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                                          f.EndsWith(".webp", StringComparison.OrdinalIgnoreCase));
                if (validFile != null && SessionFileReader.TryNormalizeSafePath(validFile, out string safePath))
                    return safePath;
            }
        }

        return null;
    }

    public static (string? b64, string? hash) GetWallpaperThumbnail(ITetherLogger? logger = null)
    {
        lock (_wallpaperLock)
        {
            try
            {
                string? wallpaperPath = DetectWallpaperPath(logger);
                if (string.IsNullOrEmpty(wallpaperPath) || !File.Exists(wallpaperPath))
                {
                    _cachedWallpaperPath = null;
                    _cachedWallpaperB64 = null;
                    _cachedWallpaperHash = null;
                    return (null, null);
                }

                var fileInfo = new FileInfo(wallpaperPath);
                if (_cachedWallpaperPath == wallpaperPath &&
                    _cachedWallpaperMtime == fileInfo.LastWriteTimeUtc &&
                    !string.IsNullOrEmpty(_cachedWallpaperB64))
                {
                    return (_cachedWallpaperB64, _cachedWallpaperHash);
                }

                var session = PlatformDetection.GetActiveSessionInfo();
                byte[]? source = SessionFileReader.ReadBoundedAsync(
                    wallpaperPath, 16 * 1024 * 1024, session, logger, requireImageMagic: true).GetAwaiter().GetResult();
                if (source == null) return (null, null);

                byte[]? thumbBytes = source.Length <= 800_000
                    ? source
                    : ConvertWallpaperViaStdinAsync(source, session, logger).GetAwaiter().GetResult();

                if (thumbBytes != null && thumbBytes.Length > 0 && SessionFileReader.HasImageMagic(thumbBytes))
                {
                    string b64 = Convert.ToBase64String(thumbBytes);
                    string hash = Convert.ToHexString(SHA256.HashData(thumbBytes));
                    _cachedWallpaperPath = wallpaperPath;
                    _cachedWallpaperMtime = fileInfo.LastWriteTimeUtc;
                    _cachedWallpaperB64 = b64;
                    _cachedWallpaperHash = hash;
                    return (b64, hash);
                }
            }
            catch (Exception ex)
            {
                logger?.Debug($"LinuxLaptopStateCollector: Wallpaper extraction failed: {ex.Message}");
            }

            return (null, null);
        }
    }

    private static async Task<byte[]?> ConvertWallpaperViaStdinAsync(byte[] source, LinuxSessionInfo session, ITetherLogger? logger)
    {
        string inputPrefix = source.Length >= 8 && source[0] == 0x89 && source[1] == 0x50 ? "png:-"
            : source.Length >= 3 && source[0] == 0xFF && source[1] == 0xD8 ? "jpeg:-"
            : source.Length >= 12 && source[8] == 'W' && source[9] == 'E' ? "webp:-"
            : "";
        if (inputPrefix.Length == 0) return null;

        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo(
                "magick",
                new[] { inputPrefix, "-resize", "640x400>", "jpeg:-" },
                session,
                redirectOutput: true);
            psi.RedirectStandardInput = true;
            using var process = Process.Start(psi);
            if (process == null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var writeTask = Task.Run(async () =>
            {
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(source, cts.Token);
                    process.StandardInput.Close();
                }
                catch { }
            });
            using var ms = new MemoryStream();
            var stdout = process.StandardOutput.BaseStream;
            byte[] buffer = new byte[8192];
            try
            {
                while (true)
                {
                    int read = await stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token);
                    if (read == 0) break;
                    if (ms.Length + read > 2_000_000) return null;
                    ms.Write(buffer, 0, read);
                }
                await process.WaitForExitAsync(cts.Token);
            }
            catch
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            finally
            {
                try { await writeTask; } catch { }
            }
            if (process.ExitCode != 0) return null;
            byte[] result = ms.ToArray();
            return SessionFileReader.HasImageMagic(result) ? result : null;
        }
        catch (Exception ex)
        {
            logger?.Debug($"LinuxLaptopStateCollector: Wallpaper conversion rejected: {ex.Message}");
            return null;
        }
    }

    private static string? RunProcessCapture(ProcessStartInfo psi, TimeSpan timeout, int maxBytes)
    {
        using var process = Process.Start(psi);
        if (process == null) return null;
        using var cts = new CancellationTokenSource(timeout);
        using var ms = new MemoryStream();
        var stdout = process.StandardOutput.BaseStream;
        byte[] buffer = new byte[2048];
        try
        {
            while (true)
            {
                int read = stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).AsTask().GetAwaiter().GetResult();
                if (read == 0) break;
                if (ms.Length + read > maxBytes) return null;
                ms.Write(buffer, 0, read);
            }
            process.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return null;
        }
        return process.ExitCode == 0 ? Encoding.UTF8.GetString(ms.ToArray()) : null;
    }

    private static string? RunBoundedCapture(string tool, IReadOnlyList<string> args, TimeSpan timeout, int maxBytes)
    {
        var psi = new ProcessStartInfo
        {
            FileName = tool,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        psi.Environment["LC_ALL"] = "C";
        return RunProcessCapture(psi, timeout, maxBytes);
    }

    public static LaptopStateFrame GetLaptopState(ITetherLogger logger)
    {
        var (bat, charging) = GetBatteryInfo(logger);
        string lockState = GetLockState(logger);
        var (wpB64, wpHash) = GetWallpaperThumbnail(logger);
        int vol = LinuxHardwareExecutor.GetSystemVolumeLevel(logger);
        bool isMuted = LinuxHardwareExecutor.GetSystemMute(logger) ?? false;
        int bri = LinuxHardwareExecutor.GetBrightnessLevel(logger);

        return new LaptopStateFrame
        {
            Type = "LAPTOP_STATE",
            BatteryLevel = bat,
            BatteryPercent = bat,
            IsCharging = charging,
            LockState = lockState,
            WallpaperB64 = wpB64,
            WallpaperHash = wpHash,
            VolumeLevel = vol,
            IsMuted = isMuted,
            BrightnessLevel = bri,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }
}
