using System;
using System.IO;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Security;

/// <summary>
/// One-time v2.0.0 migration that revokes old device trust while preserving current Linux identity
/// and hybrid-era wrapping/sealing keys.
/// </summary>
internal static class FreshPairingMigration
{
    private const int CurrentVersion = 2;
    private static readonly object Gate = new();

    private static bool IsSymlink(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            var fi = new FileInfo(path);
            var di = new DirectoryInfo(path);
            return fi.LinkTarget != null || di.LinkTarget != null ||
                   (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch { return true; }
    }

    private static void DeleteFileSafely(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        if (IsSymlink(path))
            throw new IOException($"Refusing to follow symbolic link during migration: {path}");
        if (Directory.Exists(path)) throw new IOException($"Unexpected directory during migration: {path}");
        File.Delete(path);
    }

    public static void Apply(LinuxDaemonConfig config, ITetherLogger logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);

        lock (Gate)
        {
            config.EnsureDirectories();
            string marker = Path.Combine(config.DataDir, "security-migration.version");
            if (File.Exists(marker))
            {
                if (IsSymlink(marker))
                    throw new IOException("Migration marker must not be a symbolic link.");
                if (int.TryParse(File.ReadAllText(marker).Trim(), out int version) && version >= CurrentVersion)
                    return;
            }

            foreach (string trustName in new[] { "trust.json", "trust.dev.json" })
            {
                string trustFile = Path.Combine(config.DataDir, trustName);
                if (!File.Exists(trustFile)) continue;
                if (IsSymlink(trustFile))
                    throw new IOException($"Refusing to migrate linked trust file: {trustFile}");

                byte[] header = new byte[4];
                using (var stream = File.OpenRead(trustFile))
                {
                    int read = stream.Read(header, 0, header.Length);
                    bool isCurrent = read == 4 && header.AsSpan().SequenceEqual("TLTS"u8);
                    if (isCurrent)
                    {
                        stream.Dispose();
                        string expectedProfile = trustName == "trust.dev.json" ? "development" : "production";
                        var trustStore = new LinuxTrustStore(logger, config, expectedProfile);
                        trustStore.ClearPreservingWrappingKey();
                        if (!trustStore.IsEmpty)
                            throw new IOException("Could not revoke existing Linux device trust.");
                    }
                    else
                    {
                        stream.Dispose();
                        DeleteFileSafely(trustFile);
                        string trustKeyName = trustName == "trust.dev.json" ? "trust.dev.key" : "trust.key";
                        DeleteFileSafely(Path.Combine(config.DataDir, trustKeyName));
                    }
                }
            }

            foreach (string name in new[]
                     {
                         "trust.json.bak", "trust.dev.json.bak", "paired_devices_cache.json",
                         "trust.key.tmp", "trust.dev.key.tmp"
                     })
            {
                string path = Path.Combine(config.DataDir, name);
                if (File.Exists(path) || Directory.Exists(path) || IsSymlink(path))
                    DeleteFileSafely(path);
            }

            if (Directory.Exists(config.DataDir))
            {
                foreach (string pattern in new[] { "trust_*.tmp", "trust.json.*.tmp", "trust.dev.json.*.tmp" })
                {
                    foreach (string path in Directory.EnumerateFiles(config.DataDir, pattern))
                        DeleteFileSafely(path);
                }
            }

            string tempMarker = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.WriteThrough
                };
                if (OperatingSystem.IsLinux())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var stream = new FileStream(tempMarker, options))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                if (OperatingSystem.IsLinux())
                    File.SetUnixFileMode(tempMarker, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                if (File.Exists(marker) && IsSymlink(marker))
                    throw new IOException("Migration marker must not be a symbolic link.");
                File.Move(tempMarker, marker, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tempMarker)) File.Delete(tempMarker); } catch { }
            }

            logger.Info("Security storage updated. Previous device trust was revoked; current Linux identity and hybrid-era wrapping/sealing keys were preserved.");
        }
    }
}
