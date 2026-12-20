using System;
using System.IO;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Desktop;
using Tether.Shared.Logging;
using Xunit;

namespace Tether.LinuxTests;

public class LinuxRemoteDesktopTests
{
    private readonly ITetherLogger _logger = new SerilogTetherLogger();

    [Theory]
    [InlineData("Screen 0: minimum 320 x 200, current 2560 x 1440, maximum 16384 x 16384", 2560, 1440)]
    [InlineData("0  * DG: 1920x1080  VP: 0,0  WA: 0,27 1920x1053  Workspace 1", 1920, 1080)]
    [InlineData("  dimensions:    3840x2160 pixels (1016x572 millimeters)", 3840, 2160)]
    [InlineData("1920 1200\n", 1920, 1200)]
    [InlineData("2560x1600", 2560, 1600)]
    [InlineData("", 0, 0)]
    [InlineData("invalid output", 0, 0)]
    public void DesktopManager_ParsesGeometryOutputs(string output, int expectedW, int expectedH)
    {
        var (w, h) = LinuxDesktopManager.ParseDesktopGeometryOutput(output);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
    }

    [Theory]
    [InlineData(" V..... libx264              libx264 H.264 / AVC / MPEG-4 AVC", "libx264")]
    [InlineData(" V..... libopenh264          OpenH264 H.264 / AVC", "libopenh264")]
    [InlineData(" V....D h264_vaapi           H.264/AVC (VAAPI)", "h264_vaapi")]
    [InlineData(" V..... h264_nvenc           NVIDIA NVENC H.264 encoder", "h264_nvenc")]
    [InlineData(" V..... vp9                  VP9", null)]
    [InlineData("", null)]
    public void DesktopManager_ParsesH264Encoders(string ffmpegOutput, string? expected)
    {
        Assert.Equal(expected, LinuxDesktopManager.ParseH264EncoderOutput(ffmpegOutput));
    }

    [Fact]
    public void WaylandScreenCast_PersistsAndClearsRestoreTokenSecurely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "tether-rd-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cast = new LinuxWaylandScreenCast(_logger, tempDir);
            var session = new LinuxSessionInfo
            {
                Uid = 1000,
                UserName = "alice",
                DisplayServer = DisplayServer.Wayland,
                DesktopEnvironment = DesktopEnvironment.Gnome
            };

            Assert.Null(cast.LoadRestoreToken(session));

            cast.SaveRestoreToken(session, "secret-restore-token-123");
            Assert.Equal("secret-restore-token-123", cast.LoadRestoreToken(session));

            string tokenPath = cast.GetRestoreTokenPath(session);
            Assert.True(File.Exists(tokenPath));
            if (OperatingSystem.IsLinux())
            {
                var mode = File.GetUnixFileMode(tokenPath);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }

            cast.ClearRestoreToken(session);
            Assert.Null(cast.LoadRestoreToken(session));
            Assert.False(File.Exists(tokenPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
