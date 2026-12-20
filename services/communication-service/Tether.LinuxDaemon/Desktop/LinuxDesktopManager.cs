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
    private readonly LinuxWaylandScreenCast _waylandScreenCast;

    public LinuxDesktopManager(ITetherLogger logger, string? dataDir = null)
    {
        _logger = logger;
        _waylandScreenCast = new LinuxWaylandScreenCast(logger, dataDir);
    }

    internal static (int Width, int Height) ParseDesktopGeometryOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return (0, 0);

        foreach (string pattern in new[]
        {
            @"DG:\s*(\d+)x(\d+)",
            @"current\s+(\d+)\s*x\s*(\d+)",
            @"dimensions:\s*(\d+)x(\d+)",
            @"^\s*(\d+)\s+(\d+)\s*$",
            @"^(\d+)x(\d+)"
        })
        {
            var match = Regex.Match(output, pattern, RegexOptions.Multiline);
            if (match.Success &&
                int.TryParse(match.Groups[1].Value, out int w) &&
                int.TryParse(match.Groups[2].Value, out int h) &&
                w > 0 && h > 0)
            {
                return (w, h);
            }
        }
        return (0, 0);
    }

    /// <summary>Returns the desktop size, or (0,0) when it cannot be determined.</summary>
    public (int Width, int Height) GetDesktopGeometry()
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        if (session.DisplayServer is DisplayServer.X11 or DisplayServer.Wayland)
        {
            foreach (var (tool, args) in new (string, string[])[]
            {
                ("xrandr", new[] { "--current" }),
                ("wmctrl", new[] { "-d" }),
                ("xdpyinfo", Array.Empty<string>()),
                ("xdotool", new[] { "getdisplaygeometry" })
            })
            {
                try
                {
                    var psi = PlatformDetection.CreateSessionProcessInfo(tool, args, session, redirectOutput: true);
                    using var p = Process.Start(psi);
                    if (p == null) continue;
                    var outputTask = p.StandardOutput.ReadToEndAsync();
                    _ = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(1000))
                    {
                        try { p.Kill(true); } catch { }
                        try { p.WaitForExit(500); } catch { }
                        continue;
                    }
                    string output = outputTask.GetAwaiter().GetResult();
                    if (p.ExitCode == 0)
                    {
                        var geom = ParseDesktopGeometryOutput(output);
                        if (geom.Width > 0 && geom.Height > 0)
                            return geom;
                    }
                }
                catch { }
            }
        }

        // Last-resort DRM mode fallback for Wayland/minimal systems without XWayland tools.
        try
        {
            if (Directory.Exists("/sys/class/drm"))
            {
                foreach (string cardDir in Directory.GetDirectories("/sys/class/drm", "card*-*"))
                {
                    string statusFile = Path.Combine(cardDir, "status");
                    string modesFile = Path.Combine(cardDir, "modes");
                    if (!File.Exists(statusFile) || !File.Exists(modesFile)) continue;
                    string status = File.ReadAllText(statusFile).Trim();
                    if (!string.Equals(status, "connected", StringComparison.OrdinalIgnoreCase)) continue;
                    string firstMode = File.ReadLines(modesFile).FirstOrDefault() ?? "";
                    var geom = ParseDesktopGeometryOutput(firstMode);
                    if (geom.Width > 0 && geom.Height > 0)
                        return geom;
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
    /// Starts a persistent low-latency H.264 stream for either Wayland (via Portal + PipeWire)
    /// or X11 (via FFmpeg x11grab or GStreamer ximagesrc).
    /// </summary>
    public async Task StreamVideoAsync(
        int fps,
        int bitrateKbps,
        long windowId,
        Func<int, int, string, Task>? onStreamReady,
        Stream destination,
        CancellationToken ct)
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        if (windowId > 0)
            throw new PlatformNotSupportedException("Persistent H.264 per-window capture is not available; select the full desktop.");
        if (!PlatformDetection.IsSafeNonRootDesktopSession(session) ||
            (!PlatformDetection.IsRoot &&
             (geteuid() != session.Uid ||
              !string.Equals(session.UserName, Environment.UserName, StringComparison.Ordinal))))
            throw new UnauthorizedAccessException("Refusing desktop capture without the verified active desktop session identity.");

        int rate = fps is 30 or 60 or 90 or 120 or 144 or 165 or 240 ? fps : 60;
        int bitrate = Math.Clamp(bitrateKbps, 500, 100_000);

        if (session.DisplayServer == DisplayServer.Wayland)
        {
            await _waylandScreenCast.StreamPortalAsync(
                session,
                LinuxWaylandScreenCast.StreamCodec.H264,
                rate,
                bitrate,
                async handle =>
                {
                    int w = handle.Width;
                    int h = handle.Height;
                    if (w <= 0 || h <= 0)
                    {
                        (w, h) = GetDesktopGeometry();
                        w &= ~1;
                        h &= ~1;
                    }
                    if (w <= 0 || h <= 0)
                        throw new InvalidOperationException("Could not determine the active Wayland stream geometry.");
                    if (onStreamReady != null)
                        await onStreamReady(w, h, $"pipewire-{handle.EncoderName}");
                },
                destination,
                ct);
            return;
        }

        if (session.DisplayServer != DisplayServer.X11)
            throw new PlatformNotSupportedException($"Persistent H.264 capture is unsupported on display server '{session.DisplayServer}'.");
        if (string.IsNullOrWhiteSpace(session.DisplayName))
            throw new InvalidOperationException("The active X11 session has no DISPLAY value.");

        var (width, height) = GetDesktopGeometry();
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Could not determine the active X11 desktop geometry.");
        width &= ~1;
        height &= ~1;

        string? ffmpeg = ResolveTrustedFfmpeg();
        string? ffmpegEncoder = ffmpeg != null ? ResolveTrustedH264Encoder(ffmpeg) : null;
        if (ffmpeg != null && ffmpegEncoder != null)
        {
            if (onStreamReady != null)
                await onStreamReady(width, height, $"x11grab-{ffmpegEncoder}");
            await StreamH264FfmpegX11Async(session, ffmpeg, ffmpegEncoder, width, height, rate, bitrate, destination, ct);
            return;
        }

        // Fallback to GStreamer ximagesrc when FFmpeg is absent or lacks H.264 encoders (e.g. Fedora ffmpeg-free).
        string? gstLaunch = LinuxWaylandScreenCast.ResolveTrustedGstLaunch();
        string? gstEncoder = gstLaunch != null ? LinuxWaylandScreenCast.ResolveGStreamerH264Encoder() : null;
        if (gstLaunch != null && gstEncoder != null && LinuxWaylandScreenCast.HasGStreamerElement("ximagesrc"))
        {
            if (onStreamReady != null)
                await onStreamReady(width, height, $"gstreamer-{gstEncoder}");
            await StreamH264GStreamerX11Async(session, gstLaunch, gstEncoder, rate, bitrate, destination, ct);
            return;
        }

        if (ffmpeg == null && gstLaunch == null)
            throw new FileNotFoundException("Neither FFmpeg nor GStreamer (gst-launch-1.0) was found in trusted system paths.");
        throw new PlatformNotSupportedException("No H.264 encoder was found (FFmpeg libx264/libopenh264 or GStreamer x264enc/openh264enc).");
    }

    /// <summary>
    /// Starts one persistent low-latency H.264 encoder for an X11 desktop session.
    /// Output is Annex-B H.264 and is consumed directly by the authenticated media response.
    /// </summary>
    public Task StreamH264X11Async(
        int fps,
        int bitrateKbps,
        long windowId,
        Stream destination,
        CancellationToken ct)
        => StreamVideoAsync(fps, bitrateKbps, windowId, null, destination, ct);

    private async Task StreamH264GStreamerX11Async(
        LinuxSessionInfo session,
        string gstLaunch,
        string encoder,
        int rate,
        int bitrate,
        Stream destination,
        CancellationToken ct)
    {
        var argList = new List<string>
        {
            "-q",
            "ximagesrc", "use-damage=0", "show-pointer=true",
            "!", "videoconvert",
            "!", "videorate",
            "!", $"video/x-raw,framerate={rate}/1",
            "!", "video/x-raw,format=I420"
        };

        if (encoder == "x264enc")
        {
            argList.AddRange(new[]
            {
                "!", "x264enc", "tune=zerolatency", "speed-preset=ultrafast",
                $"bitrate={bitrate}", $"key-int-max={rate}", "bframes=0", "aud=true"
            });
        }
        else if (encoder == "openh264enc")
        {
            argList.AddRange(new[]
            {
                "!", "openh264enc", $"bitrate={bitrate * 1000}", $"gop-size={rate}", "rate-control=bitrate"
            });
        }
        else
        {
            argList.AddRange(new[] { "!", encoder, $"bitrate={bitrate}" });
        }

        argList.AddRange(new[]
        {
            "!", "h264parse", "config-interval=-1",
            "!", "video/x-h264,stream-format=byte-stream",
            "!", "fdsink", "fd=1"
        });

        await CopyProcessStdoutAsync(gstLaunch, argList.ToArray(), session, destination, "GStreamer H.264", ct);
    }

    private async Task StreamH264FfmpegX11Async(
        LinuxSessionInfo session,
        string ffmpeg,
        string encoder,
        int width,
        int height,
        int rate,
        int bitrate,
        Stream destination,
        CancellationToken ct)
    {
        var argList = new List<string>
        {
            "-hide_banner", "-loglevel", "warning",
            "-f", "x11grab", "-draw_mouse", "1",
            "-framerate", rate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-video_size", $"{width}x{height}",
            "-i", session.DisplayName!,
            "-an", "-sn", "-dn"
        };

        if (string.Equals(encoder, "h264_vaapi", StringComparison.Ordinal))
        {
            argList.AddRange(new[]
            {
                "-vaapi_device", "/dev/dri/renderD128",
                "-vf", "format=nv12,hwupload",
                "-c:v", "h264_vaapi"
            });
        }
        else
        {
            argList.AddRange(new[] { "-c:v", encoder });
            if (string.Equals(encoder, "libx264", StringComparison.Ordinal))
            {
                argList.AddRange(new[]
                {
                    "-preset", "ultrafast", "-tune", "zerolatency",
                    "-profile:v", "baseline", "-pix_fmt", "yuv420p",
                    "-x264-params", "aud=1:repeat-headers=1"
                });
            }
            else if (string.Equals(encoder, "libopenh264", StringComparison.Ordinal))
            {
                argList.AddRange(new[]
                {
                    "-profile:v", "constrained_baseline", "-pix_fmt", "yuv420p",
                    "-allow_skip_frames", "0"
                });
            }
            else
            {
                argList.AddRange(new[] { "-pix_fmt", "yuv420p" });
            }
        }

        argList.AddRange(new[]
        {
            "-b:v", $"{bitrate}k", "-maxrate", $"{bitrate}k",
            "-bufsize", $"{Math.Max(500, bitrate / 2)}k",
            "-g", Math.Max(1, rate).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-keyint_min", Math.Max(1, rate).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-bf", "0", "-flush_packets", "1",
            "-f", "h264", "pipe:1"
        });

        await CopyProcessStdoutAsync(ffmpeg, argList.ToArray(), session, destination, "FFmpeg H.264", ct);
    }

    private async Task CopyProcessStdoutAsync(
        string binary,
        string[] args,
        LinuxSessionInfo session,
        Stream destination,
        string label,
        CancellationToken ct)
    {
        using var process = Process.Start(PlatformDetection.CreateSessionProcessInfo(binary, args, session, redirectOutput: true))
            ?? throw new InvalidOperationException($"Could not start {label} process.");
        using var registration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        var stderrTask = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
                    _logger.Debug($"LinuxDesktopManager: {label}: {line}");
            }
            catch { }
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
                throw new IOException($"{label} exited with code {process.ExitCode}.");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
            try { await stderrTask; } catch { }
        }
    }

    /// <summary>
    /// Streams multipart/x-mixed-replace MJPEG frames (boundary=frame) directly to <paramref name="destination"/>.
    /// Uses persistent Portal+PipeWire+GStreamer on Wayland and persistent FFmpeg/GStreamer on X11,
    /// falling back to frame-by-frame capture only when persistent pipelines are unavailable.
    /// </summary>
    public async Task StreamMjpegAsync(
        int fps,
        int quality,
        long windowId,
        Func<Task>? onStreamReady,
        Stream destination,
        CancellationToken ct)
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        if (!PlatformDetection.IsSafeNonRootDesktopSession(session) ||
            (!PlatformDetection.IsRoot &&
             (geteuid() != session.Uid ||
              !string.Equals(session.UserName, Environment.UserName, StringComparison.Ordinal))))
            throw new UnauthorizedAccessException("Refusing desktop capture without the verified active desktop session identity.");

        int targetFps = Math.Clamp(fps, 1, 60);
        int targetQual = Math.Clamp(quality, 10, 95);

        if (session.DisplayServer == DisplayServer.Wayland && windowId == 0)
        {
            try
            {
                await _waylandScreenCast.StreamPortalAsync(
                    session,
                    LinuxWaylandScreenCast.StreamCodec.Mjpeg,
                    targetFps,
                    targetQual,
                    onStreamReady != null ? _ => onStreamReady() : null,
                    destination,
                    ct);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning($"LinuxDesktopManager: Wayland Portal MJPEG unavailable ({ex.Message}); trying fallback capture.");
            }
        }
        else if (session.DisplayServer == DisplayServer.X11 && windowId == 0 && !string.IsNullOrWhiteSpace(session.DisplayName))
        {
            var (width, height) = GetDesktopGeometry();
            string? ffmpeg = ResolveTrustedFfmpeg();
            if (ffmpeg != null && width > 0 && height > 0)
            {
                if (onStreamReady != null) await onStreamReady();
                int qscale = Math.Clamp(31 - (targetQual * 30 / 100), 2, 31);
                string[] args =
                {
                    "-hide_banner", "-loglevel", "warning",
                    "-f", "x11grab", "-draw_mouse", "1",
                    "-framerate", targetFps.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "-video_size", $"{width}x{height}",
                    "-i", session.DisplayName,
                    "-an", "-sn", "-dn",
                    "-c:v", "mjpeg",
                    "-q:v", qscale.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "-f", "mpjpeg", "-boundary_tag", "frame", "pipe:1"
                };
                await CopyProcessStdoutAsync(ffmpeg, args, session, destination, "FFmpeg MJPEG", ct);
                return;
            }

            string? gstLaunch = LinuxWaylandScreenCast.ResolveTrustedGstLaunch();
            if (gstLaunch != null &&
                LinuxWaylandScreenCast.HasGStreamerElement("ximagesrc") &&
                LinuxWaylandScreenCast.HasGStreamerElement("jpegenc") &&
                LinuxWaylandScreenCast.HasGStreamerElement("multipartmux"))
            {
                if (onStreamReady != null) await onStreamReady();
                string[] args =
                {
                    "-q",
                    "ximagesrc", "use-damage=0", "show-pointer=true",
                    "!", "videoconvert",
                    "!", "videorate",
                    "!", $"video/x-raw,framerate={targetFps}/1",
                    "!", "jpegenc", $"quality={targetQual}",
                    "!", "multipartmux", "boundary=frame",
                    "!", "fdsink", "fd=1"
                };
                await CopyProcessStdoutAsync(gstLaunch, args, session, destination, "GStreamer MJPEG", ct);
                return;
            }
        }

        // Fallback frame-by-frame capture: verify the first frame succeeds before committing
        // a 200 OK stream so the client never hangs indefinitely on a broken backend.
        byte[] firstFrame = await CaptureJpegFrameAsync(targetQual, windowId, ct);
        if (firstFrame.Length == 0)
            throw new PlatformNotSupportedException($"Desktop capture unavailable for {session.DisplayServer} ({session.DesktopEnvironment}).");

        if (onStreamReady != null) await onStreamReady();
        await WriteMjpegPartAsync(destination, firstFrame, ct);

        await StreamDesktopAsync(targetFps, targetQual, windowId, async (frame, token) =>
        {
            await WriteMjpegPartAsync(destination, frame, token);
        }, ct);
    }

    private static async Task WriteMjpegPartAsync(Stream destination, byte[] frame, CancellationToken ct)
    {
        var header = Encoding.ASCII.GetBytes($"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
        await destination.WriteAsync(header, ct);
        await destination.WriteAsync(frame, ct);
        await destination.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), ct);
        await destination.FlushAsync(ct);
    }

    public async Task StreamDesktopAsync(
        int fps,
        int quality,
        long windowId,
        Func<byte[], CancellationToken, Task> onFrameAsync,
        CancellationToken ct)
    {
        int targetFps = Math.Clamp(fps, 1, 60);
        int targetQual = Math.Clamp(quality, 10, 95);
        int intervalMs = Math.Max(16, 1000 / targetFps);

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

    public static string? ResolveTrustedBinary(params string[] paths)
    {
        foreach (var path in paths)
        {
            if (IsTrustedSystemBinary(path)) return path;
        }
        return null;
    }

    internal static string? ParseH264EncoderOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        foreach (var enc in new[] { "libx264", "libopenh264", "h264_nvenc", "h264_qsv", "h264_vaapi" })
        {
            if (output.Contains(enc, StringComparison.Ordinal))
                return enc;
        }
        return null;
    }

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

    private static string? ResolveTrustedH264Encoder(string ffmpeg)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-encoders");
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return ParseH264EncoderOutput(output);
        }
        catch { }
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
