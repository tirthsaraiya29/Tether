using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using Tether.LinuxDaemon.Capabilities;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Protocol;
using Tether.LinuxDaemon.Security;
using Tether.Shared.Logging;
using Xunit;

namespace Tether.LinuxTests;

public class LinuxHardwareExecutorTests
{
    private readonly ITetherLogger _logger = new SerilogTetherLogger();

    [Theory]
    [InlineData("0 --help")]
    [InlineData("1; rm -rf /")]
    [InlineData("../../etc/passwd")]
    [InlineData("")]
    [InlineData("12345678901")]
    public void AudioTargets_RejectUnsafeClientSuppliedIds(string id)
    {
        // These return before any process is spawned, so they are safe on the test host.
        Assert.False(LinuxHardwareExecutor.SetDefaultAudioDevice(id, false, _logger));
        Assert.False(LinuxHardwareExecutor.SetAppVolume(id, 50, _logger));
        Assert.False(LinuxHardwareExecutor.SetAppMute(id, true, _logger));
    }

    [Fact]
    public void AudioProcessInfo_DoesNotDuplicateExecutableForDirectInvocation()
    {
        var method = typeof(LinuxHardwareExecutor).GetMethod(
            "CreateAudioProcessInfo", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var psi = Assert.IsType<ProcessStartInfo>(method!.Invoke(
            null, new object[] { "wpctl", new[] { "get-volume", "@DEFAULT_AUDIO_SINK@" } }));

        if (psi.FileName == "wpctl")
        {
            Assert.Equal(new[] { "get-volume", "@DEFAULT_AUDIO_SINK@" }, psi.ArgumentList.ToArray());
        }
        else
        {
            Assert.Contains("runuser", psi.FileName);
            Assert.Contains("-p", psi.ArgumentList);
            Assert.Equal("wpctl", psi.ArgumentList[4]);
            Assert.Equal("get-volume", psi.ArgumentList[5]);
            Assert.Equal("@DEFAULT_AUDIO_SINK@", psi.ArgumentList[6]);
        }
    }

    [Fact]
    public void TestGetBatteryInfo()
    {
        var (bat, charging) = LinuxLaptopStateCollector.GetBatteryInfo(_logger);

        // If battery exists in /sys/class/power_supply, it must be 0..100
        if (bat != -1)
        {
            Assert.InRange(bat, 0, 100);
        }
    }

    [Fact]
    public void TestGetLockState()
    {
        string lockState = LinuxLaptopStateCollector.GetLockState(_logger);
        Assert.NotNull(lockState);
        Assert.Contains(lockState, new[] { "LOCKED", "UNLOCKED", "UNKNOWN" });
    }

    [Fact]
    public void TestGetWallpaper()
    {
        string? path = LinuxLaptopStateCollector.DetectWallpaperPath(_logger);
        var (b64, hash) = LinuxLaptopStateCollector.GetWallpaperThumbnail(_logger);

        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            Assert.NotNull(b64);
            Assert.NotNull(hash);
            Assert.NotEmpty(b64);
            Assert.NotEmpty(hash);

            // Test caching
            var (b64Cached, hashCached) = LinuxLaptopStateCollector.GetWallpaperThumbnail(_logger);
            Assert.Equal(b64, b64Cached);
            Assert.Equal(hash, hashCached);
        }
    }

    [Fact]
    public void TestGetVolumeAndBrightness()
    {
        int vol = LinuxHardwareExecutor.GetSystemVolumeLevel(_logger);
        // -1 means no reachable audio session; anything else must be a real reading.
        Assert.True(vol == -1 || (vol >= 0 && vol <= 100), $"Unexpected volume reading: {vol}");

        int bri = LinuxHardwareExecutor.GetBrightnessLevel(_logger);
        // -1 means no backlight device is present (e.g. headless CI); anything else must be a real reading.
        Assert.True(bri == -1 || (bri >= 0 && bri <= 100), $"Unexpected brightness reading: {bri}");
    }

    [Fact]
    public void TestGetLaptopState()
    {
        LaptopStateFrame state = LinuxLaptopStateCollector.GetLaptopState(_logger);

        Assert.Equal("LAPTOP_STATE", state.Type);
        Assert.True(state.Timestamp > 0);
        Assert.True(state.VolumeLevel == -1 || (state.VolumeLevel >= 0 && state.VolumeLevel <= 100));
        Assert.True(state.BrightnessLevel == -1 || (state.BrightnessLevel >= 0 && state.BrightnessLevel <= 100),
            $"Unexpected brightness state: {state.BrightnessLevel}");
    }

    [Fact]
    public void TestExecuteHardwareCommands()
    {
        string testDir = Path.Combine(Path.GetTempPath(), "tether_hw_test_" + Guid.NewGuid().ToString("N"));
        var config = new LinuxDaemonConfig
        {
            DataDir = testDir,
            RunDir = Path.Combine(testDir, "run"),
            LogDir = Path.Combine(testDir, "log"),
            PamSocketPath = Path.Combine(testDir, "run", "auth.sock")
        };
        Directory.CreateDirectory(config.RunDir);

        try
        {
            using var pamServer = new LinuxPamAuthServer(_logger, config);

            // Unrecognized command returns false
            bool invalid = LinuxHardwareExecutor.ExecuteCommand("some_invalid_cmd_123", _logger, pamServer, out _);
            Assert.False(invalid);

            // Unlock requires an authenticated device fingerprint and arms PAM grant
            bool unlockWithoutFingerprint = LinuxHardwareExecutor.ExecuteCommand("unlock", _logger, pamServer, out _);
            Assert.False(unlockWithoutFingerprint);
            bool unlock = LinuxHardwareExecutor.ExecuteCommand("unlock", _logger, pamServer, out _, deviceFingerprint: "test-phone-fp");
            Assert.True(unlock);

            // Set volume parse
            bool volSet = LinuxHardwareExecutor.ExecuteCommand("set_volume: 42", _logger, pamServer, out int curVol);
            if (volSet)
            {
                Assert.Equal(42, curVol);
            }
        }
        finally
        {
            try { Directory.Delete(testDir, true); } catch { }
        }
    }
}
