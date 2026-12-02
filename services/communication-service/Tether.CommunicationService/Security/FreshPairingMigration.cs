using System;
using System.IO;
using System.Security.Cryptography;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;
using Serilog;
using Tether.Shared.Security;

namespace Tether.CommunicationService.Security;

/// <summary>
/// One-time v1.2.5 machine-wide migration. Removes old Tether trust, saved fallback/vault
/// credentials, plaintext device cache, and the prior Windows identity certificate before
/// the communication service loads any of those stores.
/// </summary>
internal static class FreshPairingMigration
{
    private const int CurrentVersion = 1;
    private const string MigrationKeyPath = @"SOFTWARE\Tether\Security";
    private const string IdentitySubject = "CN=Tether Windows Identity";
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
                foreach (string name in new[]
                {
                    "trust.json",
                    "paired_devices_cache.json"
                })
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

            // This removes the saved vault password and fallback PIN/password payloads while
            // preserving unrelated settings under SOFTWARE\Tether.
            FallbackCredentialStore.PurgeStoredSecrets();

            foreach (StoreLocation location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                using var store = new X509Store(StoreName.My, location);
                store.Open(OpenFlags.ReadWrite);
                var oldCertificates = store.Certificates
                    .Find(X509FindType.FindBySubjectDistinguishedName, IdentitySubject, validOnly: false)
                    .OfType<X509Certificate2>()
                    .ToArray();

                foreach (var certificate in oldCertificates)
                    store.Remove(certificate);
            }

            // Remove both user-scoped and machine-scoped copies of the old TPM CNG key.
            // The new identity will be generated only after this migration completes.
            foreach (CngKeyOpenOptions options in new[] { CngKeyOpenOptions.None, CngKeyOpenOptions.MachineKey })
            {
                if (!CngKey.Exists("TetherWindowsIdentity_TPM", CngProvider.MicrosoftPlatformCryptoProvider, options))
                    continue;
                using var oldKey = CngKey.Open("TetherWindowsIdentity_TPM", CngProvider.MicrosoftPlatformCryptoProvider, options);
                oldKey.Delete();
            }

            migrationKey.SetValue("FreshPairingMigrationVersion", CurrentVersion, RegistryValueKind.DWord);
            migrationKey.Flush();
            Log.Warning("Tether security migration completed: old paired devices, saved vault/fallback credentials, trust caches, and host identity certificates were purged. Fresh pairing and credential entry are required.");
        }
    }
}
