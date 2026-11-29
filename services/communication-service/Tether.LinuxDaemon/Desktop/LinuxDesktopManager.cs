using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Desktop;

public sealed record DesktopWindowInfo
{
    [JsonPropertyName("hwnd")] public long Hwnd { get; init; }
    [JsonPropertyName("id")] public long Id => Hwnd;
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonPropertyName("processName")] public string ProcessName { get; init; } = "";
    [JsonPropertyName("processId")] public int ProcessId { get; init; }
    [JsonPropertyName("x")] public int X { get; init; } = 0;
    [JsonPropertyName("y")] public int Y { get; init; } = 0;
    [JsonPropertyName("width")] public int Width { get; init; } = 0;
    [JsonPropertyName("height")] public int Height { get; init; } = 0;
    [JsonPropertyName("iconB64")] public string? IconB64 { get; init; }
}

public sealed class LinuxDesktopManager
{
    private readonly ITetherLogger _logger;

    public LinuxDesktopManager(ITetherLogger logger)
    {
        _logger = logger;
    }

    /// <summary>Returns the X11 desktop size, or (0,0) when it cannot be determined.</summary>
    public (int Width, int Height) GetDesktopGeometry()
    {
        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo("wmctrl", new[] { "-d" }, redirectOutput: true);
            using var p = Process.Start(psi);
            if (p != null)
            {
                var outputTask = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                bool exited = p.WaitForExit(1000);
                if (!exited)
                {
                    try { p.Kill(true); } catch { }
                    try { p.WaitForExit(500); } catch { }
                    _logger.Warning("LinuxDesktopManager: wmctrl -d timed out.");
                    return (0, 0);
                }
                string output = outputTask.GetAwaiter().GetResult();
                if (p.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                {
                    // Look for: DG: 1920x1080
                    var match = Regex.Match(output, @"DG:\s*(\d+)x(\d+)");
                    if (match.Success &&
                        int.TryParse(match.Groups[1].Value, out int w) &&
                        int.TryParse(match.Groups[2].Value, out int h))
                    {
                        return (Math.Max(1, w), Math.Max(1, h));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxDesktopManager: desktop geometry query failed: {ex.Message}");
        }

        return (0, 0);
    }

    public IReadOnlyList<DesktopWindowInfo> GetDesktopWindows()
    {
        var (desktopW, desktopH) = GetDesktopGeometry();
        var windows = new List<DesktopWindowInfo>
        {
            new()
            {
                Hwnd = 0L,
                Title = "Entire Screen / Desktop",
                ProcessName = "desktop",
                ProcessId = 0,
                X = 0,
                Y = 0,
                Width = desktopW,
                Height = desktopH
            }
        };

        // Query real X11 / XWayland windows via wmctrl, as the desktop user.
        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo("wmctrl", new[] { "-l", "-p", "-G" }, redirectOutput: true);
            using var p = Process.Start(psi);
            if (p != null)
            {
                var outputTask = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                bool exited = p.WaitForExit(1000);
                if (!exited)
                {
                    try { p.Kill(true); } catch { }
                    try { p.WaitForExit(500); } catch { }
                    _logger.Warning("LinuxDesktopManager: wmctrl -l timed out.");
                    return windows;
                }
                string output = outputTask.GetAwaiter().GetResult();
                if (p.ExitCode != 0)
                {
                    _logger.Info($"LinuxDesktopManager: window enumeration unavailable (wmctrl exit {p.ExitCode}).");
                    return windows;
                }
                if (!string.IsNullOrWhiteSpace(output))
                {
                    var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in lines)
                    {
                        var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 8)
                        {
                            long hwnd = 0;
                            try { hwnd = Convert.ToInt64(parts[0], 16); } catch { }
                            int pid = 0;
                            int.TryParse(parts[2], out pid);
                            int x = 0, y = 0, w = 0, h = 0;
                            int.TryParse(parts[3], out x);
                            int.TryParse(parts[4], out y);
                            int.TryParse(parts[5], out w);
                            int.TryParse(parts[6], out h);
                            string title = parts.Length > 8 ? string.Join(" ", parts.Skip(8)).Trim() : parts[7];

                            if (hwnd != 0 && !string.IsNullOrEmpty(title) && w > 0 && h > 0)
                            {
                                string procName = "window";
                                try
                                {
                                    if (pid > 0)
                                    {
                                        using var proc = Process.GetProcessById(pid);
                                        procName = proc.ProcessName;
                                    }
                                }
                                catch { }

                                windows.Add(new DesktopWindowInfo
                                {
                                    Hwnd = hwnd,
                                    Title = title,
                                    ProcessName = procName,
                                    ProcessId = pid,
                                    X = Math.Max(0, x),
                                    Y = Math.Max(0, y),
                                    Width = w,
                                    Height = h
                                });
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxDesktopManager: window enumeration failed: {ex.Message}");
        }

        return windows;
    }

    public async Task<byte[]> CaptureScreenshotAsync(int quality, long windowId, CancellationToken ct)
    {
        int q = Math.Clamp(quality, 10, 100);
        return await CaptureJpegFrameAsync(q, windowId, ct);
    }

    public async Task StreamDesktopAsync(
        int fps,
        int quality,
        long windowId,
        Func<byte[], CancellationToken, Task> onFrameAsync,
        CancellationToken ct)
    {
        int targetFps = Math.Clamp(fps, 1, 30);
        // Screenshot-based Wayland backends spawn a compositor tool per frame. Keep
        // the capture cadence bounded so remote sharing cannot starve the desktop.
        if (PlatformDetection.GetActiveSessionInfo().DisplayServer == DisplayServer.Wayland)
            targetFps = Math.Min(targetFps, 5);
        int targetQual = Math.Clamp(quality, 10, 95);
        int intervalMs = Math.Max(33, 1000 / targetFps);

        _logger.Info($"LinuxDesktopManager: Starting desktop MJPEG stream ({targetFps} FPS, Quality {targetQual}, Target Window={windowId}).");

        try
        {
            int consecutiveFailures = 0;
            while (!ct.IsCancellationRequested)
            {
                var stopwatch = Stopwatch.StartNew();
                byte[] frame = await CaptureJpegFrameAsync(targetQual, windowId, ct);

                if (frame.Length > 0)
                {
                    consecutiveFailures = 0;
                    await onFrameAsync(frame, ct);
                }
                else
                {
                    consecutiveFailures++;
                    if (consecutiveFailures >= 10)
                    {
                        _logger.Warning("LinuxDesktopManager: Desktop capture unavailable or continuously failing. Stream ended.");
                        break;
                    }
                    await Task.Delay(500, ct);
                    continue;
                }

                stopwatch.Stop();
                int remaining = intervalMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining > 0)
                {
                    await Task.Delay(remaining, ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal stream termination
        }
        finally
        {
            _logger.Info("LinuxDesktopManager: Desktop MJPEG stream session terminated.");
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();

    [DllImport("libc", SetLastError = true, EntryPoint = "chown")]
    private static extern int Chown(string pathname, uint owner, uint group);

    /// <summary>
    /// Only distro-owned, non-symlinked, non-group/other-writable ffmpeg binaries are executed.
    /// /usr/local and /snap are deliberately excluded because a non-root user can write there.
    /// </summary>
    private static string? ResolveTrustedFfmpeg()
    {
        foreach (var path in new[] { "/usr/bin/ffmpeg", "/bin/ffmpeg" })
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                if (info.LinkTarget != null) continue;
                var mode = info.UnixFileMode;
                if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0) continue;
                return path;
            }
            catch { }
        }
        return null;
    }

    private static bool IsTrustedSystemBinary(string path)
    {
        try
        {
            if (!path.StartsWith("/usr/bin/", StringComparison.Ordinal) &&
                !path.StartsWith("/bin/", StringComparison.Ordinal))
                return false;

            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget != null) return false;
            return (info.UnixFileMode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
        }
        catch { return false; }
    }

    private static string CreateSessionTempFile(uint sessionUid, string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"tether-wayland-{Guid.NewGuid():N}{extension}");
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            if (PlatformDetection.IsRoot && Chown(path, sessionUid, uint.MaxValue) != 0)
                throw new IOException("Could not assign the capture file to the active desktop user.");
            return path;
        }
        catch
        {
            try { File.Delete(path); } catch { }
            throw;
        }
    }

    private static async Task<bool> RunSessionToolAsync(
        string tool,
        IReadOnlyList<string> args,
        LinuxSessionInfo session,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var process = Process.Start(PlatformDetection.CreateSessionProcessInfo(tool, args, session, redirectOutput: true));
        if (process == null) return false;

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
            try { await Task.WhenAll(stdoutTask, stderrTask); } catch { }
            ct.ThrowIfCancellationRequested();
            return false;
        }

        await Task.WhenAll(stdoutTask, stderrTask);
        return process.ExitCode == 0;
    }

    private static async Task<byte[]?> ReadSessionFileAsync(
        string path,
        LinuxSessionInfo session,
        int maximumBytes,
        CancellationToken ct)
    {
        string cat = IsTrustedSystemBinary("/usr/bin/cat") ? "/usr/bin/cat" :
            IsTrustedSystemBinary("/bin/cat") ? "/bin/cat" : "";
        if (string.IsNullOrEmpty(cat)) return null;

        using var process = Process.Start(
            PlatformDetection.CreateSessionProcessInfo(cat, new[] { path }, session, redirectOutput: true));
        if (process == null) return null;

        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        using var output = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];

        try
        {
            while (true)
            {
                int read = await process.StandardOutput.BaseStream.ReadAsync(
                    buffer.AsMemory(0, buffer.Length), timeoutCts.Token);
                if (read == 0) break;
                if (output.Length + read > maximumBytes)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
                    try { await stderrTask; } catch { }
                    return null;
                }
                await output.WriteAsync(buffer.AsMemory(0, read), timeoutCts.Token);
            }

            await process.WaitForExitAsync(timeoutCts.Token);
            await stderrTask;
            return process.ExitCode == 0 ? output.ToArray() : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
            try { await stderrTask; } catch { }
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>
    /// Capture through the active desktop user's compositor-facing tool. This avoids
    /// XWayland-only frames and never attempts privileged KMS/root framebuffer capture.
    /// The paired phone's explicit remote-desktop action initiates this operation.
    /// </summary>
    private async Task<byte[]> CaptureWaylandJpegFrameAsync(
        LinuxSessionInfo session,
        string ffmpeg,
        int quality,
        long windowId,
        CancellationToken ct)
    {
        if (windowId > 0)
        {
            _logger.Warning("LinuxDesktopManager: Per-window capture is unavailable on Wayland; request the full desktop.");
            return Array.Empty<byte>();
        }

        if (!PlatformDetection.IsSafeNonRootDesktopSession(session) ||
            (!PlatformDetection.IsRoot &&
             (geteuid() != session.Uid ||
              !string.Equals(session.UserName, Environment.UserName, StringComparison.Ordinal))))
        {
            _logger.Warning("LinuxDesktopManager: Refusing Wayland capture without a verified active session owned by the daemon's user context.");
            return Array.Empty<byte>();
        }

        string? pngPath = null;
        string? jpgPath = null;
        try
        {
            pngPath = CreateSessionTempFile(session.Uid, ".png");
            jpgPath = CreateSessionTempFile(session.Uid, ".jpg");

            string initialPngPath = pngPath;
            var candidates = session.DesktopEnvironment switch
            {
                DesktopEnvironment.Gnome => new[]
                {
                    ("/usr/bin/gnome-screenshot", new[] { "--file", pngPath }),
                    ("/bin/gnome-screenshot", new[] { "--file", pngPath }),
                    ("/usr/bin/spectacle", new[] { "--background", "--nonotify", "--output", pngPath }),
                    ("/usr/bin/grim", new[] { pngPath })
                },
                DesktopEnvironment.Kde => new[]
                {
                    ("/usr/bin/spectacle", new[] { "--background", "--nonotify", "--output", pngPath }),
                    ("/bin/spectacle", new[] { "--background", "--nonotify", "--output", pngPath }),
                    ("/usr/bin/gnome-screenshot", new[] { "--file", pngPath }),
                    ("/usr/bin/grim", new[] { pngPath })
                },
                _ => new[]
                {
                    ("/usr/bin/grim", new[] { pngPath }),
                    ("/bin/grim", new[] { pngPath }),
                    ("/usr/bin/gnome-screenshot", new[] { "--file", pngPath }),
                    ("/usr/bin/spectacle", new[] { "--background", "--nonotify", "--output", pngPath })
                }
            };

            bool captured = false;
            foreach (var candidate in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsTrustedSystemBinary(candidate.Item1)) continue;
                try
                {
                    if (File.Exists(pngPath)) File.Delete(pngPath);
                    pngPath = CreateSessionTempFile(session.Uid, ".png");
                    string[] candidateArgs = candidate.Item2
                        .Select(arg => string.Equals(arg, initialPngPath, StringComparison.Ordinal) ? pngPath : arg)
                        .ToArray();
                    if (await RunSessionToolAsync(candidate.Item1, candidateArgs, session, TimeSpan.FromSeconds(5), ct) &&
                        File.Exists(pngPath) && new FileInfo(pngPath).Length is > 8 and <= 32 * 1024 * 1024)
                    {
                        captured = true;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Debug($"LinuxDesktopManager: Wayland capture tool '{candidate.Item1}' unavailable: {ex.Message}");
                }
            }

            if (!captured)
            {
                _logger.Warning($"LinuxDesktopManager: No supported Wayland capture utility succeeded for {session.DesktopEnvironment}.");
                return Array.Empty<byte>();
            }

            int qscale = Math.Clamp(31 - (quality * 30 / 100), 2, 31);
            string[] ffmpegArgs =
            {
                "-hide_banner", "-loglevel", "error",
                "-i", pngPath,
                "-frames:v", "1",
                "-q:v", qscale.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-y", jpgPath
            };

            if (!await RunSessionToolAsync(ffmpeg, ffmpegArgs, session, TimeSpan.FromSeconds(8), ct))
                return Array.Empty<byte>();

            if (!File.Exists(jpgPath)) return Array.Empty<byte>();
            var jpgInfo = new FileInfo(jpgPath);
            if (jpgInfo.Length is < 4 or > 16 * 1024 * 1024) return Array.Empty<byte>();

            // Read through cat running as the desktop user. Never let the privileged daemon
            // follow a user-replaceable temporary path and read a root-only target.
            byte[]? frame = await ReadSessionFileAsync(jpgPath, session, 16 * 1024 * 1024, ct);
            if (frame == null || frame.Length < 4 || frame[0] != 0xFF || frame[1] != 0xD8 ||
                frame[^2] != 0xFF || frame[^1] != 0xD9)
                return Array.Empty<byte>();

            return frame;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxDesktopManager: Wayland capture failed: {ex.Message}");
            return Array.Empty<byte>();
        }
        finally
        {
            if (pngPath != null) { try { File.Delete(pngPath); } catch { } }
            if (jpgPath != null) { try { File.Delete(jpgPath); } catch { } }
        }
    }

    public async Task<byte[]> CaptureJpegFrameAsync(int quality, long windowId, CancellationToken ct)
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        string display = session.DisplayName ?? "";

        string? ffmpeg = ResolveTrustedFfmpeg();
        if (ffmpeg == null)
        {
            _logger.Warning("LinuxDesktopManager: ffmpeg is not installed; screen capture unavailable.");
            return Array.Empty<byte>();
        }

        if (session.DisplayServer == DisplayServer.Wayland)
            return await CaptureWaylandJpegFrameAsync(session, ffmpeg, quality, windowId, ct);

        try
        {
            string tmpFile = Path.Combine(Path.GetTempPath(), $"tether_cap_{Guid.NewGuid():N}.jpg");
            int qscale = Math.Clamp(31 - (quality * 30 / 100), 2, 31); // ffmpeg mjpeg q:v 2 (best) to 31 (lowest)

            var args = new List<string>();

            // X11 Screen or Window Capture
            if (session.DisplayServer == DisplayServer.X11)
            {
                if (string.IsNullOrWhiteSpace(display))
                {
                    _logger.Warning("LinuxDesktopManager: X11/XWayland capture has no DISPLAY value in the active session; refusing to guess :0.");
                    return Array.Empty<byte>();
                }
                args.Add("-f");
                args.Add("x11grab");

                int frameW = 0, frameH = 0;
                string input;
                var targetWin = windowId > 0
                    ? GetDesktopWindows().FirstOrDefault(w => w.Hwnd == windowId)
                    : null;

                if (targetWin != null)
                {
                    frameW = targetWin.Width;
                    frameH = targetWin.Height;
                    input = $"{display}.0+{targetWin.X},{targetWin.Y}";
                }
                else
                {
                    (frameW, frameH) = GetDesktopGeometry();
                    input = $"{display}.0";
                }

                // Without a reliable size, let x11grab probe the display itself.
                if (frameW > 0 && frameH > 0)
                {
                    args.Add("-video_size");
                    args.Add($"{frameW}x{frameH}");
                }
                args.Add("-i");
                args.Add(input);
            }
            else
            {
                _logger.Warning($"LinuxDesktopManager: unsupported display server '{session.DisplayServer}'.");
                return Array.Empty<byte>();
            }

            args.Add("-frames:v");
            args.Add("1");
            args.Add("-q:v");
            args.Add(qscale.ToString());
            args.Add("-y");
            args.Add(tmpFile);

            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            PlatformDetection.ApplySessionEnvironment(psi, session);

            // The daemon runs as root; ffmpeg only needs the user's X session. Drop privileges so a
            // capture failure can never become a root file-write primitive.
            bool isRoot = OperatingSystem.IsLinux() && geteuid() == 0;
            if (isRoot)
            {
                string? sessionUser = !string.IsNullOrEmpty(session.UserName) && session.UserName != "root" ? session.UserName : null;
                if (sessionUser == null)
                {
                    _logger.Warning("LinuxDesktopManager: Refusing screen capture as root without an active non-root session user.");
                    return Array.Empty<byte>();
                }
                var runPsi = new ProcessStartInfo
                {
                    FileName = "/usr/sbin/runuser",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                if (!File.Exists(runPsi.FileName)) runPsi.FileName = "/sbin/runuser";
                foreach (System.Collections.DictionaryEntry kv in psi.EnvironmentVariables) runPsi.EnvironmentVariables[(string)kv.Key] = (string?)kv.Value;
                runPsi.ArgumentList.Add("-u");
                runPsi.ArgumentList.Add(sessionUser);
                runPsi.ArgumentList.Add("--");
                runPsi.ArgumentList.Add(ffmpeg);
                foreach (var a in args) runPsi.ArgumentList.Add(a);
                psi = runPsi;
            }
            else
            {
                foreach (var a in args) psi.ArgumentList.Add(a);
            }

            using var p = Process.Start(psi);
            if (p != null)
            {
                // Drain both redirected pipes concurrently so ffmpeg cannot block on a full
                // pipe while the capture timeout is waiting for process exit.
                var stdoutTask = p.StandardOutput.ReadToEndAsync();
                var stderrTask = p.StandardError.ReadToEndAsync();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    await p.WaitForExitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    try { p.Kill(true); } catch { }
                    try { await p.WaitForExitAsync(CancellationToken.None); } catch { }
                    try { await Task.WhenAll(stdoutTask, stderrTask); } catch { }
                    _logger.Warning("LinuxDesktopManager: ffmpeg capture timed out.");
                    try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
                    return Array.Empty<byte>();
                }

                await Task.WhenAll(stdoutTask, stderrTask);
                if (p.ExitCode == 0 && File.Exists(tmpFile))
                {
                    byte[] bytes = await File.ReadAllBytesAsync(tmpFile, ct);
                    try { File.Delete(tmpFile); } catch { }
                    if (bytes.Length > 0)
                    {
                        return bytes;
                    }
                }
            }
            try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxDesktopManager capture error: {ex.Message}");
        }

        // Return empty on failure. Never disguise failure with synthetic output.
        return Array.Empty<byte>();
    }
}
