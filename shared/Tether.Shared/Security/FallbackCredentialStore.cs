using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Tether.Shared.Security;

public enum FallbackAuthType : uint
{
    None = 0,
    Pin = 1,
    Password = 2
}

// Backward compatibility alias
public enum MasterAuthType : uint
{
    None = 0,
    Pin = 1,
    Password = 2
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class FallbackCredentialStore
{
    public const string SecretSubKey = @"SOFTWARE\Tether\CredentialProvider\Secrets";
    public const string RootSubKey = @"SOFTWARE\Tether\CredentialProvider";
    public static readonly byte[] SystemBoundEntropy = "Tether_System_Bound_Vault_v1"u8.ToArray();
    public static readonly byte[] Magic = "TMAP"u8.ToArray(); // Tether Mode Auth Payload

    public static byte[] CreatePayload(string credential, FallbackAuthType type)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        const int iterations = 100_000;
        byte[] credUtf8 = Encoding.UTF8.GetBytes(credential);

        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            credUtf8,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32
        );
        CryptographicOperations.ZeroMemory(credUtf8);

        // Raw payload layout:
        // Offset 0..3:  Magic (4 bytes) "TMAP"
        // Offset 4:     Type (1 byte: 1=Pin, 2=Password)
        // Offset 5:     SaltLen (1 byte: 16)
        // Offset 6..21: Salt (16 bytes)
        // Offset 22..25: Iterations (4 bytes LE: 100,000)
        // Offset 26:    HashLen (1 byte: 32)
        // Offset 27..58: Hash (32 bytes)
        byte[] raw = new byte[4 + 1 + 1 + 16 + 4 + 1 + 32];
        Buffer.BlockCopy(Magic, 0, raw, 0, 4);
        raw[4] = (byte)type;
        raw[5] = 16;
        Buffer.BlockCopy(salt, 0, raw, 6, 16);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(22, 4), iterations);
        raw[26] = 32;
        Buffer.BlockCopy(hash, 0, raw, 27, 32);

        CryptographicOperations.ZeroMemory(hash);

        // Protect with DPAPI local machine scope using system bound entropy
        byte[] protectedBlob = ProtectedData.Protect(
            raw,
            SystemBoundEntropy,
            DataProtectionScope.LocalMachine
        );

        CryptographicOperations.ZeroMemory(raw);
        return protectedBlob;
    }

    public static bool VerifyPayload(string credential, byte[] protectedPayload, FallbackAuthType expectedType)
    {
        byte[]? raw = null;
        try
        {
            raw = ProtectedData.Unprotect(
                protectedPayload,
                SystemBoundEntropy,
                DataProtectionScope.LocalMachine
            );

            if (raw.Length < 59) return false;
            if (!raw.AsSpan(0, 4).SequenceEqual(Magic)) return false;

            byte type = raw[4];
            if (expectedType != FallbackAuthType.None && type != (byte)expectedType) return false;

            byte saltLen = raw[5];
            if (saltLen != 16) return false;
            byte[] salt = raw.AsSpan(6, 16).ToArray();

            int iterations = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(22, 4));
            if (iterations < 1000 || iterations > 2_000_000) return false;

            byte hashLen = raw[26];
            if (hashLen != 32) return false;
            byte[] storedHash = raw.AsSpan(27, 32).ToArray();

            byte[] credUtf8 = Encoding.UTF8.GetBytes(credential);
            byte[] computedHash = Rfc2898DeriveBytes.Pbkdf2(
                credUtf8,
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                32
            );
            CryptographicOperations.ZeroMemory(credUtf8);

            bool matches = CryptographicOperations.FixedTimeEquals(computedHash, storedHash);

            CryptographicOperations.ZeroMemory(computedHash);
            CryptographicOperations.ZeroMemory(storedHash);
            return matches;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (raw != null) CryptographicOperations.ZeroMemory(raw);
        }
    }

    private static RegistrySecurity CreateSecretsSecurity()
    {
        var security = new RegistrySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.AddAccessRule(new RegistryAccessRule(systemSid, RegistryRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new RegistryAccessRule(adminsSid, RegistryRights.FullControl, AccessControlType.Allow));
        return security;
    }

    public static void EnsureVaultRegistryProtection(RegistryKey? rootKey = null)
    {
        var hive = rootKey ?? Registry.LocalMachine;
        using var cpKey = hive.CreateSubKey(RootSubKey, true)
            ?? throw new IOException("Could not open the Tether credential-provider registry root.");
        var security = CreateSecretsSecurity();
        using var secretsKey = cpKey.CreateSubKey("Secrets", RegistryKeyPermissionCheck.ReadWriteSubTree, security)
            ?? throw new IOException("Could not create the protected Tether Secrets registry key.");
        secretsKey.SetAccessControl(security);
        cpKey.SetValue("VaultDaclVersion", 2, RegistryValueKind.DWord);
    }

    public static bool PurgeLegacyVault(RegistryKey? rootKey = null)
    {
        var hive = rootKey ?? Registry.LocalMachine;
        const string legacyPath = @"SOFTWARE\Tether\Secrets";
        bool containedSensitivePayload = false;
        using (var existing = hive.OpenSubKey(legacyPath, false))
        {
            if (existing == null) return false;
            foreach (string valueName in existing.GetValueNames())
            {
                if (string.Equals(valueName, "EncryptedPassword", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(valueName, "FallbackAuthPayload", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(valueName, "MasterAuthPayload", StringComparison.OrdinalIgnoreCase))
                {
                    containedSensitivePayload = true;
                    break;
                }
            }
        }

        // Restrict the legacy key before deletion; never copy machine-scope DPAPI blobs
        // from this inherited-DACL location into the replacement vault.
        var security = CreateSecretsSecurity();
        using (var legacy = hive.CreateSubKey(legacyPath, RegistryKeyPermissionCheck.ReadWriteSubTree, security))
        {
            if (legacy == null) return false;
            legacy.SetAccessControl(security);
        }

        hive.DeleteSubKeyTree(legacyPath, throwOnMissingSubKey: false);
        return containedSensitivePayload;
    }

    public static bool IsValidProtectedPayload(byte[]? protectedPayload, FallbackAuthType expectedType)
    {
        byte[]? raw = null;
        try
        {
            if (protectedPayload == null || protectedPayload.Length == 0 ||
                (expectedType != FallbackAuthType.Pin && expectedType != FallbackAuthType.Password))
                return false;
            raw = ProtectedData.Unprotect(protectedPayload, SystemBoundEntropy, DataProtectionScope.LocalMachine);
            if (raw.Length != 59 || !raw.AsSpan(0, 4).SequenceEqual(Magic)) return false;
            if (raw[4] != (byte)expectedType || raw[5] != 16 || raw[26] != 32) return false;
            int iterations = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(22, 4));
            return iterations >= 100_000 && iterations <= 2_000_000;
        }
        catch { return false; }
        finally { if (raw != null) CryptographicOperations.ZeroMemory(raw); }
    }

    public static void SaveFallbackAuth(byte[] protectedPayload, FallbackAuthType type, RegistryKey? rootKey = null)
    {
        if (type != FallbackAuthType.None && !IsValidProtectedPayload(protectedPayload, type))
            throw new ArgumentException("Fallback authentication payload is invalid or does not match its declared type.", nameof(protectedPayload));

        var hklm = rootKey ?? Registry.LocalMachine;
        using var cpKey = hklm.CreateSubKey(RootSubKey, true)
            ?? throw new IOException("Could not open the Tether credential-provider registry root.");
        cpKey.SetValue("VaultDaclVersion", 2, RegistryValueKind.DWord);
        cpKey.SetValue("FallbackAuthType", (int)type, RegistryValueKind.DWord);
        cpKey.SetValue("MasterAuthType", (int)type, RegistryValueKind.DWord);

        var security = CreateSecretsSecurity();
        using var secretsKey = cpKey.CreateSubKey("Secrets", RegistryKeyPermissionCheck.ReadWriteSubTree, security)
            ?? throw new IOException("Could not create the protected Tether Secrets registry key.");
        secretsKey.SetAccessControl(security);

        if (type == FallbackAuthType.None)
        {
            try { secretsKey.DeleteValue("FallbackAuthPayload", false); } catch { }
            try { secretsKey.DeleteValue("MasterAuthPayload", false); } catch { }
        }
        else
        {
            secretsKey.SetValue("FallbackAuthPayload", protectedPayload, RegistryValueKind.Binary);
            secretsKey.SetValue("MasterAuthPayload", protectedPayload, RegistryValueKind.Binary);
        }

        secretsKey.SetValue("FallbackAuthType", (int)type, RegistryValueKind.DWord);
        secretsKey.SetValue("FallbackAuthFailedAttempts", 0, RegistryValueKind.DWord);
        secretsKey.SetValue("FallbackAuthLockoutUntil", 0L, RegistryValueKind.QWord);
        secretsKey.SetValue("MasterAuthType", (int)type, RegistryValueKind.DWord);
        secretsKey.SetValue("MasterAuthFailedAttempts", 0, RegistryValueKind.DWord);
        secretsKey.SetValue("MasterAuthLockoutUntil", 0L, RegistryValueKind.QWord);
    }

    public static void DisableFallbackAuth(RegistryKey? rootKey = null) =>
        SaveFallbackAuth(Array.Empty<byte>(), FallbackAuthType.None, rootKey);

    /// <summary>
    /// Purges every Tether-managed saved credential under the protected Secrets key,
    /// including the saved vault password and fallback PIN/password payloads.
    /// Unrelated registry settings under the Tether root are preserved.
    /// </summary>
    public static void PurgeStoredSecrets(RegistryKey? rootKey = null)
    {
        var hklm = rootKey ?? Registry.LocalMachine;
        using var cpKey = hklm.CreateSubKey(RootSubKey, true)
            ?? throw new IOException("Could not open the Tether credential-provider registry root.");

        cpKey.SetValue("FallbackAuthType", (int)FallbackAuthType.None, RegistryValueKind.DWord);
        cpKey.SetValue("MasterAuthType", (int)MasterAuthType.None, RegistryValueKind.DWord);
        cpKey.DeleteValue("FallbackAuthPayload", throwOnMissingValue: false);
        cpKey.DeleteValue("MasterAuthPayload", throwOnMissingValue: false);

        var security = CreateSecretsSecurity();
        using var secretsKey = cpKey.CreateSubKey("Secrets", RegistryKeyPermissionCheck.ReadWriteSubTree, security)
            ?? throw new IOException("Could not open the protected Tether Secrets registry key.");
        secretsKey.SetAccessControl(security);

        // Preserve failed-attempt and lockout state. Resetting those counters during a
        // credential purge would weaken the existing brute-force protections.
        secretsKey.DeleteValue("EncryptedPassword", throwOnMissingValue: false);
        secretsKey.DeleteValue("TargetUserSid", throwOnMissingValue: false);
        secretsKey.DeleteValue("TargetUsername", throwOnMissingValue: false);
        secretsKey.DeleteValue("FallbackAuthPayload", throwOnMissingValue: false);
        secretsKey.DeleteValue("MasterAuthPayload", throwOnMissingValue: false);
        secretsKey.SetValue("FallbackAuthType", (int)FallbackAuthType.None, RegistryValueKind.DWord);
        secretsKey.SetValue("MasterAuthType", (int)MasterAuthType.None, RegistryValueKind.DWord);
        secretsKey.Flush();
        cpKey.Flush();
    }

    public static (FallbackAuthType Type, byte[]? Payload) LoadFallbackAuth(RegistryKey? rootKey = null)
    {
        var hklm = rootKey ?? Registry.LocalMachine;
        int typeVal = 0;
        using (var cpKey = hklm.OpenSubKey(RootSubKey, false))
        {
            var typeObj = cpKey?.GetValue("FallbackAuthType") ?? cpKey?.GetValue("MasterAuthType");
            if (typeObj is int i) typeVal = i;
        }

        using var secretsKey = hklm.OpenSubKey(SecretSubKey, false);
        if (secretsKey == null) return ((FallbackAuthType)typeVal, null);

        if (typeVal == 0)
        {
            var typeObj = secretsKey.GetValue("FallbackAuthType") ?? secretsKey.GetValue("MasterAuthType");
            if (typeObj is int i) typeVal = i;
        }
        var payloadObj = (secretsKey.GetValue("FallbackAuthPayload") ?? secretsKey.GetValue("MasterAuthPayload")) as byte[];

        return ((FallbackAuthType)typeVal, payloadObj);
    }
}

// Forwarding helper for any legacy callers
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class MasterCredentialStore
{
    public static byte[] CreatePayload(string credential, MasterAuthType type) =>
        FallbackCredentialStore.CreatePayload(credential, (FallbackAuthType)type);

    public static bool VerifyPayload(string credential, byte[] protectedPayload, MasterAuthType expectedType) =>
        FallbackCredentialStore.VerifyPayload(credential, protectedPayload, (FallbackAuthType)expectedType);

    public static void SaveMasterAuth(byte[] protectedPayload, MasterAuthType type, RegistryKey? rootKey = null) =>
        FallbackCredentialStore.SaveFallbackAuth(protectedPayload, (FallbackAuthType)type, rootKey);

    public static void DisableMasterAuth(RegistryKey? rootKey = null) =>
        FallbackCredentialStore.DisableFallbackAuth(rootKey);

    public static (MasterAuthType Type, byte[]? Payload) LoadMasterAuth(RegistryKey? rootKey = null)
    {
        var (t, p) = FallbackCredentialStore.LoadFallbackAuth(rootKey);
        return ((MasterAuthType)t, p);
    }
}
