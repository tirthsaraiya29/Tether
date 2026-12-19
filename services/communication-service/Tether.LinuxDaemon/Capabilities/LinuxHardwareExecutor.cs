using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Security;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Capabilities;

public static class LinuxHardwareExecutor
{
    public static bool ExecuteCommand(string command, ITetherLogger logger, LinuxPamAuthServer pamServer, out int currentVol, string? deviceFingerprint = null, string? targetUser = null)
    {
        currentVol = -1;
        if (string.IsNullOrWhiteSpace(command)) return false;

        string cmdLower = command.Trim().ToLowerInvariant();
        logger.Info($"LinuxHardwareExecutor: Executing command '{command}'.");

        try
        {
            if (cmdLower == "lock" || cmdLower == "lock_workstation" || cmdLower == "lock_now")
            {
                return LockSession(logger);
            }

            if (cmdLower == "unlock")
            {
                var session = PlatformDetection.GetActiveSessionInfo();
                string? pendingUser = pamServer.GetFirstPendingPromptUser();

                // A client-supplied user is only honoured when it is the active session user or a
                // user currently waiting at a greeter prompt. Never arm root.
                if (!string.IsNullOrEmpty(targetUser) &&
                    !string.Equals(targetUser, session.UserName, StringComparison.Ordinal) &&
                    !string.Equals(targetUser, pendingUser, StringComparison.Ordinal))
                {
                    logger.Warning($"LinuxHardwareExecutor: Refusing unlock grant for unverified target user '{targetUser}'.");
                    return false;
                }

                string user = !string.IsNullOrEmpty(targetUser) ? targetUser
                    : (!string.IsNullOrEmpty(pendingUser) ? pendingUser : session.UserName);
                if (string.IsNullOrEmpty(user) || user == "root")
                {
                    logger.Warning("LinuxHardwareExecutor: Refusing unlock grant without an active non-root session user.");
                    return false;
                }

                if (string.IsNullOrWhiteSpace(deviceFingerprint))
                {
                    logger.Warning("LinuxHardwareExecutor: Refusing unlock grant without an authenticated device fingerprint.");
                    return false;
                }
                string fp = deviceFingerprint.Trim();
                pamServer.ArmUnlockGrant(user, fp, validitySeconds: 20);
                logger.Info($"LinuxHardwareExecutor: Workstation unlock grant armed for user '{user}' from phone '{fp}'.");
                return true;
            }

            if (cmdLower == "sleep" || cmdLower == "suspend")
            {
                return RunSystemctl("suspend", logger);
            }

            if (cmdLower == "hibernate")
            {
                return RunSystemctl("hibernate", logger);
            }

            if (cmdLower == "reboot" || cmdLower == "restart")
            {
                return RunSystemctl("reboot", logger);
            }

            if (cmdLower == "shutdown" || cmdLower == "poweroff" || cmdLower == "halt")
            {
                return RunSystemctl("poweroff", logger);
            }

            // State and telemetry queries
            if (cmdLower is "volume_get" or "get_volume")
            {
                currentVol = GetSystemVolumeLevel(logger);
                return currentVol >= 0;
            }

            if (cmdLower is "brightness_get" or "get_brightness")
            {
                return GetBrightnessLevel(logger) >= 0;
            }

            if (cmdLower is "laptop_state_get" or "get_laptop_state")
            {
                return LinuxLaptopStateCollector.GetLaptopState(logger) != null;
            }

            // Volume controls
            if (cmdLower == "volume_mute" || cmdLower == "vol_mute" || cmdLower == "mute")
            {
                return SetVolumeMuteToggle(logger, out currentVol);
            }

            // Android's master mute toggle uses explicit on/off commands.
            if (cmdLower is "mute_on" or "set_mute_on" or "mute:true" or "mute:1")
            {
                return SetVolumeMute(logger, true, out currentVol);
            }

            if (cmdLower is "mute_off" or "set_mute_off" or "mute:false" or "mute:0")
            {
                return SetVolumeMute(logger, false, out currentVol);
            }

            if (cmdLower == "volume_up" || cmdLower == "vol_up")
            {
                return AdjustVolume(logger, +5, out currentVol);
            }

            if (cmdLower == "volume_down" || cmdLower == "vol_down")
            {
                return AdjustVolume(logger, -5, out currentVol);
            }

            if (cmdLower.StartsWith("set_volume:") || cmdLower.StartsWith("volume_set:") || cmdLower.StartsWith("vol_set:"))
            {
                string valStr = command.Substring(command.IndexOf(':') + 1).Trim();
                if (int.TryParse(valStr, out int targetVol))
                {
                    return SetAbsoluteVolume(logger, targetVol, out currentVol);
                }
            }

            // Brightness controls
            if (cmdLower == "brightness_up" || cmdLower == "bright_up")
            {
                return AdjustBrightness(logger, +10);
            }

            if (cmdLower == "brightness_down" || cmdLower == "bright_down")
            {
                return AdjustBrightness(logger, -10);
            }

            if (cmdLower.StartsWith("set_brightness:") || cmdLower.StartsWith("brightness_set:") || cmdLower.StartsWith("bright_set:"))
            {
                string valStr = command.Substring(command.IndexOf(':') + 1).Trim();
                if (int.TryParse(valStr, out int targetBri))
                {
                    return SetAbsoluteBrightness(logger, targetBri);
                }
            }

            // Panic emergency lock
            if (cmdLower == "panic" || cmdLower == "panic_lock")
            {
                logger.Warning("LinuxHardwareExecutor: Panic lock triggered! Muting audio and locking session.");
                SetVolumeMute(logger, true, out _);
                return LockSession(logger);
            }

            logger.Warning($"LinuxHardwareExecutor: Unrecognized hardware command '{command}'.");
            return false;
        }
        catch (Exception ex)
        {
            logger.Error($"LinuxHardwareExecutor: Command '{command}' threw exception: {ex.Message}");
            return false;
        }
    }

