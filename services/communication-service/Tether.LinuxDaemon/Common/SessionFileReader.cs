using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Common;

/// <summary>
/// Reads user-selected files from privileged daemon code. Paths are canonicalized,
/// symlink-free, confined to non-sensitive locations, and (when running as root)
/// read through the active desktop user's session so root privileges are never used
/// to disclose arbitrary host files.
/// </summary>
public static class SessionFileReader
{
    private static readonly string[] ForbiddenPrefixes =
    {
        "/proc", "/sys", "/etc", "/root", "/var/lib/tether", "/var/lib/tether-dev",
        "/var/log/tether", "/var/log/tether-dev", "/run/tether", "/dev"
    };

    public static bool TryNormalizeSafePath(string? rawPath, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(rawPath)) return false;
        string candidate = rawPath.Trim();
        if (!Path.IsPathRooted(candidate) || candidate.Contains('\0')) return false;
        try
        {
            fullPath = Path.GetFullPath(candidate);
        }
        catch { return false; }

        foreach (string prefix in ForbiddenPrefixes)
        {
            if (fullPath == prefix || fullPath.StartsWith(prefix + "/", StringComparison.Ordinal))
                return false;
        }

        return IsSymlinkFree(fullPath);
    }

    public static bool IsSymlinkFree(string fullPath)
    {
        try
        {
            string? current = fullPath;
            while (!string.IsNullOrEmpty(current) && current != "/")
            {
                var info = new FileInfo(current);
                if (info.LinkTarget != null) return false;
                var dirInfo = new DirectoryInfo(current);
                if (dirInfo.LinkTarget != null) return false;
                current = Path.GetDirectoryName(current);
            }
            return true;
        }
        catch { return false; }
    }

    public static bool HasImageMagic(byte[]? data)
    {
        if (data == null || data.Length < 12) return false;
        // PNG
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
            data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
            return true;
        // JPEG
        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return true;
        // WebP
        if (data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
            data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
            return true;
        return false;
    }

    public static bool HasPngMagic(byte[]? data) =>
        data != null && data.Length >= 8 &&
        data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
        data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A;

    public static async Task<byte[]?> ReadBoundedAsync(
        string fullPath,
        int maxBytes,
        LinuxSessionInfo? session,
        ITetherLogger? logger,
        TimeSpan? timeout = null,
        bool requireImageMagic = true)
    {
        if (!TryNormalizeSafePath(fullPath, out string safePath)) return null;
        try
        {
            var info = new FileInfo(safePath);
            if (!info.Exists || info.Length > maxBytes) return null;

            byte[]? data;
            if (PlatformDetection.IsRoot)
            {
                if (session == null) return null;
                var psi = PlatformDetection.CreateSessionProcessInfo(
                    "head",
                    new[] { "-c", (maxBytes + 1).ToString(), "--", safePath },
                    session,
                    redirectOutput: true);
                using var process = Process.Start(psi);
                if (process == null) return null;
                using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
                using var ms = new MemoryStream();
                var stdout = process.StandardOutput.BaseStream;
                byte[] buffer = new byte[8192];
                try
                {
                    while (true)
                    {
                        int read = await stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token);
                        if (read == 0) break;
                        if (ms.Length + read > maxBytes) return null;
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
                data = ms.ToArray();
            }
            else
            {
                data = await File.ReadAllBytesAsync(safePath);
                if (data.Length > maxBytes) return null;
            }

            if (requireImageMagic && !HasImageMagic(data)) return null;
            return data;
        }
        catch (Exception ex)
        {
            logger?.Debug($"SessionFileReader: read rejected ({ex.GetType().Name}).");
            return null;
        }
    }
}
