using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Capabilities;

public sealed record LinuxMediaMetadata
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public bool IsPlaying { get; init; }
    public long PositionSeconds { get; init; }
    public long DurationSeconds { get; init; }
    public string? ThumbnailBase64 { get; init; }
}

public static class LinuxMediaController
{
    private const int MaxMetadataBytes = 64 * 1024;
    private const char FieldSeparator = '\u001f';

    public static async Task<bool> ExecuteMediaControlAsync(string action, long? seekSec, ITetherLogger logger)
    {
        if (string.IsNullOrWhiteSpace(action)) return false;
        string act = action.Trim().ToLowerInvariant();

        if (seekSec.HasValue && act == "seek")
        {
            return await RunPlayerctlAsync(
                new[] { "position", Math.Clamp(seekSec.Value, 0, 86_400).ToString(CultureInfo.InvariantCulture) },
                logger);
        }

        string? playerctlCmd = act switch
        {
            "play" => "play",
            "pause" => "pause",
            "play_pause" or "toggle" or "playpause" => "play-pause",
            "next" => "next",
            "previous" or "prev" => "previous",
            "stop" => "stop",
            _ => null
        };

        if (playerctlCmd != null)
        {
            return await RunPlayerctlAsync(new[] { playerctlCmd }, logger);
        }

        return false;
    }

    public static async Task<LinuxMediaMetadata> GetCurrentMetadataAsync(ITetherLogger logger)
    {
        try
        {
            var session = PlatformDetection.GetActiveSessionInfo();
            string format = string.Join(FieldSeparator,
                "{{title}}", "{{artist}}", "{{album}}", "{{status}}", "{{position}}", "{{mpris:length}}", "{{mpris:artUrl}}");
            string? output = await RunPlayerctlCaptureAsync(
                new[] { "metadata", "--format", format }, session, logger);
            if (string.IsNullOrEmpty(output)) return new LinuxMediaMetadata();

            string[] parts = output.Trim('\'', '"', ' ', '\r', '\n').Split(FieldSeparator);
            if (parts.Length < 4) return new LinuxMediaMetadata();

            string title = parts[0];
            string artist = parts[1];
            string album = parts[2];
            bool isPlaying = parts[3].Equals("Playing", StringComparison.OrdinalIgnoreCase);

            long pos = 0;
            if (parts.Length > 4 && double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double posMicros))
                pos = (long)(posMicros / 1_000_000.0);

            long dur = 0;
            if (parts.Length > 5 && double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double durMicros))
                dur = (long)(durMicros / 1_000_000.0);

            string? thumbB64 = null;
            string? artUrl = parts.Length > 6 ? parts[6] : null;
            if (!string.IsNullOrEmpty(artUrl) && artUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                string localPath = Uri.UnescapeDataString(artUrl.Substring(7));
                if (SessionFileReader.TryNormalizeSafePath(localPath, out string safePath))
                {
                    byte[]? art = await SessionFileReader.ReadBoundedAsync(
                        safePath, 1_000_000, session, logger, requireImageMagic: true);
                    if (art != null) thumbB64 = Convert.ToBase64String(art);
                }
            }

            return new LinuxMediaMetadata
            {
                Title = title,
                Artist = artist,
                Album = album,
                IsPlaying = isPlaying,
                PositionSeconds = pos,
                DurationSeconds = dur,
                ThumbnailBase64 = thumbB64
            };
        }
        catch (Exception ex)
        {
            logger.Debug($"LinuxMediaController: Metadata query failed: {ex.Message}");
        }

        return new LinuxMediaMetadata();
    }

    private static async Task<string?> RunPlayerctlCaptureAsync(
        IReadOnlyList<string> args,
        LinuxSessionInfo session,
        ITetherLogger logger)
    {
        try
        {
            var psi = PlatformDetection.CreateSessionProcessInfo("playerctl", args, session, redirectOutput: true);
            using var process = Process.Start(psi);
            if (process == null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var ms = new MemoryStream();
            byte[] buffer = new byte[4096];
            var stdout = process.StandardOutput.BaseStream;
            try
            {
                while (true)
                {
                    int read = await stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token);
                    if (read == 0) break;
                    if (ms.Length + read > MaxMetadataBytes) return null;
                    ms.Write(buffer, 0, read);
                }
                await process.WaitForExitAsync(cts.Token);
            }
            catch
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            if (process.ExitCode != 0) return null;
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (Exception ex)
        {
            logger.Debug($"LinuxMediaController: playerctl query rejected: {ex.Message}");
            return null;
        }
    }

    private static async Task<bool> RunPlayerctlAsync(IReadOnlyList<string> args, ITetherLogger logger)
    {
        try
        {
            var session = PlatformDetection.GetActiveSessionInfo();
            var psi = PlatformDetection.CreateSessionProcessInfo("playerctl", args, session, redirectOutput: false);
            using var process = Process.Start(psi);
            if (process == null) return false;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Exception ex)
        {
            logger.Warning($"LinuxMediaController: playerctl error: {ex.Message}");
            return false;
        }
    }
}
