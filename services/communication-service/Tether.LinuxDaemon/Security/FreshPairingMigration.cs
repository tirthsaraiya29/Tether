using System;
using System.IO;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Security;

/// <summary>
/// One-time v1.2.5 migration that revokes old device trust while preserving current
/// Linux identity and key material used by hybrid-era encrypted stores.
/// </summary>
internal static class FreshPairingMigration
{
    private const int CurrentVersion = 1;
    private static readonly object Gate = new();

    public static void Apply(LinuxDaemonConfig config, ITetherLogger logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);

        lock (Gate)
        {
            config.EnsureDirectories();
            string marker = Path.Combine(config.DataDir, "security-migration.version");
            if (File.Exists(marker) &&
                int.TryParse(File.ReadAllText(marker).Trim(), out int version) &&
                version >= CurrentVersion)
            {
                return;
            }

            string trustFile = Path.Combine(config.DataDir, "trust.json");
            if (File.Exists(trustFile))
            {
                byte[] header = new byte[4];
                using (var stream = File.OpenRead(trustFile))
                {
                    int read = stream.Read(header, 0, header.Length);
                    if (read == 4 && header.AsSpan().SequenceEqual("TLTS"u8))
                    {
                        var trustStore = new LinuxTrustStore(logger, config);
                        trustStore.ClearPreservingWrappingKey();
                        if (!trustStore.IsEmpty)
                            throw new IOException("Could not revoke existing Linux device trust.");
                    }
                    else
                    {
                        // Remove only legacy/unprotected trust material. Keep the current
                        // host identity and shared key-sealing infrastructure untouched.
                        File.Delete(trustFile);
                        string legacyTrustKey = Path.Combine(config.DataDir, "trust.key");
                        if (File.Exists(legacyTrustKey))
                            File.Delete(legacyTrustKey);
                    }
                }
            }

            foreach (string name in new[] { "trust.json.bak", "paired_devices_cache.json", "trust.key.tmp" })
            {
                string path = Path.Combine(config.DataDir, name);
                if (File.Exists(path))
                    File.Delete(path);
            }

            foreach (string pattern in new[] { "trust_*.tmp", "trust.json.*.tmp" })
            {
                foreach (string path in Directory.EnumerateFiles(config.DataDir, pattern))
                    File.Delete(path);
            }

            string tempMarker = marker + ".tmp";
            File.WriteAllText(tempMarker, CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(tempMarker, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempMarker, marker, overwrite: true);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(marker, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            logger.Info("Security storage updated. Previous device trust was revoked; current Linux identity and hybrid-era wrapping/sealing keys were preserved.");
        }
    }
}
