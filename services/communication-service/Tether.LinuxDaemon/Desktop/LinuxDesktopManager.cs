using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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

        // XWayland admits xrandr queries too and reports the real virtual desktop size.
        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo("xrandr", new[] { "--current" }, redirectOutput: true);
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
                }
                else if (p.ExitCode == 0)
                {
                    string output = outputTask.GetAwaiter().GetResult();
                    var match = Regex.Match(output, @"current\s+(\d+)\s*x\s*(\d+)");
                    if (match.Success &&
                        int.TryParse(match.Groups[1].Value, out int w) &&
                        int.TryParse(match.Groups[2].Value, out int h))
                    {
                        return (Math.Max(1, w), Math.Max(1, h));
                    }
                }
            }
        }
        catch { }

        return (0, 0);
    }

    public IReadOnlyList<DesktopWindowInfo> GetDesktopWindows()
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        var windows = new List<DesktopWindowInfo>();

        // Native Wayland deliberately has no global window enumeration; XWayland's DISPLAY
        // must not make us advertise or enumerate partial/stale windows.
        if (session.DisplayServer != DisplayServer.X11)
        {
            _logger.Info($"LinuxDesktopManager: window enumeration is unsupported on {session.DisplayServer}.");
            return windows;
        }

        // Query real X11 windows via wmctrl, as the desktop user.
        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo("wmctrl", new[] { "-l", "-p", "-G" }, session, redirectOutput: true);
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
                        if (parts.Length >= 9)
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
                            string title = string.Join(" ", parts.Skip(8)).Trim();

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

    /// <summary>
    /// Starts one persistent low-latency H.264 encoder for an X11 desktop session.
    /// Output is Annex-B H.264 and is consumed directly by the authenticated media response.
    /// Wayland is intentionally rejected until a persistent portal/PipeWire capture session
    /// is available; it must never fall back to an unauthorized X11/XWayland capture.
    /// </summary>
    public async Task StreamH264X11Async(
        int fps,
        int bitrateKbps,
        long windowId,
        Stream destination,
        CancellationToken ct)
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        if (session.DisplayServer != DisplayServer.X11)
            throw new PlatformNotSupportedException("Persistent H.264 capture currently requires a native X11 session. Wayland requires the portal/PipeWire capture backend.");
        if (windowId > 0)
            throw new PlatformNotSupportedException("Persistent H.264 per-window capture is not available; select the full X11 desktop.");
        if (!PlatformDetection.IsSafeNonRootDesktopSession(session) ||
            (!PlatformDetection.IsRoot &&
             (geteuid() != session.Uid ||
              !string.Equals(session.UserName, Environment.UserName, StringComparison.Ordinal))))
            throw new UnauthorizedAccessException("Refusing X11 capture without the verified active desktop session identity.");
        if (string.IsNullOrWhiteSpace(session.DisplayName))
            throw new InvalidOperationException("The active X11 session has no DISPLAY value.");

        string? ffmpeg = ResolveTrustedFfmpeg();
        if (ffmpeg == null)
            throw new FileNotFoundException("A trusted system FFmpeg binary was not found. Install the distribution-provided ffmpeg package.");

        var (width, height) = GetDesktopGeometry();
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Could not determine the active X11 desktop geometry.");
        // H.264 4:2:0 requires even dimensions.
        width &= ~1;
        height &= ~1;
        int rate = fps is 30 or 60 or 90 or 120 or 144 or 165 or 240 ? fps : 60;
        int bitrate = Math.Clamp(bitrateKbps, 500, 100_000);

        var args = new[]
        {
            "-hide_banner", "-loglevel", "warning",
            "-f", "x11grab", "-draw_mouse", "1",
            "-framerate", rate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-video_size", $"{width}x{height}",
            "-i", session.DisplayName,
            "-an", "-sn", "-dn",
            "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency",
            "-profile:v", "baseline", "-pix_fmt", "yuv420p", "-x264-params", "aud=1:repeat-headers=1",
            "-b:v", $"{bitrate}k", "-maxrate", $"{bitrate}k",
            "-bufsize", $"{Math.Max(500, bitrate / 2)}k",
            "-g", Math.Max(1, rate).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-keyint_min", Math.Max(1, rate).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-bf", "0", "-flush_packets", "1",
            "-f", "h264", "pipe:1"
        };

        using var process = Process.Start(PlatformDetection.CreateSessionProcessInfo(ffmpeg, args, session, redirectOutput: true))
            ?? throw new InvalidOperationException("Could not start the trusted FFmpeg encoder.");
        using var registration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        var stderrTask = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardError.ReadLineAsync(ct) is { } line)
                    _logger.Debug($"LinuxDesktopManager: FFmpeg: {line}");
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }, CancellationToken.None);

        byte[] buffer = new byte[64 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(), ct);
                if (read == 0) break;
                // Writes are awaited: slow clients apply backpressure to the encoder pipe,
                // never accumulate an unbounded queue of stale video frames.
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                await destination.FlushAsync(ct);
            }
            if (!ct.IsCancellationRequested && process.HasExited && process.ExitCode != 0)
                throw new IOException($"FFmpeg H.264 encoder exited with code {process.ExitCode}.");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
            try { await stderrTask; } catch { }
        }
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
                    // Capture can fail temporarily while a desktop portal is starting,
                    // the user changes sessions, or a compositor is momentarily busy.
                    // Do not close the HTTP stream after a fixed number of misses:
                    // Android interprets EOF as a terminal stream failure while its
                    // separately authenticated input channel remains usable.
                    if (consecutiveFailures == 10 || consecutiveFailures % 60 == 0)
                    {
                        _logger.Warning($"LinuxDesktopManager: No desktop frame captured after {consecutiveFailures} attempts; keeping the stream open and retrying.");
                    }

                    // Bound the retry rate during persistent failures without spinning
                    // or repeatedly spawning capture helpers at the requested frame rate.
                    int retryDelayMs = Math.Min(3000, 500 + (consecutiveFailures / 10) * 250);
                    await Task.Delay(retryDelayMs, ct);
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
            if (!info.Exists) return false;
            string resolved = path;
            if (info.LinkTarget != null)
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target == null || !target.Exists) return false;
                resolved = target.FullName;
                if (!resolved.StartsWith("/usr/bin/", StringComparison.Ordinal) &&
                    !resolved.StartsWith("/bin/", StringComparison.Ordinal))
                    return false;
            }
            var finalInfo = new FileInfo(resolved);
            if (!finalInfo.Exists) return false;
            return (finalInfo.UnixFileMode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
        }
        catch { return false; }
    }

    private static string CreateSessionTempFile(uint sessionUid, string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"tether-wayland-{Guid.NewGuid():N}{extension}");
        try
        {
            if (!OperatingSystem.IsLinux())
                throw new PlatformNotSupportedException("Protected desktop capture files require Linux filesystem permissions.");
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (new FileStream(path, options)) { }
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

    private static string? ResolveTrustedGdbus()
    {
        foreach (var path in new[] { "/usr/bin/gdbus", "/bin/gdbus" })
        {
            if (IsTrustedSystemBinary(path)) return path;
        }
        return null;
    }

    private static string? ResolveTrustedPython()
    {
        foreach (var path in new[] { "/usr/bin/python3", "/bin/python3" })
        {
            if (IsTrustedSystemBinary(path)) return path;
        }
        return null;
    }

    private const string PortalScreenshotScript = """
        import sys, os, shutil, gi
        from gi.repository import Gio, GLib

        out = sys.argv[1]
        bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
        loop = GLib.MainLoop()
        state = {}

        bus_id = bus.get_unique_name().lstrip(':').replace('.', '_')
        token = 'tether_' + os.urandom(8).hex()
        request_path = '/org/freedesktop/portal/desktop/request/' + bus_id + '/' + token

        def on_response(connection, sender, path, interface, signal, params):
            code, results = params.unpack()
            state['code'] = code
            state['uri'] = results.get('uri')
            loop.quit()

        def on_call(connection, result, *args):
            try:
                connection.call_finish(result)
            except Exception as exc:
                state['error'] = str(exc)
                loop.quit()

        bus.signal_subscribe(
            'org.freedesktop.portal.Desktop',
            'org.freedesktop.portal.Request',
            'Response',
            request_path,
            None,
            Gio.DBusSignalFlags.NONE,
            on_response,
        )
        params = GLib.Variant('(sa{sv})', ('', {
            'handle_token': GLib.Variant('s', token),
            'interactive': GLib.Variant('b', False),
        }))
        bus.call(
            'org.freedesktop.portal.Desktop',
            '/org/freedesktop/portal/desktop',
            'org.freedesktop.portal.Screenshot',
            'Screenshot',
            params,
            None,
            Gio.DBusCallFlags.NONE,
            10000,
            None,
            on_call,
        )
        GLib.timeout_add_seconds(9, lambda: (loop.quit(), False)[1])
        loop.run()

        if state.get('code') != 0 or not state.get('uri'):
            sys.exit(1)
        path = GLib.filename_from_uri(state['uri'])[0]
        shutil.copyfile(path, out)
        os.chmod(out, 0o600)
        try:
            os.unlink(path)
        except Exception:
            pass
        """;

    private static long _gnomeShellUnavailableUntilUtcTicks;

    private static async Task<bool> CaptureGnomeShellScreenshotAsync(
        LinuxSessionInfo session,
        string pngPath,
        CancellationToken ct)
    {
        string? gdbus = ResolveTrustedGdbus();
        if (gdbus == null) return false;
        return await RunSessionToolAsync(
            gdbus,
            new[]
            {
                "call", "--session",
                "--dest", "org.gnome.Shell.Screenshot",
                "--object-path", "/org/gnome/Shell/Screenshot",
                "--method", "org.gnome.Shell.Screenshot.Screenshot",
                "false", "false", pngPath
            },
            session,
            TimeSpan.FromSeconds(5),
            ct);
    }

    private static async Task<bool> CapturePortalScreenshotAsync(
        LinuxSessionInfo session,
        string pngPath,
        CancellationToken ct)
    {
        string? python = ResolveTrustedPython();
        if (python == null) return false;
        try
        {
            bool ok = await RunSessionToolAsync(
                python,
                new[] { "-c", PortalScreenshotScript, pngPath },
                session,
                TimeSpan.FromSeconds(10),
                ct);
            return ok && File.Exists(pngPath) && new FileInfo(pngPath).Length is > 8 and <= 32 * 1024 * 1024;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch
        {
            return false;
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

            // GNOME Shell's session D-Bus screenshot API is available on some releases;
            // remember a denial briefly so a stream does not retry it every frame.
            if (session.DesktopEnvironment == DesktopEnvironment.Gnome &&
                DateTime.UtcNow.Ticks >= Interlocked.Read(ref _gnomeShellUnavailableUntilUtcTicks))
            {
                try
                {
                    if (File.Exists(pngPath)) File.WriteAllBytes(pngPath, Array.Empty<byte>());
                    if (await CaptureGnomeShellScreenshotAsync(session, pngPath, ct) &&
                        File.Exists(pngPath) && new FileInfo(pngPath).Length is > 8 and <= 32 * 1024 * 1024)
                    {
                        captured = true;
                    }
                    else if (!ct.IsCancellationRequested)
                    {
                        Interlocked.Exchange(ref _gnomeShellUnavailableUntilUtcTicks,
                            DateTime.UtcNow.AddMinutes(5).Ticks);
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.Exchange(ref _gnomeShellUnavailableUntilUtcTicks,
                        DateTime.UtcNow.AddMinutes(5).Ticks);
                    _logger.Debug($"LinuxDesktopManager: GNOME Shell screenshot unavailable: {ex.Message}");
                }
            }

            // Fall back to the standard xdg-desktop-portal Screenshot API.
            if (!captured)
            {
                try
                {
                    if (File.Exists(pngPath)) File.WriteAllBytes(pngPath, Array.Empty<byte>());
                    if (await CapturePortalScreenshotAsync(session, pngPath, ct) &&
                        File.Exists(pngPath) && new FileInfo(pngPath).Length is > 8 and <= 32 * 1024 * 1024)
                    {
                        captured = true;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Debug($"LinuxDesktopManager: xdg-desktop-portal screenshot unavailable: {ex.Message}");
                }
            }

            foreach (var candidate in candidates)
            {
                if (captured) break;
                ct.ThrowIfCancellationRequested();
                if (!IsTrustedSystemBinary(candidate.Item1)) continue;
                try
                {
                    if (File.Exists(pngPath)) File.WriteAllBytes(pngPath, Array.Empty<byte>());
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
            return Array.Empty<byte>();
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

        string? tmpFile = null;
        try
        {
            // Require one verified active local graphical session. An unprivileged daemon
            // must already run as that same user; a root daemon drops to that user via runuser.
            if (!PlatformDetection.IsSafeNonRootDesktopSession(session) ||
                (!PlatformDetection.IsRoot &&
                 (geteuid() != session.Uid ||
                  !string.Equals(session.UserName, Environment.UserName, StringComparison.Ordinal))))
            {
                _logger.Warning("LinuxDesktopManager: Refusing X11 capture without a verified session identity.");
                return Array.Empty<byte>();
            }

            // Create a private session-owned inode and read it back as that same user.
            // Never perform a privileged path-based read of a desktop-user-writable file.
            tmpFile = CreateSessionTempFile(session.Uid, ".jpg");
            int qscale = Math.Clamp(31 - (quality * 30 / 100), 2, 31);
            var args = new List<string>();

            if (session.DisplayServer == DisplayServer.X11)
            {
                if (string.IsNullOrWhiteSpace(display))
                {
                    _logger.Warning("LinuxDesktopManager: X11 capture has no DISPLAY value; refusing to guess :0.");
                    return Array.Empty<byte>();
                }

                args.Add("-f");
                args.Add("x11grab");

                int frameW = 0, frameH = 0;
                string input;
                var targetWin = windowId > 0
                    ? GetDesktopWindows().FirstOrDefault(w => w.Hwnd == windowId)
                    : null;

                string displayWithScreen = display.Contains('.') ? display : $"{display}.0";
                if (targetWin != null)
                {
                    frameW = targetWin.Width;
                    frameH = targetWin.Height;
                    input = $"{displayWithScreen}+{targetWin.X},{targetWin.Y}";
                }
                else
                {
                    (frameW, frameH) = GetDesktopGeometry();
                    input = displayWithScreen;
                }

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
            args.Add(qscale.ToString(System.Globalization.CultureInfo.InvariantCulture));
            args.Add("-y");
            args.Add(tmpFile);

            if (!await RunSessionToolAsync(ffmpeg, args, session, TimeSpan.FromSeconds(10), ct))
                return Array.Empty<byte>();

            byte[]? bytes = await ReadSessionFileAsync(tmpFile, session, 16 * 1024 * 1024, ct);
            if (bytes == null || bytes.Length < 4 ||
                bytes[0] != 0xFF || bytes[1] != 0xD8 ||
                bytes[^2] != 0xFF || bytes[^1] != 0xD9)
            {
                _logger.Warning("LinuxDesktopManager: X11 capture output was missing, oversized, or not a valid JPEG.");
                return Array.Empty<byte>();
            }

            return bytes;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Array.Empty<byte>();
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxDesktopManager capture error: {ex.Message}");
        }
        finally
        {
            if (tmpFile != null) { try { File.Delete(tmpFile); } catch { } }
        }

        // Return empty on failure. Never disguise failure with synthetic output.
        return Array.Empty<byte>();
    }
}
