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

        byte[] payload = FallbackCredentialStore.CreatePayload("Test-Fallback-Password-91!", FallbackAuthType.Password);
        try
        {
            Assert.True(FallbackCredentialStore.IsValidProtectedPayload(payload, FallbackAuthType.Password));
            Assert.False(FallbackCredentialStore.IsValidProtectedPayload(payload, FallbackAuthType.Pin));

            FallbackCredentialStore.SaveFallbackAuth(payload, FallbackAuthType.Password, root);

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
    public void PurgeLegacyVault_RemovesInheritedDaclMachineSecrets()
    {
        string rootPath = @"Software\TetherVaultAclTests\" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(rootPath, true);
        Assert.NotNull(root);

        using (var legacy = root!.CreateSubKey(@"SOFTWARE\Tether\Secrets", true))
        {
            Assert.NotNull(legacy);
            legacy!.SetValue("EncryptedPassword", new byte[] { 1, 2, 3, 4 }, RegistryValueKind.Binary);
            legacy.SetValue("FallbackAuthPayload", new byte[] { 5, 6, 7, 8 }, RegistryValueKind.Binary);
        }

        Assert.True(FallbackCredentialStore.PurgeLegacyVault(root));
        using var removed = root!.OpenSubKey(@"SOFTWARE\Tether\Secrets", false);
        Assert.Null(removed);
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

        byte[] payload = FallbackCredentialStore.CreatePayload("Test-Fallback-Pin-7291", FallbackAuthType.Pin);
        try
        {
            FallbackCredentialStore.SaveFallbackAuth(payload, FallbackAuthType.Pin, root);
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

        byte[] payload = FallbackCredentialStore.CreatePayload("Test-Fallback-Password-91!", FallbackAuthType.Password);
        try
        {
            FallbackCredentialStore.SaveFallbackAuth(payload, FallbackAuthType.Password, root);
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

}
