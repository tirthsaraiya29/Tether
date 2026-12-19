using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Capabilities;

public static class LinuxNotificationController
{
    private static readonly ConcurrentDictionary<string, long> RecentlyForwardedToDesktop = new(StringComparer.Ordinal);

    private static string EchoKey(string app, string title, string body) =>
        $"{app ?? ""}\n{title ?? ""}\n{body ?? ""}";

    private static bool IsEchoOfPhoneNotification(string app, string title, string body)
    {
        string key = EchoKey(app, title, body);
        if (!RecentlyForwardedToDesktop.TryRemove(key, out long timestamp)) return false;
        return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - timestamp < 15_000;
    }

    public static async Task<bool> ShowNotificationOnDesktopAsync(string title, string body, string app, ITetherLogger logger)
    {
        try
        {
            string safeApp = string.IsNullOrWhiteSpace(app) ? "Phone" : app;
            string safeTitle = string.IsNullOrWhiteSpace(title) ? "Notification" : title;
            string safeBody = body ?? "";
            RecentlyForwardedToDesktop[EchoKey(safeApp, safeTitle, safeBody)] =
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var psi = PlatformDetection.CreateSessionProcessInfo(
                "notify-send",
                new[] { "-a", safeApp, "--", safeTitle, safeBody });
            return await RunBoundedAsync(psi, logger);
        }
        catch (Exception ex)
        {
            logger.Warning($"LinuxNotificationController: notify-send rejected: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Watches the active desktop session's freedesktop notifications service so PC
    /// notifications can be forwarded to the paired phone. Runs as the desktop user.
    /// </summary>
    public static async Task ListenForDesktopNotificationsAsync(
        ITetherLogger logger,
        Func<string, string, string, long, Task> onNotification,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Process? monitor = null;
            try
            {
                var psi = PlatformDetection.CreateSessionProcessInfo(
                    "dbus-monitor",
                    new[]
                    {
                        "--session",
                        "type='method_call',interface='org.freedesktop.Notifications',member='Notify'"
                    },
                    redirectOutput: true);
                monitor = Process.Start(psi);
                if (monitor == null)
                {
                    await Task.Delay(5000, ct);
                    continue;
                }

                bool inNotify = false;
                var strings = new List<string>(4);
                while (!ct.IsCancellationRequested)
                {
                    string? line = await monitor.StandardOutput.ReadLineAsync(ct);
                    if (line == null) break;
                    if (line.Contains("member=Notify", StringComparison.Ordinal))
                    {
                        inNotify = true;
                        strings.Clear();
                        continue;
                    }
                    if (!inNotify) continue;

                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("string \"", StringComparison.Ordinal))
                    {
                        int open = line.IndexOf('"');
                        int close = line.LastIndexOf('"');
                        string value = close > open
                            ? line.Substring(open + 1, close - open - 1)
                                .Replace("\\\"", "\"", StringComparison.Ordinal)
                                .Replace("\\\\", "\\", StringComparison.Ordinal)
                            : "";
                        strings.Add(value);
                        if (strings.Count == 4)
                        {
                            inNotify = false;
                            string app = strings[0];
                            string title = strings[2];
                            string body = strings[3];
                            if (!IsEchoOfPhoneNotification(app, title, body) &&
                                (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(body)))
                            {
                                try
                                {
                                    await onNotification(app, title, body,
                                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                                }
                                catch (Exception ex)
                                {
                                    logger.Debug($"LinuxNotificationController: forward callback failed: {ex.Message}");
                                }
                            }
                        }
                    }
                    else if (!trimmed.StartsWith("string", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("uint32", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("int32", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("array", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("dictionary", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("entry", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("variant", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("byte", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("boolean", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("uint", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("]", StringComparison.Ordinal) &&
                             !trimmed.StartsWith(")", StringComparison.Ordinal) &&
                             !trimmed.StartsWith("0x", StringComparison.Ordinal) &&
                             trimmed.Length > 0)
                    {
                        inNotify = false;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.Debug($"LinuxNotificationController: desktop notification listener unavailable: {ex.Message}");
            }
            finally
            {
                try { if (monitor != null && !monitor.HasExited) monitor.Kill(entireProcessTree: true); } catch { }
                try { monitor?.Dispose(); } catch { }
            }

            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    public static async Task<bool> DismissNotificationAsync(uint notifId, ITetherLogger logger)
    {
        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo(
                "gdbus",
                new[]
                {
                    "call", "--session",
                    "--dest", "org.freedesktop.Notifications",
                    "--object-path", "/org/freedesktop/Notifications",
                    "--method", "org.freedesktop.Notifications.CloseNotification",
                    notifId.ToString()
                });
            return await RunBoundedAsync(psi, logger);
        }
        catch (Exception ex)
        {
            logger.Debug($"LinuxNotificationController: Dismiss notification {notifId} rejected: {ex.Message}");
            return false;
        }
    }

    private static async Task<bool> RunBoundedAsync(ProcessStartInfo psi, ITetherLogger logger)
    {
        using var process = Process.Start(psi);
        if (process == null) return false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(cts.Token);
            return process.ExitCode == 0;
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return false;
        }
    }
}
