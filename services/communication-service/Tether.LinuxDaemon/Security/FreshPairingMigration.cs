using System;
using System.IO;
using Tether.LinuxDaemon.Config;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Security;

/// <summary>
/// One-time v1.2.5 migration that invalidates all persisted Linux pairing identities and trust.
/// It runs before LinuxIdentity or LinuxTrustStore is created.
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

            string[] staleFiles =
            {
                "identity.pfx",
                "identity.key",
                "identity.pfx.tmp",
                "identity.key.tmp",
                "trust.json",
                "trust.json.bak",
                "trust.key",
                "trust.key.tmp",
                "secret-sealing.key",
                "secret-sealing.key.tmp",
                "paired_devices_cache.json"
            };

            foreach (string name in staleFiles)
            {
                string path = Path.Combine(config.DataDir, name);
                if (File.Exists(path))
                    File.Delete(path);
            }

            foreach (string pattern in new[] { "trust_*.tmp", "trust.json.*.tmp", "identity.*.tmp" })
            {
                foreach (string path in Directory.EnumerateFiles(config.DataDir, pattern))
                    File.Delete(path);
            }

            foreach (string name in staleFiles)
            {
                if (File.Exists(Path.Combine(config.DataDir, name)))
                    throw new IOException($"Fresh-pairing migration could not purge '{name}'.");
            }

            string tempMarker = marker + ".tmp";
            File.WriteAllText(tempMarker, CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(tempMarker, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempMarker, marker, overwrite: true);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(marker, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            logger.Info("Security storage updated. Previous Linux host identity, paired devices, trust backups, and wrapping keys were purged; fresh pairing is required.");
        }
    }
}
