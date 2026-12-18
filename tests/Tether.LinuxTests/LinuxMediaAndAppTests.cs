using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Capabilities;
using Tether.Shared.Logging;
using Xunit;

namespace Tether.LinuxTests;

public class LinuxMediaAndAppTests
{
    private readonly ITetherLogger _logger = new SerilogTetherLogger();

    [Fact]
    public async Task MediaController_HandlesActions_AndReturnsMetadata()
    {
        // Invalid action
        bool invalid = await LinuxMediaController.ExecuteMediaControlAsync("", null, _logger);
        Assert.False(invalid);

        // Get metadata does not throw even when no active MPRIS player
        var meta = await LinuxMediaController.GetCurrentMetadataAsync(_logger);
        Assert.NotNull(meta);
    }

    [Fact]
    public async Task NotificationController_DispatchesSafely()
    {
        // Must fail closed or succeed without throwing regardless of whether a desktop bus is present.
        Exception? ex = await Record.ExceptionAsync(() => LinuxNotificationController.ShowNotificationOnDesktopAsync(
            "Tether Test Notification", "This is an automated test message", "TetherTest", _logger));
        Assert.Null(ex);

        // Arbitrary option-like titles must be passed after `--` via ArgumentList, not interpreted as flags.
        Exception? injectionEx = await Record.ExceptionAsync(() => LinuxNotificationController.ShowNotificationOnDesktopAsync(
            "--help", "--action=evil", "-u root", _logger));
        Assert.Null(injectionEx);
    }

    [Fact]
    public async Task ApplicationManager_RejectsExecutablePathsAndCommandLines()
    {
        Assert.False(await LinuxApplicationManager.LaunchAppAsync("/bin/sh -c id", _logger));
        Assert.False(await LinuxApplicationManager.LaunchAppAsync("$(touch /tmp/tether-should-not-exist)", _logger));
        Assert.False(await LinuxApplicationManager.LaunchAppAsync("foo;id", _logger));
    }

    [Fact]
    public void ApplicationManager_DiscoversInstalledApplications()
    {
        var apps = LinuxApplicationManager.GetInstalledApps(_logger);
        Assert.NotNull(apps);

        if (OperatingSystem.IsLinux())
        {
            // If desktop .desktop entries exist in the search paths, verify they parse properly
            if (apps.Count > 0)
            {
                Assert.All(apps, a =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(a.Name));
                    Assert.False(string.IsNullOrWhiteSpace(a.Path));
                    Assert.True(LinuxApplicationManager.IsValidDesktopEntryId(a.Path), $"Unsafe desktop entry ID returned: {a.Path}");
                });
            }
        }
        else
        {
            Assert.True(apps.Count >= 0);
        }
    }

    [Theory]
    [InlineData("org.gnome.Terminal", true)]
    [InlineData("firefox.desktop", true)]
    [InlineData("org.kde.konsole", true)]
    [InlineData("/usr/bin/gnome-calculator", false)]
    [InlineData("/bin/sh -c id", false)]
    [InlineData("firefox;touch /tmp/pwned", false)]
    [InlineData("../applications/evil", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void ApplicationManager_ValidatesDesktopEntryIds(string value, bool expected)
    {
        Assert.Equal(expected, LinuxApplicationManager.IsValidDesktopEntryId(value));
    }

    [Fact]
    public async Task ApplicationManager_RejectsExecutableAndShellLaunchStrings()
    {
        Assert.False(await LinuxApplicationManager.LaunchAppAsync("/bin/sh -c id", _logger));
        Assert.False(await LinuxApplicationManager.LaunchAppAsync("firefox;touch /tmp/pwned", _logger));
    }

    [Fact]
    public void ApplicationManager_GetRunningWindows_ExecutesSafely()
    {
        var windows = LinuxApplicationManager.GetRunningWindows(_logger);
        Assert.NotNull(windows);
    }

    [Fact]
    public async Task ApplicationManager_CloseInvalidWindow_FailsSafely()
    {
        bool closed = await LinuxApplicationManager.CloseWindowAsync("0x99999999", _logger);
        Assert.False(closed);
    }
}
