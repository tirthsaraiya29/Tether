using System;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public sealed class TETH_SEC_018_VaultRegistryAclTests
{
    [Fact]
    public void SaveFallbackAuth_ProtectsSecretsKeyAndRoundTripsPayload()
    {
        string rootPath = @"Software\TetherVaultAclTests\" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(rootPath, true);
        Assert.NotNull(root);

        byte[] payload = FallbackCredentialStore.CreatePayloadForTesting("Test-Fallback-Password-91!", FallbackAuthType.Password, FallbackCredentialTestProtector.Wrap);
        try
        {
            Assert.True(FallbackCredentialStore.IsValidProtectedPayloadForTesting(payload, FallbackAuthType.Password, FallbackCredentialTestProtector.Unwrap));
            Assert.False(FallbackCredentialStore.IsValidProtectedPayloadForTesting(payload, FallbackAuthType.Pin, FallbackCredentialTestProtector.Unwrap));

            FallbackCredentialStore.SaveFallbackAuthForTesting(payload, FallbackAuthType.Password, root, FallbackCredentialTestProtector.Unwrap);
            using var vaultRoot = root!.OpenSubKey(FallbackCredentialStore.RootSubKey, false);
            Assert.NotNull(vaultRoot);
            Assert.Equal(2, vaultRoot!.GetValue("VaultDaclVersion"));

            using var secrets = root!.OpenSubKey(FallbackCredentialStore.SecretSubKey, false);
            Assert.NotNull(secrets);
            var security = secrets!.GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);

            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var allowRules = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<RegistryAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow)
                .ToArray();

            Assert.NotEmpty(allowRules);
            Assert.All(allowRules, rule =>
                Assert.True(rule.IdentityReference.Equals(systemSid) || rule.IdentityReference.Equals(adminsSid),
                    $"Unexpected registry allow ACE: {rule.IdentityReference}"));

            var loaded = FallbackCredentialStore.LoadFallbackAuth(root);
            Assert.Equal(FallbackAuthType.Password, loaded.Type);
            Assert.Equal(payload, loaded.Payload);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(payload);
            try { Registry.CurrentUser.DeleteSubKeyTree(rootPath, false); } catch { }
        }
    }

    [Fact]
    public void SaveFallbackAuth_RejectsMalformedOrWrongTypePayload()
    {
        string rootPath = @"Software\TetherVaultAclTests\" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(rootPath, true);
        Assert.NotNull(root);

        Assert.Throws<ArgumentException>(() =>
            FallbackCredentialStore.SaveFallbackAuth(new byte[] { 1, 2, 3 }, FallbackAuthType.Password, root));

        try { Registry.CurrentUser.DeleteSubKeyTree(rootPath, false); } catch { }
    }

    [Fact]
    public void DisableFallbackAuth_RemovesPayloadAndKeepsHardenedAcl()
    {
        string rootPath = @"Software\TetherVaultAclTests\" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(rootPath, true);
        Assert.NotNull(root);

        byte[] payload = FallbackCredentialStore.CreatePayloadForTesting("72914582", FallbackAuthType.Pin, FallbackCredentialTestProtector.Wrap);
        try
        {
            FallbackCredentialStore.SaveFallbackAuthForTesting(payload, FallbackAuthType.Pin, root, FallbackCredentialTestProtector.Unwrap);
            FallbackCredentialStore.DisableFallbackAuth(root);

            var loaded = FallbackCredentialStore.LoadFallbackAuth(root);
            Assert.Equal(FallbackAuthType.None, loaded.Type);
            Assert.Null(loaded.Payload);

            using var secrets = root!.OpenSubKey(FallbackCredentialStore.SecretSubKey, false);
            Assert.NotNull(secrets);
            Assert.True(secrets!.GetAccessControl().AreAccessRulesProtected);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(payload);
            try { Registry.CurrentUser.DeleteSubKeyTree(rootPath, false); } catch { }
        }
    }
    [Fact]
    public void PurgeStoredSecrets_RemovesVaultPasswordAndFallbackCredentials()
    {
        string rootPath = @"Software\TetherVaultAclTests\" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(rootPath, true);
        Assert.NotNull(root);

        byte[] payload = FallbackCredentialStore.CreatePayloadForTesting(
            "Test-Fallback-Password-91!", FallbackAuthType.Password, FallbackCredentialTestProtector.Wrap);
        try
        {
            FallbackCredentialStore.SaveFallbackAuthForTesting(payload, FallbackAuthType.Password, root, FallbackCredentialTestProtector.Unwrap);
            using (var secrets = root!.OpenSubKey(FallbackCredentialStore.SecretSubKey, writable: true))
            {
                Assert.NotNull(secrets);
                secrets!.SetValue("EncryptedPassword", new byte[] { 1, 2, 3, 4 }, RegistryValueKind.Binary);
                secrets.SetValue("FallbackAuthFailedAttempts", 3, RegistryValueKind.DWord);
                secrets.SetValue("FallbackAuthLockoutUntil", 123456L, RegistryValueKind.QWord);
                secrets.SetValue("TargetUserSid", "S-1-5-21-1001", RegistryValueKind.String);
                secrets.SetValue("TargetUsername", "test-user", RegistryValueKind.String);
            }

            FallbackCredentialStore.PurgeStoredSecrets(root);

            var loaded = FallbackCredentialStore.LoadFallbackAuth(root);
            Assert.Equal(FallbackAuthType.None, loaded.Type);
            Assert.Null(loaded.Payload);
            using var purgedSecrets = root!.OpenSubKey(FallbackCredentialStore.SecretSubKey, writable: false);
            Assert.NotNull(purgedSecrets);
            Assert.Null(purgedSecrets!.GetValue("EncryptedPassword"));
            Assert.Null(purgedSecrets.GetValue("TargetUserSid"));
            Assert.Null(purgedSecrets.GetValue("TargetUsername"));
            Assert.Null(purgedSecrets.GetValue("FallbackAuthPayload"));
            Assert.True(purgedSecrets.GetAccessControl().AreAccessRulesProtected);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(payload);
            try { Registry.CurrentUser.DeleteSubKeyTree(rootPath, false); } catch { }
        }
    }

    [Fact]
    public void PurgeLegacyMachineScopeVault_RemovesInheritedDaclMachineSecrets()
    {
        string rootPath = @"Software\TetherVaultAclTests\" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(rootPath, true);
        Assert.NotNull(root);

        try
        {
            using (var legacy = root!.CreateSubKey(@"SOFTWARE\Tether\Secrets", true))
            {
                Assert.NotNull(legacy);
                legacy!.SetValue("EncryptedPassword", new byte[] { 1, 2, 3, 4 }, RegistryValueKind.Binary);
                legacy.SetValue("FallbackAuthPayload", new byte[] { 5, 6, 7, 8 }, RegistryValueKind.Binary);
            }

            Assert.True(FallbackCredentialStore.PurgeLegacyMachineScopeVault(root));
            using var removed = root!.OpenSubKey(@"SOFTWARE\Tether\Secrets", false);
            Assert.Null(removed);
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(rootPath, false); } catch { }
        }
    }
}
