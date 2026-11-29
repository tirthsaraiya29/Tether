using System;
using Tether.LinuxDaemon.Common;
using Xunit;

namespace Tether.LinuxTests;

public class PlatformDetectionTests
{
    [Fact]
    public void IsLinux_ReturnsExpectedPlatform()
    {
        bool expected = OperatingSystem.IsLinux();
        Assert.Equal(expected, PlatformDetection.IsLinux);
    }

    [Fact]
    public void GetDistributionName_ReturnsValidString()
    {
        string distro = PlatformDetection.GetDistributionName();
        Assert.False(string.IsNullOrWhiteSpace(distro));
        if (OperatingSystem.IsLinux())
        {
            Assert.DoesNotContain("Non-Linux", distro);
        }
        else
        {
            Assert.Equal("Non-Linux", distro);
        }
    }

    [Theory]
    [InlineData(1000u, "alice", true, false, DisplayServer.X11, true)]
    [InlineData(1000u, "alice", true, false, DisplayServer.Wayland, true)]
    [InlineData(0u, "root", true, false, DisplayServer.X11, false)]
    [InlineData(1000u, "alice", false, false, DisplayServer.X11, false)]
    [InlineData(1000u, "alice", true, true, DisplayServer.X11, false)]
    [InlineData(1000u, "alice", true, false, DisplayServer.Headless, false)]
    public void IsSafeNonRootDesktopSession_RequiresActiveLocalGraphicalUser(
        uint uid, string user, bool active, bool remote, DisplayServer display, bool expected)
    {
        var session = new LinuxSessionInfo
        {
            Uid = uid,
            UserName = user,
            IsActive = active,
            IsRemote = remote,
            DisplayServer = display
        };

        Assert.Equal(expected, PlatformDetection.IsSafeNonRootDesktopSession(session));
    }

    [Fact]
    public void GetActiveSessionInfo_ReturnsPopulatedSession()
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        Assert.NotNull(session);
        Assert.False(string.IsNullOrWhiteSpace(session.UserName));
        Assert.True(session.Uid >= 0);
    }
}
