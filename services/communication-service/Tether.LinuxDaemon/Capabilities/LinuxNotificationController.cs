using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Capabilities;

public static class LinuxNotificationController
{
    public static async Task<bool> ShowNotificationOnDesktopAsync(string title, string body, string app, ITetherLogger logger)
    {
        try
        {
            string safeApp = string.IsNullOrWhiteSpace(app) ? "Phone" : app;
            string safeTitle = string.IsNullOrWhiteSpace(title) ? "Notification" : title;
            string safeBody = body ?? "";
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
