using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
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
    private static readonly byte[] LegacyMagic = "TMAP"u8.ToArray();
    public static readonly byte[] Magic = "TMA2"u8.ToArray(); // Version 2: PBKDF2-HMAC-SHA-512

    public static byte[] CreatePayload(string credential, FallbackAuthType type) =>
        CreatePayloadCore(credential, type, WindowsTpmCng.WrapFallbackAuth);

    internal static byte[] CreatePayloadForTesting(string credential, FallbackAuthType type, Func<byte[], byte[]> wrap) =>
        CreatePayloadCore(credential, type, wrap);

    private static byte[] CreatePayloadCore(string credential, FallbackAuthType type, Func<byte[], byte[]> wrap)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(wrap);
        if (type is not (FallbackAuthType.Pin or FallbackAuthType.Password))
            throw new ArgumentOutOfRangeException(nameof(type));

        if (!IsCredentialInputValid(credential, type))
            throw new ArgumentException("Fallback credential does not meet the required length and character policy.", nameof(credential));

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] credUtf8 = Encoding.UTF8.GetBytes(credential);
        byte[] hash = Array.Empty<byte>();
        byte[] raw = new byte[91];
        try
        {
            const int iterations = 600_000;
            hash = Rfc2898DeriveBytes.Pbkdf2(credUtf8, salt, iterations, HashAlgorithmName.SHA512, 64);
            Buffer.BlockCopy(Magic, 0, raw, 0, 4);
            raw[4] = (byte)type;
            raw[5] = 16;
            Buffer.BlockCopy(salt, 0, raw, 6, 16);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(22, 4), iterations);
            raw[26] = 64;
            Buffer.BlockCopy(hash, 0, raw, 27, 64);
            return wrap(raw);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(credUtf8);
            CryptographicOperations.ZeroMemory(hash);
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    public static bool VerifyPayload(string credential, byte[] protectedPayload, FallbackAuthType expectedType) =>
        VerifyPayloadCore(credential, protectedPayload, expectedType, WindowsTpmCng.UnwrapFallbackAuth);

    internal static bool VerifyPayloadForTesting(string credential, byte[] protectedPayload, FallbackAuthType expectedType, Func<byte[], byte[]> unwrap) =>
        VerifyPayloadCore(credential, protectedPayload, expectedType, unwrap);

    private static bool VerifyPayloadCore(string credential, byte[] protectedPayload, FallbackAuthType expectedType, Func<byte[], byte[]> unwrap)
    {
        byte[]? raw = null;
        byte[]? salt = null;
        byte[]? storedHash = null;
        byte[]? credUtf8 = null;
        byte[]? computedHash = null;
        try
        {
            if (protectedPayload == null || protectedPayload.Length == 0 ||
                !IsCredentialInputValid(credential, expectedType))
                return false;
            raw = unwrap(protectedPayload);
            if (!IsValidRawPayload(raw, expectedType)) return false;

            bool legacy = raw.AsSpan(0, 4).SequenceEqual(LegacyMagic);
            int iterations = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(22, 4));
            int hashLength = raw[26];
            salt = raw.AsSpan(6, 16).ToArray();
            storedHash = raw.AsSpan(27, hashLength).ToArray();
            credUtf8 = Encoding.UTF8.GetBytes(credential);
            computedHash = legacy
                ? Rfc2898DeriveBytes.Pbkdf2(credUtf8, salt, iterations, HashAlgorithmName.SHA256, 32)
                : Rfc2898DeriveBytes.Pbkdf2(credUtf8, salt, iterations, HashAlgorithmName.SHA512, 64);
            return CryptographicOperations.FixedTimeEquals(computedHash, storedHash);
        }
        catch { return false; }
        finally
        {
            if (raw != null) CryptographicOperations.ZeroMemory(raw);
            if (salt != null) CryptographicOperations.ZeroMemory(salt);
            if (storedHash != null) CryptographicOperations.ZeroMemory(storedHash);
            if (credUtf8 != null) CryptographicOperations.ZeroMemory(credUtf8);
            if (computedHash != null) CryptographicOperations.ZeroMemory(computedHash);
        }
    }

    private static bool IsCredentialInputValid(string? credential, FallbackAuthType type)
    {
        if (string.IsNullOrEmpty(credential) || credential.IndexOf('\0') >= 0) return false;
        if (type == FallbackAuthType.Pin)
            return credential.Length is >= 8 and <= 32 && credential.All(c => c is >= '0' and <= '9');
        if (type == FallbackAuthType.Password)
            return credential.Length is >= 8 and <= 256 && Encoding.UTF8.GetByteCount(credential) <= 512;
        return false;
    }

    private static bool IsValidRawPayload(byte[]? raw, FallbackAuthType expectedType)
    {
        if (raw == null || raw.Length < 59) return false;
        bool legacy = raw.AsSpan(0, 4).SequenceEqual(LegacyMagic);
        bool current = raw.AsSpan(0, 4).SequenceEqual(Magic);
        if (!legacy && !current) return false;
        int expectedLength = legacy ? 59 : 91;
        int expectedHashLength = legacy ? 32 : 64;
        if (raw.Length != expectedLength || raw[4] != (byte)expectedType ||
            raw[5] != 16 || raw[26] != expectedHashLength) return false;
        int iterations = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(22, 4));
        int minimumIterations = legacy ? 100_000 : 600_000;
        return iterations >= minimumIterations && iterations <= 2_000_000;
    }

    public static bool IsValidProtectedPayload(byte[]? protectedPayload, FallbackAuthType expectedType) =>
        IsValidProtectedPayloadCore(protectedPayload, expectedType, WindowsTpmCng.UnwrapFallbackAuth);

    internal static bool IsValidProtectedPayloadForTesting(byte[]? protectedPayload, FallbackAuthType expectedType, Func<byte[], byte[]> unwrap) =>
        IsValidProtectedPayloadCore(protectedPayload, expectedType, unwrap);

    private static bool IsValidProtectedPayloadCore(byte[]? protectedPayload, FallbackAuthType expectedType, Func<byte[], byte[]> unwrap)
    {
        byte[]? raw = null;
        try
        {
            if (protectedPayload == null || protectedPayload.Length == 0 ||
                (expectedType != FallbackAuthType.Pin && expectedType != FallbackAuthType.Password))
                return false;
            raw = unwrap(protectedPayload);
            return IsValidRawPayload(raw, expectedType);
        }
        catch { return false; }
        finally { if (raw != null) CryptographicOperations.ZeroMemory(raw); }
    }

    /// <summary>
    /// One-time migration of legacy DPAPI fallback verifiers. DPAPI is accepted only as
    /// migration input; every successful migration rewrites both registry aliases using
    /// the dedicated TPM 2.0 wrapping key. No software or DPAPI fallback is used for new writes.
    /// </summary>
    public static bool MigrateLegacyFallbackPayloads(RegistryKey? rootKey = null)
    {
        var hklm = rootKey ?? Registry.LocalMachine;
        using var root = hklm.OpenSubKey(RootSubKey, writable: true);
        if (root == null) return false;
        using var secrets = hklm.OpenSubKey(SecretSubKey, writable: true);
        if (secrets == null) return false;

        object? typeObject = secrets.GetValue("FallbackAuthType") ?? secrets.GetValue("MasterAuthType") ??
                             root.GetValue("FallbackAuthType") ?? root.GetValue("MasterAuthType");
        if (typeObject is not int typeValue ||
            (typeValue != (int)FallbackAuthType.Pin && typeValue != (int)FallbackAuthType.Password))
            return false;

        byte[]? legacy = (secrets.GetValue("FallbackAuthPayload") ?? secrets.GetValue("MasterAuthPayload") ??
                          root.GetValue("FallbackAuthPayload") ?? root.GetValue("MasterAuthPayload")) as byte[];
        if (legacy == null || legacy.Length == 0 || WindowsTpmCng.IsTpmWrapped(legacy)) return false;

        byte[]? raw = null;
        byte[]? wrapped = null;
        try
        {
            raw = ProtectedData.Unprotect(legacy, SystemBoundEntropy, DataProtectionScope.LocalMachine);
            if (!IsValidRawPayload(raw, (FallbackAuthType)typeValue))
                throw new CryptographicException("Legacy DPAPI fallback verifier has an invalid format.");
            wrapped = WindowsTpmCng.WrapFallbackAuth(raw);
            secrets.SetValue("FallbackAuthPayload", wrapped, RegistryValueKind.Binary);
            secrets.SetValue("MasterAuthPayload", wrapped, RegistryValueKind.Binary);
            secrets.Flush();
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(legacy);
            if (raw != null) CryptographicOperations.ZeroMemory(raw);
            if (wrapped != null) CryptographicOperations.ZeroMemory(wrapped);
        }
    }

    public static void EnsureVaultRegistryProtection(RegistryKey? rootKey = null)
    {
        var hklm = rootKey ?? Registry.LocalMachine;
        using var root = hklm.CreateSubKey(RootSubKey, true)
            ?? throw new IOException("Could not create or open the Tether credential-provider root.");
        var security = CreateSecretsSecurity();
        using var secrets = root.CreateSubKey("Secrets", RegistryKeyPermissionCheck.ReadWriteSubTree, security)
            ?? throw new IOException("Could not create or open the protected Tether Secrets key.");
        secrets.SetAccessControl(security);
        var verified = secrets.GetAccessControl(AccessControlSections.Access);
        if (!verified.AreAccessRulesProtected)
            throw new UnauthorizedAccessException("Tether Secrets registry ACL is not protected from inheritance.");
        var allowed = verified.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .OfType<RegistryAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow)
            .Select(rule => rule.IdentityReference.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value;
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value;
        if (allowed.Any(sid => sid != systemSid && sid != adminsSid) ||
            !allowed.Contains(systemSid) || !allowed.Contains(adminsSid))
            throw new UnauthorizedAccessException("Tether Secrets registry ACL contains an unexpected principal.");
        secrets.Flush();
        root.SetValue("VaultDaclVersion", 2, RegistryValueKind.DWord);
        root.Flush();
    }

    /// <summary>Deletes obsolete root-level credential copies after the protected Secrets vault is active.</summary>
    public static bool PurgeLegacyVault(RegistryKey? rootKey = null)
    {
        var hklm = rootKey ?? Registry.LocalMachine;
        using var root = hklm.CreateSubKey(RootSubKey, true)
            ?? throw new IOException("Could not open the Tether credential-provider root.");
        bool removed = false;
        foreach (string name in new[] { "EncryptedPassword", "TargetUserSid", "TargetUsername", "FallbackAuthPayload", "MasterAuthPayload" })
        {
            if (root.GetValue(name) == null) continue;
            root.DeleteValue(name, throwOnMissingValue: false);
            removed = true;
        }
        if (removed) root.Flush();
        return removed;
    }

    /// <summary>
    /// Restricts and removes the deprecated machine-scope vault at
    /// HKLM\\SOFTWARE\\Tether\\Secrets. This is intentionally separate from
    /// PurgeLegacyVault, which only removes obsolete values inside the active vault root.
    /// </summary>
    public static bool PurgeLegacyMachineScopeVault(RegistryKey? rootKey = null)
    {
        var hive = rootKey ?? Registry.LocalMachine;
        const string legacyPath = @"SOFTWARE\\Tether\\Secrets";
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

        // Apply a protected DACL before deletion so inherited principals cannot
        // race the cleanup or continue accessing the legacy credential location.
        var security = CreateSecretsSecurity();
        using (var legacy = hive.CreateSubKey(legacyPath, RegistryKeyPermissionCheck.ReadWriteSubTree, security))
        {
            if (legacy == null)
                throw new IOException("Could not restrict the legacy Tether machine-scope credential key.");
            legacy.SetAccessControl(security);
            var verified = legacy.GetAccessControl(AccessControlSections.Access);
            if (!verified.AreAccessRulesProtected)
                throw new UnauthorizedAccessException("Legacy Tether credential key ACL is not protected from inheritance.");
            var allowed = verified.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .OfType<RegistryAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow)
                .Select(rule => rule.IdentityReference.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value;
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value;
            if (allowed.Any(sid => sid != systemSid && sid != adminsSid) ||
                !allowed.Contains(systemSid) || !allowed.Contains(adminsSid))
                throw new UnauthorizedAccessException("Legacy Tether credential key ACL contains an unexpected principal.");
        }

        hive.DeleteSubKeyTree(legacyPath, throwOnMissingSubKey: false);
        return containedSensitivePayload;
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

    public static void SaveFallbackAuth(byte[] protectedPayload, FallbackAuthType type, RegistryKey? rootKey = null) =>
        SaveFallbackAuthCore(protectedPayload, type, rootKey, WindowsTpmCng.UnwrapFallbackAuth);

    internal static void SaveFallbackAuthForTesting(byte[] protectedPayload, FallbackAuthType type, RegistryKey? rootKey, Func<byte[], byte[]> unwrap) =>
        SaveFallbackAuthCore(protectedPayload, type, rootKey, unwrap);

    private static void SaveFallbackAuthCore(byte[] protectedPayload, FallbackAuthType type, RegistryKey? rootKey, Func<byte[], byte[]> unwrap)
    {
        if (type != FallbackAuthType.None && !IsValidProtectedPayloadCore(protectedPayload, type, unwrap))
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
