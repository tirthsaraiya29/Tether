using System;
using System.IO;
using Microsoft.Win32;
using Serilog;
using Tether.Shared.Security;
using Tether.CommunicationService.Trust;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Security;

/// <summary>
/// One-time v1.2.5 machine-wide migration. Revokes previous device trust and saved
/// fallback credentials while preserving the current TPM identity and trust-wrapping key.
/// </summary>
internal static class FreshPairingMigration
{
    private const int CurrentVersion = 1;
    private const string MigrationKeyPath = @"SOFTWARE\TetherMigration\Security";
    private static readonly object Gate = new();

    public static void Apply()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows fresh-pairing migration can only run on Windows.");

        lock (Gate)
        {
            using var migrationKey = Registry.LocalMachine.CreateSubKey(MigrationKeyPath, writable: true)
                ?? throw new IOException("Could not open the Tether security migration registry key.");

            int currentVersion = migrationKey.GetValue("FreshPairingMigrationVersion", 0) is int value
                ? value
                : 0;
            if (currentVersion >= CurrentVersion)
                return;

            string dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Tether");

            if (Directory.Exists(dataDir))
            {
                foreach (string name in new[] { "paired_devices_cache.json" })
                {
                    string path = Path.Combine(dataDir, name);
                    if (File.Exists(path))
                        File.Delete(path);
                }

                foreach (string pattern in new[] { "trust_*.tmp", "trust.json.*.tmp", "trust.json.bak" })
                {
                    foreach (string path in Directory.EnumerateFiles(dataDir, pattern))
                        File.Delete(path);
                }
            }

            // Revoke paired-device trust through the existing TPM-backed storage path.
            // Preserve the TPM wrapping key and current Windows host identity.
            var trustStore = new TrustStore(new SerilogTetherLogger(), dataDir);
            trustStore.Clear();
            string trustPath = Path.Combine(dataDir, "trust.json");
            if (!File.Exists(trustPath) || !WindowsTpmCng.IsTpmWrapped(File.ReadAllBytes(trustPath)))
                throw new IOException("Could not persist the empty TPM-protected Windows trust store.");

            // TrustStore.Save currently logs rather than propagating write failures.
            // Reopen from disk and verify that no previous device records remain before
            // committing the migration marker.
            var persistedTrustStore = new TrustStore(new SerilogTetherLogger(), dataDir);
            if (!persistedTrustStore.IsEmpty)
                throw new IOException("Previous Windows device trust is still present after migration.");

            // Remove saved vault/fallback PIN/password payloads while preserving lockout
            // counters and unrelated settings under SOFTWARE\Tether.
            FallbackCredentialStore.PurgeStoredSecrets();

            migrationKey.SetValue("FreshPairingMigrationVersion", CurrentVersion, RegistryValueKind.DWord);
            migrationKey.Flush();
            Log.Warning("Tether security migration completed: previous paired-device trust and saved fallback credentials were revoked. Existing TPM identity and trust-wrapping keys were preserved; fresh pairing is required.");
        }
    }
}
