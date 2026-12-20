using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Config;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Desktop;

/// <summary>
/// Manages persistent Wayland screen capture via org.freedesktop.portal.ScreenCast
/// and PipeWire + GStreamer. Persists portal restore_token values securely per user
/// and desktop environment so subsequent remote desktop connections require no prompt.
/// </summary>
public sealed class LinuxWaylandScreenCast
{
    public enum StreamCodec
    {
        H264,
        Mjpeg
    }

    public sealed record PortalStreamHandle(
        int Width,
        int Height,
        uint NodeId,
        string EncoderName);

    private sealed class PortalMetaPayload
    {
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }
        [JsonPropertyName("nodeId")] public uint NodeId { get; set; }
        [JsonPropertyName("restoreToken")] public string? RestoreToken { get; set; }
        [JsonPropertyName("encoder")] public string? Encoder { get; set; }
        [JsonPropertyName("error")] public string? Error { get; set; }
    }

    private readonly ITetherLogger _logger;
    private readonly string _tokenDir;

    public LinuxWaylandScreenCast(ITetherLogger logger, string? dataDir = null)
    {
        _logger = logger;
        string baseDir = string.IsNullOrWhiteSpace(dataDir)
            ? LinuxDaemonConfig.DefaultSystemDataDir
            : dataDir;
        _tokenDir = Path.Combine(baseDir, "screencast");
    }

    public static string? ResolveTrustedGstLaunch() =>
        LinuxDesktopManager.ResolveTrustedBinary("/usr/bin/gst-launch-1.0", "/bin/gst-launch-1.0");

    public static string? ResolveTrustedGstInspect() =>
        LinuxDesktopManager.ResolveTrustedBinary("/usr/bin/gst-inspect-1.0", "/bin/gst-inspect-1.0");

    public static string? ResolveTrustedPython() =>
        LinuxDesktopManager.ResolveTrustedBinary("/usr/bin/python3", "/bin/python3");

    public static bool HasGStreamerElement(string elementName)
    {
        string? inspect = ResolveTrustedGstInspect();
        if (inspect == null) return false;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = inspect,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(elementName);
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            bool exited = proc.WaitForExit(3000);
            if (!exited)
            {
                try { proc.Kill(true); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static string? ResolveGStreamerH264Encoder()
    {
        foreach (var enc in new[] { "x264enc", "openh264enc", "vaapih264enc", "vah264enc", "nvh264enc" })
        {
            if (HasGStreamerElement(enc)) return enc;
        }
        return null;
    }

    public string GetRestoreTokenPath(LinuxSessionInfo session)
    {
        string de = session.DesktopEnvironment.ToString().ToLowerInvariant();
        return Path.Combine(_tokenDir, $"{session.Uid}-{de}.token");
    }

    public string? LoadRestoreToken(LinuxSessionInfo session)
    {
        try
        {
            string path = GetRestoreTokenPath(session);
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.LinkTarget != null || info.Length is <= 0 or > 4096) return null;
            string token = File.ReadAllText(path, Encoding.UTF8).Trim();
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }
        catch
        {
            return null;
        }
    }

    public void SaveRestoreToken(LinuxSessionInfo session, string? token)
    {
        try
        {
            string path = GetRestoreTokenPath(session);
            if (string.IsNullOrWhiteSpace(token))
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }

            Directory.CreateDirectory(_tokenDir);
            if (OperatingSystem.IsLinux())
            {
                try { File.SetUnixFileMode(_tokenDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
            }

            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (OperatingSystem.IsLinux())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var fs = new FileStream(tmp, options))
            using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                sw.Write(token.Trim());
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.Debug($"LinuxWaylandScreenCast: Failed to persist restore_token: {ex.Message}");
        }
    }

    public void ClearRestoreToken(LinuxSessionInfo session) => SaveRestoreToken(session, null);

    /// <summary>
    /// Opens a persistent Portal ScreenCast -> PipeWire -> GStreamer stream and copies
    /// the encoded output (Annex-B H.264 or multipart/x-mixed-replace MJPEG) directly
    /// to <paramref name="destination"/>. Calls <paramref name="onStreamReady"/> as soon
    /// as the portal stream dimensions are known and before media bytes are written.
    /// </summary>
    public async Task StreamPortalAsync(
        LinuxSessionInfo session,
        StreamCodec codec,
        int fps,
        int qualityOrBitrate,
        Func<PortalStreamHandle, Task>? onStreamReady,
        Stream destination,
        CancellationToken ct)
    {
        string? python = ResolveTrustedPython();
        if (python == null)
            throw new FileNotFoundException("python3 is required for Wayland xdg-desktop-portal ScreenCast.");

        string? gstLaunch = ResolveTrustedGstLaunch();
        if (gstLaunch == null)
            throw new FileNotFoundException("GStreamer (gst-launch-1.0) is required for Wayland PipeWire streaming.");

        if (!HasGStreamerElement("pipewiresrc"))
            throw new PlatformNotSupportedException("GStreamer pipewiresrc plugin is not installed (install gstreamer1.0-pipewire / pipewire-gstreamer).");

        string? h264Encoder = null;
        if (codec == StreamCodec.H264)
        {
            h264Encoder = ResolveGStreamerH264Encoder();
            if (h264Encoder == null)
                throw new PlatformNotSupportedException("No GStreamer H.264 encoder plugin (x264enc/openh264enc/vaapih264enc) is installed.");
        }
        else
        {
            if (!HasGStreamerElement("jpegenc") || !HasGStreamerElement("multipartmux"))
                throw new PlatformNotSupportedException("GStreamer jpegenc/multipartmux plugins are not installed.");
        }

        string? restoreToken = LoadRestoreToken(session);
        bool retriedWithoutToken = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var args = new List<string>
            {
                "-u", "-c", PortalPipeWireScript,
                gstLaunch,
                codec == StreamCodec.H264 ? "h264" : "mjpeg",
                h264Encoder ?? "",
                fps.ToString(System.Globalization.CultureInfo.InvariantCulture),
                qualityOrBitrate.ToString(System.Globalization.CultureInfo.InvariantCulture)
            };

            var psi = PlatformDetection.CreateSessionProcessInfo(python, args, session, redirectOutput: true);
            psi.RedirectStandardInput = true;

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start Wayland ScreenCast portal helper.");

            using var registration = ct.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            });

            // Pass restore_token over stdin so it never appears in process argv or environment.
            try
            {
                await process.StandardInput.WriteLineAsync(restoreToken ?? "");
                await process.StandardInput.FlushAsync(ct);
                process.StandardInput.Close();
            }
            catch { }

            var stderrLines = new List<string>();
            var stderrTask = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
                    {
                        lock (stderrLines)
                        {
                            if (stderrLines.Count < 32) stderrLines.Add(line);
                        }
                        _logger.Debug($"LinuxWaylandScreenCast: {line}");
                    }
                }
                catch { }
            }, CancellationToken.None);

            try
            {
                Stream stdout = process.StandardOutput.BaseStream;
                string? metaLine = await ReadAsciiLineAsync(stdout, ct);

                if (string.IsNullOrWhiteSpace(metaLine))
                {
                    await process.WaitForExitAsync(ct);
                    await stderrTask;
                    int exitCode = process.ExitCode;

                    // Exit code 42 indicates a stale or revoked restore_token; clear and retry once.
                    if (exitCode == 42 && !string.IsNullOrWhiteSpace(restoreToken) && !retriedWithoutToken)
                    {
                        _logger.Info("LinuxWaylandScreenCast: Stored portal restore_token was rejected; clearing and requesting fresh consent.");
                        ClearRestoreToken(session);
                        restoreToken = null;
                        retriedWithoutToken = true;
                        continue;
                    }

                    string stderrSummary;
                    lock (stderrLines) { stderrSummary = string.Join(" | ", stderrLines); }
                    if (exitCode == 43)
                        throw new UnauthorizedAccessException("Wayland ScreenCast permission was declined by the desktop user.");

                    throw new PlatformNotSupportedException(
                        string.IsNullOrWhiteSpace(stderrSummary)
                            ? $"Wayland ScreenCast portal failed (exit {exitCode})."
                            : $"Wayland ScreenCast portal failed: {stderrSummary}");
                }

                PortalMetaPayload? meta;
                try
                {
                    meta = JsonSerializer.Deserialize<PortalMetaPayload>(metaLine);
                }
                catch (Exception ex)
                {
                    throw new IOException($"Invalid metadata from Wayland ScreenCast helper: {ex.Message}");
                }

                if (meta == null || !string.IsNullOrWhiteSpace(meta.Error))
                {
                    string err = meta?.Error ?? "Unknown portal error";
                    if (err.Contains("restore_token", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(restoreToken) && !retriedWithoutToken)
                    {
                        ClearRestoreToken(session);
                        restoreToken = null;
                        retriedWithoutToken = true;
                        continue;
                    }
                    throw new PlatformNotSupportedException($"Wayland ScreenCast error: {err}");
                }

                if (!string.IsNullOrWhiteSpace(meta.RestoreToken) &&
                    !string.Equals(meta.RestoreToken, restoreToken, StringComparison.Ordinal))
                {
                    SaveRestoreToken(session, meta.RestoreToken);
                }

                if (onStreamReady != null)
                {
                    await onStreamReady(new PortalStreamHandle(
                        Math.Max(2, meta.Width & ~1),
                        Math.Max(2, meta.Height & ~1),
                        meta.NodeId,
                        meta.Encoder ?? h264Encoder ?? "jpegenc"));
                }

                byte[] buffer = new byte[64 * 1024];
                while (!ct.IsCancellationRequested)
                {
                    int read = await stdout.ReadAsync(buffer.AsMemory(), ct);
                    if (read == 0) break;
                    await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                    await destination.FlushAsync(ct);
                }

                if (!ct.IsCancellationRequested && process.HasExited && process.ExitCode != 0)
                {
                    throw new IOException($"Wayland GStreamer pipeline exited with code {process.ExitCode}.");
                }
                return;
            }
            finally
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
                try { await stderrTask; } catch { }
            }
        }
    }

    private static async Task<string?> ReadAsciiLineAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new List<byte>(256);
        byte[] one = new byte[1];
        while (bytes.Count < 8192)
        {
            int n = await stream.ReadAsync(one.AsMemory(0, 1), ct);
            if (n == 0) return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') bytes.Add(one[0]);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private const string PortalPipeWireScript = """
        import sys, os, json, signal, subprocess
        try:
            import gi
            gi.require_version('Gio', '2.0')
            gi.require_version('GLib', '2.0')
            from gi.repository import Gio, GLib
        except Exception as exc:
            sys.stderr.write(f"PyGObject (python3-gi) unavailable: {exc}\n")
            sys.exit(44)

        gst_launch = sys.argv[1]
        codec = sys.argv[2]
        encoder = sys.argv[3]
        fps = int(sys.argv[4])
        param = int(sys.argv[5])
        restore_token = sys.stdin.readline().strip()

        bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
        bus_id = bus.get_unique_name().lstrip(':').replace('.', '_')
        loop = GLib.MainLoop()
        state = {}

        def new_token():
            return 'tether_' + os.urandom(8).hex()

        def call_portal(method, signature, args_tuple, timeout_ms=30000):
            tok = new_token()
            req_path = f"/org/freedesktop/portal/desktop/request/{bus_id}/{tok}"
            res = {}
            sub_id = None

            def on_resp(conn, sender, path, iface, sig, params):
                code, results = params.unpack()
                res['code'] = code
                res['results'] = results
                loop.quit()

            sub_id = bus.signal_subscribe(
                'org.freedesktop.portal.Desktop',
                'org.freedesktop.portal.Request',
                'Response',
                req_path,
                None,
                Gio.DBusSignalFlags.NONE,
                on_resp,
            )

            try:
                bus.call_sync(
                    'org.freedesktop.portal.Desktop',
                    '/org/freedesktop/portal/desktop',
                    'org.freedesktop.portal.ScreenCast',
                    method,
                    GLib.Variant(signature, args_tuple),
                    None,
                    Gio.DBusCallFlags.NONE,
                    timeout_ms,
                    None,
                )
            except Exception as exc:
                bus.signal_unsubscribe(sub_id)
                raise RuntimeError(f"{method} D-Bus call failed: {exc}")

            timer_id = GLib.timeout_add_seconds(60, lambda: (res.setdefault('timeout', True), loop.quit(), False)[2])
            loop.run()
            GLib.source_remove(timer_id)
            bus.signal_unsubscribe(sub_id)

            if res.get('timeout'):
                raise RuntimeError(f"{method} timed out waiting for portal response")
            return res.get('code', 1), res.get('results', {}), tok

        try:
            sess_tok = new_token()
            req_tok = new_token()
            req_path = f"/org/freedesktop/portal/desktop/request/{bus_id}/{req_tok}"
            res = {}
            def on_create_resp(conn, sender, path, iface, sig, params):
                c, r = params.unpack()
                res['code'] = c
                res['results'] = r
                loop.quit()
            sub_id = bus.signal_subscribe('org.freedesktop.portal.Desktop', 'org.freedesktop.portal.Request', 'Response', req_path, None, Gio.DBusSignalFlags.NONE, on_create_resp)
            bus.call_sync(
                'org.freedesktop.portal.Desktop',
                '/org/freedesktop/portal/desktop',
                'org.freedesktop.portal.ScreenCast',
                'CreateSession',
                GLib.Variant('(a{sv})', ({
                    'handle_token': GLib.Variant('s', req_tok),
                    'session_handle_token': GLib.Variant('s', sess_tok),
                },)),
                None,
                Gio.DBusCallFlags.NONE,
                15000,
                None,
            )
            tid = GLib.timeout_add_seconds(15, lambda: (res.setdefault('timeout', True), loop.quit(), False)[2])
            loop.run()
            GLib.source_remove(tid)
            bus.signal_unsubscribe(sub_id)
            code = res.get('code', 1)
            results = res.get('results', {})
        except Exception as exc:
            sys.stderr.write(str(exc) + "\n")
            sys.exit(1)

        session_handle = results.get('session_handle')
        if code != 0 or not session_handle:
            sys.stderr.write(f"CreateSession failed (code={code})\n")
            sys.exit(1)

        def close_session():
            try:
                bus.call_sync(
                    'org.freedesktop.portal.Desktop',
                    session_handle,
                    'org.freedesktop.portal.Session',
                    'Close',
                    None,
                    None,
                    Gio.DBusCallFlags.NONE,
                    2000,
                    None,
                )
            except Exception:
                pass

        try:
            props = bus.call_sync(
                'org.freedesktop.portal.Desktop',
                '/org/freedesktop/portal/desktop',
                'org.freedesktop.DBus.Properties',
                'GetAll',
                GLib.Variant('(s)', ('org.freedesktop.portal.ScreenCast',)),
                None,
                Gio.DBusCallFlags.NONE,
                5000,
                None,
            ).unpack()[0]
        except Exception:
            props = {}

        avail_cursor = int(props.get('AvailableCursorModes', 0) or 0)
        avail_types = int(props.get('AvailableSourceTypes', 0) or 0)
        portal_version = int(props.get('version', 1) or 1)

        try:
            sel_opts = {
                'multiple': GLib.Variant('b', False),
            }
            if avail_types == 0 or (avail_types & 1):
                sel_opts['types'] = GLib.Variant('u', 1) # Monitor
            if avail_cursor & 2:
                sel_opts['cursor_mode'] = GLib.Variant('u', 2) # Embedded
            elif avail_cursor & 4:
                sel_opts['cursor_mode'] = GLib.Variant('u', 4) # Metadata
            elif avail_cursor & 1:
                sel_opts['cursor_mode'] = GLib.Variant('u', 1) # Hidden

            if portal_version >= 4:
                sel_opts['persist_mode'] = GLib.Variant('u', 2) # Persist until revoked
                if restore_token:
                    sel_opts['restore_token'] = GLib.Variant('s', restore_token)

            def try_select_sources(opts):
                tok = new_token()
                req_path = f"/org/freedesktop/portal/desktop/request/{bus_id}/{tok}"
                call_opts = dict(opts)
                call_opts['handle_token'] = GLib.Variant('s', tok)
                res = {}
                def on_sel_resp(conn, sender, path, iface, sig, params):
                    c, r = params.unpack()
                    res['code'] = c
                    res['results'] = r
                    loop.quit()
                sub_id = bus.signal_subscribe('org.freedesktop.portal.Desktop', 'org.freedesktop.portal.Request', 'Response', req_path, None, Gio.DBusSignalFlags.NONE, on_sel_resp)
                try:
                    bus.call_sync('org.freedesktop.portal.Desktop', '/org/freedesktop/portal/desktop', 'org.freedesktop.portal.ScreenCast', 'SelectSources', GLib.Variant('(oa{sv})', (session_handle, call_opts)), None, Gio.DBusCallFlags.NONE, 15000, None)
                except Exception:
                    bus.signal_unsubscribe(sub_id)
                    raise
                tid = GLib.timeout_add_seconds(30, lambda: (res.setdefault('timeout', True), loop.quit(), False)[2])
                loop.run()
                GLib.source_remove(tid)
                bus.signal_unsubscribe(sub_id)
                return res

            try:
                res = try_select_sources(sel_opts)
            except Exception as sel_exc:
                if 'InvalidArgument' in str(sel_exc):
                    sel_opts.pop('cursor_mode', None)
                    res = try_select_sources(sel_opts)
                else:
                    raise

            if res.get('timeout') or res.get('code', 1) != 0:
                close_session()
                if restore_token:
                    sys.exit(42)
                sys.stderr.write(f"SelectSources failed (code={res.get('code')})\n")
                sys.exit(1)

            # Start ScreenCast
            tok = new_token()
            req_path = f"/org/freedesktop/portal/desktop/request/{bus_id}/{tok}"
            start_opts = {'handle_token': GLib.Variant('s', tok)}
            res = {}
            def on_start_resp(conn, sender, path, iface, sig, params):
                c, r = params.unpack()
                res['code'] = c
                res['results'] = r
                loop.quit()
            sub_id = bus.signal_subscribe('org.freedesktop.portal.Desktop', 'org.freedesktop.portal.Request', 'Response', req_path, None, Gio.DBusSignalFlags.NONE, on_start_resp)
            bus.call_sync('org.freedesktop.portal.Desktop', '/org/freedesktop/portal/desktop', 'org.freedesktop.portal.ScreenCast', 'Start', GLib.Variant('(osa{sv})', (session_handle, '', start_opts)), None, Gio.DBusCallFlags.NONE, 60000, None)
            tid = GLib.timeout_add_seconds(60, lambda: (res.setdefault('timeout', True), loop.quit(), False)[2])
            loop.run()
            GLib.source_remove(tid)
            bus.signal_unsubscribe(sub_id)

            start_code = res.get('code', 1)
            start_results = res.get('results', {})
            if res.get('timeout') or start_code != 0:
                close_session()
                if restore_token:
                    sys.exit(42)
                if start_code == 1:
                    sys.exit(43)
                sys.stderr.write(f"ScreenCast Start failed (code={start_code})\n")
                sys.exit(1)

            streams = start_results.get('streams', [])
            if not streams:
                close_session()
                sys.stderr.write("Portal returned no PipeWire streams\n")
                sys.exit(1)

            node_id, stream_props = streams[0]
            size = stream_props.get('size', (0, 0))
            width = int(size[0]) if len(size) >= 2 else 0
            height = int(size[1]) if len(size) >= 2 else 0
            new_restore_token = start_results.get('restore_token', '')

            fd_res, out_fd_list = bus.call_with_unix_fd_list_sync(
                'org.freedesktop.portal.Desktop',
                '/org/freedesktop/portal/desktop',
                'org.freedesktop.portal.ScreenCast',
                'OpenPipeWireRemote',
                GLib.Variant('(oa{sv})', (session_handle, {})),
                None,
                Gio.DBusCallFlags.NONE,
                15000,
                None,
                None,
            )
            fd_index = fd_res.unpack()[0]
            pw_fd = out_fd_list.get(fd_index)

            meta = {
                'width': width,
                'height': height,
                'nodeId': int(node_id),
                'restoreToken': new_restore_token or '',
                'encoder': encoder if codec == 'h264' else 'jpegenc',
            }
            sys.stdout.write(json.dumps(meta) + "\n")
            sys.stdout.flush()

            gst_args = [
                gst_launch, '-q',
                'pipewiresrc', f'fd={pw_fd}', f'path={int(node_id)}', 'do-timestamp=true', 'keepalive-time=1000',
                '!', 'videoconvert',
                '!', 'videorate',
                '!', f'video/x-raw,framerate={fps}/1',
            ]
            if codec == 'h264':
                gst_args += ['!', 'video/x-raw,format=I420']
                if encoder == 'x264enc':
                    gst_args += [
                        '!', 'x264enc', 'tune=zerolatency', 'speed-preset=ultrafast',
                        f'bitrate={param}', f'key-int-max={fps}', 'bframes=0', 'aud=true'
                    ]
                elif encoder == 'openh264enc':
                    gst_args += [
                        '!', 'openh264enc', f'bitrate={param * 1000}', f'gop-size={fps}', 'rate-control=bitrate'
                    ]
                elif encoder in ('vaapih264enc', 'vah264enc'):
                    gst_args += ['!', encoder, f'bitrate={param}', f'keyframe-period={fps}']
                elif encoder == 'nvh264enc':
                    gst_args += ['!', 'nvh264enc', f'bitrate={param}', f'gop-size={fps}', 'preset=low-latency-hq']
                gst_args += ['!', 'h264parse', 'config-interval=-1', '!', 'video/x-h264,stream-format=byte-stream']
            else:
                gst_args += [
                    '!', 'jpegenc', f'quality={param}',
                    '!', 'multipartmux', 'boundary=frame',
                ]
            gst_args += ['!', 'fdsink', 'fd=1']

            proc = subprocess.Popen(
                gst_args,
                pass_fds=(pw_fd,),
                stdin=subprocess.DEVNULL,
                stdout=sys.stdout.fileno(),
                stderr=sys.stderr.fileno(),
            )
            os.close(pw_fd)

            def handle_sig(signum, frame):
                try:
                    proc.terminate()
                except Exception:
                    pass
                close_session()
                sys.exit(0)

            signal.signal(signal.SIGTERM, handle_sig)
            signal.signal(signal.SIGINT, handle_sig)

            rc = proc.wait()
            close_session()
            sys.exit(rc)
        except Exception as exc:
            close_session()
            sys.stderr.write(str(exc) + "\n")
            sys.exit(1)
        """;
}