    public static bool LockSession(ITetherLogger logger)
    {
        var session = PlatformDetection.GetActiveSessionInfo();

        // 1. Try loginctl lock-session
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "loginctl",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("lock-session");
            psi.ArgumentList.Add(session.SessionId);
            using var p = Process.Start(psi);
            bool exited = p != null && p.WaitForExit(2000);
            if (!exited && p != null) { try { p.Kill(entireProcessTree: true); } catch { } }
            if (exited && p != null && p.ExitCode == 0)
            {
                logger.Info($"Locked session {session.SessionId} via loginctl.");
                return true;
            }
        }
        catch { }

        // 2. Try lock-sessions global
        try
        {
            var psiAll = new ProcessStartInfo
            {
                FileName = "loginctl",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psiAll.ArgumentList.Add("lock-sessions");
            using var p = Process.Start(psiAll);
            bool exited = p != null && p.WaitForExit(2000);
            if (!exited && p != null) { try { p.Kill(entireProcessTree: true); } catch { } }
            if (exited && p != null && p.ExitCode == 0)
            {
                logger.Info("Locked sessions via loginctl lock-sessions.");
                return true;
            }
        }
        catch { }

        return false;
    }

    /// <summary>
    /// Audio tools talk to the user's PipeWire/PulseAudio daemon, which lives on the session bus
    /// under /run/user/&lt;uid&gt;. The daemon runs as root, so running wpctl/pactl directly would
    /// query root's (empty) session. Run them in the active graphical user's context instead.
    /// </summary>
    private static ProcessStartInfo CreateAudioProcessInfo(string tool, IReadOnlyList<string> args)
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        var psi = PlatformDetection.CreateSessionProcessInfo(tool, args, session, redirectOutput: true);
        string runtimeDir = !string.IsNullOrEmpty(session.XdgRuntimeDir) && session.XdgRuntimeDir.StartsWith('/') &&
                            !session.XdgRuntimeDir.Contains("..", StringComparison.Ordinal)
            ? session.XdgRuntimeDir
            : $"/run/user/{session.Uid}";
        psi.Environment["PULSE_SERVER"] = $"unix:{runtimeDir}/pulse/native";
        return psi;
    }

    /// <summary>Runs an audio tool in the user's session. Returns null when it could not run.</summary>
    private static string? RunAudioTool(string tool, IReadOnlyList<string> args, int timeoutMs, out int exitCode)
    {
        exitCode = -1;
        try
        {
            using var p = Process.Start(CreateAudioProcessInfo(tool, args));
            if (p == null) return null;

            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                // Kill the complete process tree and wait for termination before trying a
                // fallback backend. Otherwise a timed-out wpctl/pactl process can overlap
                // the next mutation and leave the user with a stale or inverted volume state.
                try { p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(); } catch { }
                try { Task.WhenAll(stdoutTask, stderrTask).GetAwaiter().GetResult(); } catch { }
                return null;
            }

            Task.WhenAll(stdoutTask, stderrTask).GetAwaiter().GetResult();
            exitCode = p.ExitCode;
            return stdoutTask.GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    private static string RunProcessWithTimeout(string fileName, string arguments, int timeoutMs = 300)
    {
        var args = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return RunAudioTool(fileName, args, timeoutMs, out _) ?? string.Empty;
    }

    private static bool TryRunAudioMutation(string tool, params string[] args)
    {
        return RunAudioTool(tool, args, 1500, out int exitCode) != null && exitCode == 0;
    }

    /// <summary>Returns 0..100, or -1 when no audio server/session can be queried.</summary>
    public static int GetSystemVolumeLevel(ITetherLogger logger)
    {
        // 1. PipeWire (wpctl)
        string? wpOut = RunAudioTool("wpctl", new[] { "get-volume", "@DEFAULT_AUDIO_SINK@" }, 500, out int wpExit);
        if (wpOut != null && wpExit == 0)
        {
            var match = Regex.Match(wpOut, @"Volume:\s*([0-9\.]+)");
            if (match.Success && double.TryParse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double vol))
            {
                return (int)Math.Round(vol * 100);
            }
        }

        // 2. PulseAudio (pactl)
        string? pactlOut = RunAudioTool("pactl", new[] { "get-sink-volume", "@DEFAULT_SINK@" }, 500, out int pactlExit);
        if (pactlOut != null && pactlExit == 0)
        {
            var match = Regex.Match(pactlOut, @"(\d+)%");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int pct))
            {
                return pct;
            }
        }

        // 3. Direct ALSA (amixer)
        string? amOut = RunAudioTool("amixer", new[] { "get", "Master" }, 300, out int amExit);
        if (amOut != null && amExit == 0)
        {
            var match = Regex.Match(amOut, @"\[(\d+)%\]");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int pct))
            {
                return pct;
            }
        }

        logger.Warning("LinuxHardwareExecutor: Master volume unavailable (no reachable PipeWire/PulseAudio/ALSA session).");
        return -1;
    }

    /// <summary>Returns the mute state, or null when it cannot be determined.</summary>
    public static bool? GetSystemMute(ITetherLogger logger)
    {
        string? wpOut = RunAudioTool("wpctl", new[] { "get-volume", "@DEFAULT_AUDIO_SINK@" }, 500, out int wpExit);
        if (wpOut != null && wpExit == 0)
        {
            return wpOut.Contains("[MUTED]", StringComparison.OrdinalIgnoreCase);
        }

        string? pactlOut = RunAudioTool("pactl", new[] { "get-sink-mute", "@DEFAULT_SINK@" }, 500, out int pactlExit);
        if (pactlOut != null && pactlExit == 0)
        {
            var match = Regex.Match(pactlOut, @"Mute:\s*(yes|no)", RegexOptions.IgnoreCase);
            if (match.Success) return match.Groups[1].Value.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }

        string? amOut = RunAudioTool("amixer", new[] { "get", "Master" }, 300, out int amExit);
        if (amOut != null && amExit == 0)
        {
            if (amOut.Contains("[off]", StringComparison.OrdinalIgnoreCase)) return true;
            if (amOut.Contains("[on]", StringComparison.OrdinalIgnoreCase)) return false;
        }

        return null;
    }

    public static bool SetVolumeMuteToggle(ITetherLogger logger, out int currentVol)
    {
        bool ok = TryRunAudioMutation("wpctl", "set-mute", "@DEFAULT_AUDIO_SINK@", "toggle")
            || TryRunAudioMutation("pactl", "set-sink-mute", "@DEFAULT_SINK@", "toggle")
            || TryRunAudioMutation("amixer", "set", "Master", "toggle");
        currentVol = GetSystemVolumeLevel(logger);
        return ok;
    }

    public static bool SetVolumeMute(ITetherLogger logger, bool mute, out int currentVol)
    {
        string state = mute ? "1" : "0";
        bool ok = TryRunAudioMutation("wpctl", "set-mute", "@DEFAULT_AUDIO_SINK@", state)
            || TryRunAudioMutation("pactl", "set-sink-mute", "@DEFAULT_SINK@", state)
            || TryRunAudioMutation("amixer", "set", "Master", mute ? "mute" : "unmute");
        currentVol = GetSystemVolumeLevel(logger);
        return ok;
    }

    public static bool AdjustVolume(ITetherLogger logger, int delta, out int currentVol)
    {
        int cur = GetSystemVolumeLevel(logger);
        if (cur >= 0)
        {
            return SetAbsoluteVolume(logger, cur + delta, out currentVol);
        }

        // Current level unknown: use the backends' relative steps instead of guessing a base.
        string step = delta >= 0 ? "5%+" : "5%-";
        bool ok = TryRunAudioMutation("wpctl", "set-volume", "@DEFAULT_AUDIO_SINK@", step)
            || TryRunAudioMutation("pactl", "set-sink-volume", "@DEFAULT_SINK@", step);
        currentVol = GetSystemVolumeLevel(logger);
        return ok;
    }

    public static bool SetAbsoluteVolume(ITetherLogger logger, int targetVol, out int currentVol)
    {
        targetVol = Math.Clamp(targetVol, 0, 100);
        string wpctlVol = (targetVol / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        bool ok = TryRunAudioMutation("wpctl", "set-volume", "@DEFAULT_AUDIO_SINK@", wpctlVol)
            || TryRunAudioMutation("pactl", "set-sink-volume", "@DEFAULT_SINK@", $"{targetVol}%")
            || TryRunAudioMutation("amixer", "set", "Master", $"{targetVol}%");

        // Report the level the backend actually holds, never the requested one.
        currentVol = ok ? GetSystemVolumeLevel(logger) : -1;
        return ok;
    }

    public static int GetBrightnessLevel(ITetherLogger logger)
    {
        try
        {
            if (Directory.Exists("/sys/class/backlight"))
            {
                var dir = Directory.GetDirectories("/sys/class/backlight").FirstOrDefault();
                if (dir != null)
                {
                    string curFile = Path.Combine(dir, "brightness");
                    string maxFile = Path.Combine(dir, "max_brightness");
                    if (File.Exists(curFile) && File.Exists(maxFile))
                    {
                        if (double.TryParse(File.ReadAllText(curFile).Trim(), out double cur) &&
                            double.TryParse(File.ReadAllText(maxFile).Trim(), out double max) && max > 0)
                        {
                            return (int)Math.Round((cur / max) * 100);
                        }
                    }
                }
            }
        }
        catch { }

        return -1;
    }

    public static bool AdjustBrightness(ITetherLogger logger, int delta)
    {
        int cur = GetBrightnessLevel(logger);
        if (cur < 0) cur = 50;
        return SetAbsoluteBrightness(logger, Math.Clamp(cur + delta, 0, 100));
    }

    public static bool SetAbsoluteBrightness(ITetherLogger logger, int percent)
    {
        percent = Math.Clamp(percent, 1, 100);

        try
        {
            if (Directory.Exists("/sys/class/backlight"))
            {
                var dir = Directory.GetDirectories("/sys/class/backlight").FirstOrDefault();
                if (dir != null)
                {
                    string maxFile = Path.Combine(dir, "max_brightness");
                    string curFile = Path.Combine(dir, "brightness");
                    if (File.Exists(maxFile) && double.TryParse(File.ReadAllText(maxFile).Trim(), out double max) && max > 0)
                    {
                        long targetRaw = (long)Math.Round((percent / 100.0) * max);
                        File.WriteAllText(curFile, targetRaw.ToString());
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.Debug($"Direct backlight write error: {ex.Message}");
        }

        // Try brightnessctl if installed
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "brightnessctl",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add("set");
            psi.ArgumentList.Add($"{percent}%");
            using var p = Process.Start(psi);
            bool exited = p != null && p.WaitForExit(1000);
            if (!exited && p != null) { try { p.Kill(entireProcessTree: true); } catch { } }
            return exited && p != null && p.ExitCode == 0;
        }
        catch { }

        return false;
    }

    private static bool RunSystemctl(string action, ITetherLogger logger)
    {
        if (action is not ("suspend" or "hibernate" or "reboot" or "poweroff"))
        {
            logger.Warning($"LinuxHardwareExecutor: Disallowed systemctl action '{action}'.");
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "systemctl",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(action);
            using var p = Process.Start(psi);
            bool exited = p != null && p.WaitForExit(3000);
            if (!exited && p != null) { try { p.Kill(entireProcessTree: true); } catch { } }
            return exited && p != null && p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            logger.Error($"Failed running systemctl {action}: {ex.Message}");
            return false;
        }
    }

    public static List<LinuxAudioDeviceInfo> GetAudioDevices(ITetherLogger logger)
    {
        var list = new List<LinuxAudioDeviceInfo>();

        // 1. Try wpctl status
        string wpOut = RunProcessWithTimeout("wpctl", "status", 1000);
        if (!string.IsNullOrWhiteSpace(wpOut))
        {
            bool inSinks = false;
            bool inSources = false;
            bool inVideo = false;
            using var reader = new StringReader(wpOut);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                string trimmed = line.Trim();
                if (trimmed.Equals("Audio", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("Audio:", StringComparison.OrdinalIgnoreCase))
                {
                    inVideo = false;
                    inSinks = false;
                    inSources = false;
                    continue;
                }
                if (trimmed.StartsWith("Video", StringComparison.OrdinalIgnoreCase))
                {
                    inVideo = true;
                    inSinks = false;
                    inSources = false;
                    continue;
                }
                if (trimmed.Contains("Sinks:"))
                {
                    inSinks = !inVideo;
                    inSources = false;
                    continue;
                }
                if (trimmed.Contains("Sources:"))
                {
                    inSinks = false;
                    inSources = !inVideo;
                    continue;
                }
                if (trimmed.Contains("Filters:") || trimmed.Contains("Streams:") || trimmed.Contains("Video:") || trimmed.Contains("Settings:"))
                {
                    inSinks = false;
                    inSources = false;
                    if (trimmed.Contains("Settings:", StringComparison.OrdinalIgnoreCase))
                        inVideo = false;
                    continue;
                }

                if (inSinks || inSources)
                {
                    var match = Regex.Match(line, @"(\*?)\s*(\d+)\.\s+([^\[\n\r]+?)(?:\s+\[.*\])?$");
                    if (match.Success)
                    {
                        bool isDef = match.Groups[1].Value.Contains('*');
                        string id = match.Groups[2].Value.Trim();
                        string name = match.Groups[3].Value.Trim();
                        if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                        {
                            list.Add(new LinuxAudioDeviceInfo
                            {
                                Id = id,
                                Name = name,
                                IsDefault = isDef,
                                IsInput = inSources
                            });
                        }
                    }
                }
            }
        }

        if (list.Count > 0) return list;

        // 2. Fallback to pactl
        try
        {
            string defaultSink = RunProcessWithTimeout("pactl", "get-default-sink", 500).Trim();
            string sinksOut = RunProcessWithTimeout("pactl", "list short sinks", 500);
            if (!string.IsNullOrWhiteSpace(sinksOut))
            {
                foreach (var line in sinksOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split('\t');
                    if (parts.Length >= 2)
                    {
                        string id = parts[0].Trim();
                        string name = parts[1].Trim();
                        list.Add(new LinuxAudioDeviceInfo
                        {
                            Id = id,
                            Name = name,
                            IsDefault = !string.IsNullOrEmpty(defaultSink) && (name == defaultSink || id == defaultSink),
                            IsInput = false
                        });
                    }
                }
            }

            string defaultSource = RunProcessWithTimeout("pactl", "get-default-source", 500).Trim();
            string sourcesOut = RunProcessWithTimeout("pactl", "list short sources", 500);
            if (!string.IsNullOrWhiteSpace(sourcesOut))
            {
                foreach (var line in sourcesOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split('\t');
                    if (parts.Length >= 2)
                    {
                        string id = parts[0].Trim();
                        string name = parts[1].Trim();
                        if (name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase)) continue;

                        list.Add(new LinuxAudioDeviceInfo
                        {
                            Id = id,
                            Name = name,
                            IsDefault = !string.IsNullOrEmpty(defaultSource) && (name == defaultSource || id == defaultSource),
                            IsInput = true
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.Warning($"LinuxHardwareExecutor: Failed enumerating audio devices via pactl fallback: {ex.Message}");
        }

        return list;
    }

    private static readonly Regex SafeDeviceId = new(@"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$", RegexOptions.Compiled);

    public static bool SetDefaultAudioDevice(string deviceId, bool isInput, ITetherLogger logger)
    {
        // The id is client-supplied; reject anything that could become an extra CLI argument.
        if (string.IsNullOrWhiteSpace(deviceId) || !SafeDeviceId.IsMatch(deviceId)) return false;

        string subCmd = isInput ? "set-default-source" : "set-default-sink";
        return TryRunAudioMutation("wpctl", "set-default", deviceId)
            || TryRunAudioMutation("pactl", subCmd, "--", deviceId);
    }

    /// <summary>Returns gain 0..100 and mute state, or (-1, false) when unavailable.</summary>
    public static (int gain, bool isMuted) GetMicrophoneState(ITetherLogger logger)
    {
        string? wpOut = RunAudioTool("wpctl", new[] { "get-volume", "@DEFAULT_AUDIO_SOURCE@" }, 500, out int wpExit);
        if (wpOut != null && wpExit == 0)
        {
            bool isMuted = wpOut.Contains("[MUTED]", StringComparison.OrdinalIgnoreCase);
            var match = Regex.Match(wpOut, @"Volume:\s*([0-9\.]+)");
            if (match.Success && double.TryParse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double vol))
            {
                return ((int)Math.Round(vol * 100), isMuted);
            }
        }

        string? pactlOut = RunAudioTool("pactl", new[] { "get-source-volume", "@DEFAULT_SOURCE@" }, 500, out int pactlExit);
        if (pactlOut != null && pactlExit == 0)
        {
            bool isMuted = false;
            string? muteOut = RunAudioTool("pactl", new[] { "get-source-mute", "@DEFAULT_SOURCE@" }, 500, out int muteExit);
            if (muteOut != null && muteExit == 0)
            {
                var muteMatch = Regex.Match(muteOut, @"Mute:\s*(yes|no)", RegexOptions.IgnoreCase);
                if (muteMatch.Success) isMuted = muteMatch.Groups[1].Value.Equals("yes", StringComparison.OrdinalIgnoreCase);
            }
            var match = Regex.Match(pactlOut, @"(\d+)%");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int pct))
            {
                return (pct, isMuted);
            }
        }

        string? amOut = RunAudioTool("amixer", new[] { "get", "Capture" }, 300, out int amExit);
        if (amOut != null && amExit == 0)
        {
            bool isMuted = amOut.Contains("[off]", StringComparison.OrdinalIgnoreCase);
            var match = Regex.Match(amOut, @"\[(\d+)%\]");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int pct))
            {
                return (pct, isMuted);
            }
        }

        logger.Warning("LinuxHardwareExecutor: Microphone state unavailable (no reachable audio session).");
        return (-1, false);
    }

    public static bool SetMicrophoneState(int gain, bool? mute, ITetherLogger logger)
    {
        bool success = true;

        if (mute.HasValue)
        {
            string state = mute.Value ? "1" : "0";
            success = TryRunAudioMutation("wpctl", "set-mute", "@DEFAULT_AUDIO_SOURCE@", state)
                || TryRunAudioMutation("pactl", "set-source-mute", "@DEFAULT_SOURCE@", state)
                || TryRunAudioMutation("amixer", "set", "Capture", mute.Value ? "mute" : "unmute");
        }

        if (gain >= 0)
        {
            int clamped = Math.Clamp(gain, 0, 100);
            string wpctlVol = (clamped / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            bool gainOk = TryRunAudioMutation("wpctl", "set-volume", "@DEFAULT_AUDIO_SOURCE@", wpctlVol)
                || TryRunAudioMutation("pactl", "set-source-volume", "@DEFAULT_SOURCE@", $"{clamped}%")
                || TryRunAudioMutation("amixer", "set", "Capture", $"{clamped}%");
            success = success && gainOk;
        }

        return success;
    }

    public static List<LinuxAppAudioSession> GetAppAudioSessions(ITetherLogger logger)
    {
        var sessions = new List<LinuxAppAudioSession>();
        string pactlOut = RunProcessWithTimeout("pactl", "list sink-inputs", 1000);
        if (!string.IsNullOrWhiteSpace(pactlOut))
        {
            var blocks = pactlOut.Split("Sink Input #", StringSplitOptions.RemoveEmptyEntries);
            foreach (var block in blocks)
            {
                var lines = block.Split('\n');
                if (lines.Length == 0) continue;
                string id = lines[0].Trim();
                if (string.IsNullOrEmpty(id) || !char.IsDigit(id[0])) continue;

                int pid = 0;
                string appName = "Application";
                int vol = 100;
                bool isMuted = false;

                foreach (var rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("Mute:", StringComparison.OrdinalIgnoreCase))
                    {
                        isMuted = line.Contains("yes", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (line.StartsWith("Volume:", StringComparison.OrdinalIgnoreCase))
                    {
                        var vMatch = Regex.Match(line, @"(\d+)%");
                        if (vMatch.Success && int.TryParse(vMatch.Groups[1].Value, out int pv))
                        {
                            vol = pv;
                        }
                    }
                    else if (line.Contains("application.name =", StringComparison.OrdinalIgnoreCase))
                    {
                        var nMatch = Regex.Match(line, @"=\s*""([^""]+)""");
                        if (nMatch.Success) appName = nMatch.Groups[1].Value;
                    }
                    else if (line.Contains("application.process.id =", StringComparison.OrdinalIgnoreCase))
                    {
                        var pMatch = Regex.Match(line, @"=\s*""?(\d+)""?");
                        if (pMatch.Success && int.TryParse(pMatch.Groups[1].Value, out int parsedPid))
                        {
                            pid = parsedPid;
                        }
                    }
                }

                sessions.Add(new LinuxAppAudioSession
                {
                    Id = id,
                    Pid = pid,
                    ProcessName = appName,
                    VolumePercent = vol,
                    IsMuted = isMuted
                });
            }
        }

        if (sessions.Count > 0) return sessions;

        // PipeWire-only/Flatpak hosts may not expose PulseAudio sink inputs to pactl.
        // Fall back to wpctl's Audio Streams section and per-node volume state.
        string? wpStatus = RunAudioTool("wpctl", new[] { "status" }, 1200, out int wpExit);
        if (wpStatus == null || wpExit != 0) return sessions;

        bool inAudio = false;
        bool inStreams = false;
        foreach (string rawLine in wpStatus.Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Equals("Audio", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("Audio:", StringComparison.OrdinalIgnoreCase))
            {
                inAudio = true;
                inStreams = false;
                continue;
            }
            if (trimmed.StartsWith("Video", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("Settings", StringComparison.OrdinalIgnoreCase))
            {
                inAudio = false;
                inStreams = false;
                continue;
            }
            if (!inAudio) continue;
            if (trimmed.Contains("Streams:", StringComparison.OrdinalIgnoreCase))
            {
                inStreams = true;
                continue;
            }
            if (inStreams && (trimmed.Contains("Sinks:") || trimmed.Contains("Sources:") ||
                              trimmed.Contains("Devices:") || trimmed.Contains("Filters:")))
            {
                inStreams = false;
                continue;
            }
            if (!inStreams) continue;

            var nodeMatch = Regex.Match(trimmed, @"^(\d+)\.\s+(.+?)(?:\s+\[.*\])?$");
            if (!nodeMatch.Success) continue;
            string nodeId = nodeMatch.Groups[1].Value;
            string nodeName = nodeMatch.Groups[2].Value.Trim();
            if (string.IsNullOrEmpty(nodeId) || string.IsNullOrEmpty(nodeName)) continue;
            if (sessions.Any(s => s.Id == nodeId)) continue;

            int volumePercent = 100;
            bool muted = false;
            string? volumeOut = RunAudioTool("wpctl", new[] { "get-volume", nodeId }, 500, out int volExit);
            if (volumeOut != null && volExit == 0)
            {
                muted = volumeOut.Contains("[MUTED]", StringComparison.OrdinalIgnoreCase);
                var vMatch = Regex.Match(volumeOut, @"Volume:\s*([0-9\.]+)");
                if (vMatch.Success && double.TryParse(vMatch.Groups[1].Value,
                        System.Globalization.CultureInfo.InvariantCulture, out double parsedVol))
                    volumePercent = (int)Math.Round(parsedVol * 100);
            }

            int pid = 0;
            string? inspectOut = RunAudioTool("wpctl", new[] { "inspect", nodeId }, 500, out int inspectExit);
            if (inspectOut != null && inspectExit == 0)
            {
                var pMatch = Regex.Match(inspectOut, @"application\.process\.id\s*=\s*""?(\d+)""?");
                if (pMatch.Success) int.TryParse(pMatch.Groups[1].Value, out pid);
            }

            sessions.Add(new LinuxAppAudioSession
            {
                Id = nodeId,
                Pid = pid,
                ProcessName = nodeName,
                VolumePercent = Math.Clamp(volumePercent, 0, 150),
                IsMuted = muted
            });
        }

        return sessions;
    }

    private static readonly Regex SinkInputIndex = new(@"^[0-9]{1,10}$", RegexOptions.Compiled);

    /// <summary>Maps an application process id to its pactl sink-input index.</summary>
    private static string? ResolveSinkInputForPid(string pidText)
    {
        // PipeWire/Flatpak streams may report pid 0 (or map directly by node id).
        if (!int.TryParse(pidText, out int pid) || pid < 0) return null;

        string? pactlOut = RunAudioTool("pactl", new[] { "list", "sink-inputs" }, 1000, out int exitCode);
        if (pactlOut == null || exitCode != 0) return null;

        foreach (var block in pactlOut.Split("Sink Input #", StringSplitOptions.RemoveEmptyEntries))
        {
            string id = block.Split('\n')[0].Trim();
            if (!SinkInputIndex.IsMatch(id)) continue;
            if (pid == 0)
            {
                if (block.Contains("application.process.id = \"0\"", StringComparison.Ordinal) ||
                    !block.Contains("application.process.id =", StringComparison.Ordinal))
                    return id;
                continue;
            }
            if (block.Contains($"application.process.id = \"{pid}\"", StringComparison.Ordinal))
            {
                return id;
            }
        }
        return null;
    }

    private static string? ResolveAppSinkInput(string idOrPid, bool isPid)
    {
        if (!isPid) return SinkInputIndex.IsMatch(idOrPid) ? idOrPid : null;
        return ResolveSinkInputForPid(idOrPid);
    }

    public static bool SetAppVolume(string idOrPid, int volumePercent, ITetherLogger logger, bool isPid = false)
    {
        string? sinkInput = ResolveAppSinkInput(idOrPid, isPid);
        if (sinkInput == null)
        {
            logger.Warning($"SetAppVolume: no sink-input for {(isPid ? "pid" : "id")} '{idOrPid}'.");
            return false;
        }

        int vol = Math.Clamp(volumePercent, 0, 150);
        string wpctlVol = (vol / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return TryRunAudioMutation("pactl", "set-sink-input-volume", sinkInput, $"{vol}%") ||
               TryRunAudioMutation("wpctl", "set-volume", sinkInput, wpctlVol);
    }

    public static bool SetAppMute(string idOrPid, bool mute, ITetherLogger logger, bool isPid = false)
    {
        string? sinkInput = ResolveAppSinkInput(idOrPid, isPid);
        if (sinkInput == null)
        {
            logger.Warning($"SetAppMute: no sink-input for {(isPid ? "pid" : "id")} '{idOrPid}'.");
            return false;
        }

        return TryRunAudioMutation("pactl", "set-sink-input-mute", sinkInput, mute ? "1" : "0") ||
               TryRunAudioMutation("wpctl", "set-mute", sinkInput, mute ? "1" : "0");
    }
}

public sealed class LinuxAudioDeviceInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public bool IsInput { get; set; }
}

public sealed class LinuxAppAudioSession
{
    public string Id { get; set; } = string.Empty;
    public int Pid { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public int VolumePercent { get; set; } = 100;
    public bool IsMuted { get; set; }
}
