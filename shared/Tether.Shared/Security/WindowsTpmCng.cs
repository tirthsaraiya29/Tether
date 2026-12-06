using System;
using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Tether.Shared.Security;

/// <summary> AES-256-GCM secrets wrapped by a non-exportable RSA-2048 TPM 2.0 CNG machine key. </summary>
[SupportedOSPlatform("windows")]
public static class WindowsTpmCng
{
    private const string TrustWrappingKeyName = "TetherTrustWrappingKey_TPM";
    private const string CredentialWrappingKeyName = "TetherCredentialVaultWrappingKey_TPM";
    private const string PqcIdentityWrappingKeyName = "TetherPqcIdentityWrappingKey_TPM";
    private const string FallbackAuthWrappingKeyName = "TetherFallbackAuthWrappingKey_TPM";
    private const string PanicIntegrityWrappingKeyName = "TetherPanicIntegrityWrappingKey_TPM";
    // v2 intentionally isolates keys created by earlier builds that may have been left with
    // provider-default ACLs after a failed post-creation ACL update. The old key is never
    // reused for new token material; the persisted token is transparently re-enveloped.
    private const string LocalUiTokenWrappingKeyName = "TetherLocalUiTokenWrappingKey_TPM_v2";
    private static readonly byte[] Magic = "T2WN"u8.ToArray();
    private static readonly object KeyGate = new();

    public static byte[] WrapSecret(byte[] plaintext, bool machineKey = true) => WrapSecretWithKey(plaintext, machineKey, TrustWrappingKeyName);
    public static byte[] UnwrapSecret(byte[] blob, bool machineKey = true) => UnwrapSecretWithKey(blob, machineKey, TrustWrappingKeyName);
    public static byte[] WrapCredential(byte[] plaintext) => WrapSecretWithKey(plaintext, true, CredentialWrappingKeyName);
    public static byte[] UnwrapCredential(byte[] blob) => UnwrapSecretWithKey(blob, true, CredentialWrappingKeyName);
    public static byte[] WrapPqcIdentitySeed(byte[] seed) => WrapSecretWithKey(seed, true, PqcIdentityWrappingKeyName);
    public static byte[] UnwrapPqcIdentitySeed(byte[] blob) => UnwrapSecretWithKey(blob, true, PqcIdentityWrappingKeyName);
    public static byte[] WrapFallbackAuth(byte[] payload) => WrapSecretWithKey(payload, true, FallbackAuthWrappingKeyName);
    public static byte[] UnwrapFallbackAuth(byte[] blob) => UnwrapSecretWithKey(blob, true, FallbackAuthWrappingKeyName);
    public static byte[] WrapPanicIntegrityKey(byte[] key) => WrapSecretWithKey(key, true, PanicIntegrityWrappingKeyName);
    public static byte[] UnwrapPanicIntegrityKey(byte[] blob) => UnwrapSecretWithKey(blob, true, PanicIntegrityWrappingKeyName);
    public static byte[] WrapLocalUiToken(byte[] token) => WrapSecretWithKey(token, true, LocalUiTokenWrappingKeyName, allowInteractiveUse: true);
    public static byte[] UnwrapLocalUiToken(byte[] blob) => UnwrapSecretWithKey(blob, true, LocalUiTokenWrappingKeyName);
    public static bool IsTpmWrapped(byte[]? blob) => blob is { Length: > 32 } && blob.AsSpan(0, Magic.Length).SequenceEqual(Magic);

    private static byte[] WrapSecretWithKey(byte[] plaintext, bool machineKey, string keyName, bool allowInteractiveUse = false)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (plaintext.Length == 0) throw new ArgumentException("Secret cannot be empty.", nameof(plaintext));
        byte[] dek = RandomNumberGenerator.GetBytes(32), nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16], cipher = new byte[plaintext.Length], wrappedDek = Array.Empty<byte>();
        try
        {
            using (var aes = new AesGcm(dek, 16)) aes.Encrypt(nonce, plaintext, cipher, tag);
            using var tpmRsa = OpenOrCreateTpmWrappingKey(machineKey, keyName, allowInteractiveUse);
            wrappedDek = tpmRsa.Encrypt(dek, RSAEncryptionPadding.OaepSHA256);
            byte[] output = new byte[Magic.Length + 4 + wrappedDek.Length + 12 + 16 + cipher.Length];
            Buffer.BlockCopy(Magic, 0, output, 0, Magic.Length);
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(Magic.Length, 4), wrappedDek.Length);
            int offset = Magic.Length + 4;
            Buffer.BlockCopy(wrappedDek, 0, output, offset, wrappedDek.Length); offset += wrappedDek.Length;
            Buffer.BlockCopy(nonce, 0, output, offset, 12); offset += 12;
            Buffer.BlockCopy(tag, 0, output, offset, 16); offset += 16;
            Buffer.BlockCopy(cipher, 0, output, offset, cipher.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(cipher);
            CryptographicOperations.ZeroMemory(wrappedDek);
        }
    }

    private static byte[] UnwrapSecretWithKey(byte[] blob, bool machineKey, string keyName)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if (!IsTpmWrapped(blob)) throw new CryptographicException("Blob is not TPM-CNG wrapped.");
        int wrappedLen = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(Magic.Length, 4));
        int offset = Magic.Length + 4;
        if (wrappedLen != 256 || blob.Length <= offset + wrappedLen + 28) throw new CryptographicException("Corrupted TPM-CNG wrapped secret header.");
        byte[] wrappedDek = blob.AsSpan(offset, wrappedLen).ToArray(); offset += wrappedLen;
        var nonce = blob.AsSpan(offset, 12); offset += 12;
        var tag = blob.AsSpan(offset, 16); offset += 16;
        var cipher = blob.AsSpan(offset);
        byte[] dek = Array.Empty<byte>(), plain = new byte[cipher.Length];
        try
        {
            using var tpmRsa = OpenExistingTpmWrappingKey(machineKey, keyName);
            dek = tpmRsa.Decrypt(wrappedDek, RSAEncryptionPadding.OaepSHA256);
            if (dek.Length != 32) throw new CryptographicException("Invalid TPM-wrapped data key.");
            using var aes = new AesGcm(dek, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
        catch { CryptographicOperations.ZeroMemory(plain); throw; }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(wrappedDek);
        }
    }

    private static RSACng OpenOrCreateTpmWrappingKey(bool machineKey, string keyName, bool allowInteractiveUse = false)
    {
        lock (KeyGate)
        {
            var options = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
            if (CngKey.Exists(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options))
            {
                var existing = CngKey.Open(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options);
                EnsureNonExportable(existing);
                if (allowInteractiveUse) VerifyLocalUiTokenKeyAcl(existing);
                // Machine keys retain the provider ACL unless the LOCAL_UI
                // wrapping key was provisioned with its DACL at creation time.
                return new RSACng(existing);
            }
            var creation = new CngKeyCreationParameters
            {
                Provider = CngProvider.MicrosoftPlatformCryptoProvider,
                ExportPolicy = CngExportPolicies.None,
                KeyUsage = CngKeyUsages.Decryption,
                KeyCreationOptions = machineKey ? CngKeyCreationOptions.MachineKey : CngKeyCreationOptions.None
            };
            creation.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
            byte[]? localUiSecurityDescriptor = null;
            CngKey created;
            try
            {
                if (allowInteractiveUse)
                {
                    // Supply the LOCAL_UI key DACL as part of key creation. The
                    // Microsoft Platform Crypto Provider rejects changing this
                    // property after creation on supported TPM implementations.
                    localUiSecurityDescriptor = CreateLocalUiTokenKeySecurityDescriptor();
                    creation.Parameters.Add(new CngProperty(
                        "Security Descr",
                        localUiSecurityDescriptor,
                        CngPropertyOptions.Persist));
                }

                created = CngKey.Create(CngAlgorithm.Rsa, keyName, creation);
            }
            finally
            {
                if (localUiSecurityDescriptor != null)
                    CryptographicOperations.ZeroMemory(localUiSecurityDescriptor);
            }

            if (allowInteractiveUse) VerifyLocalUiTokenKeyAcl(created);
            // Ordinary service machine keys retain the provider's creation-time
            // default ACL; no post-creation security descriptor mutation occurs.
            return new RSACng(created);
        }
    }

    private static byte[] CreateLocalUiTokenKeySecurityDescriptor()
    {
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var interactiveSid = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        var dacl = new RawAcl(GenericAcl.AclRevision, 3);
        dacl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.FullControl, systemSid, isCallback: false, opaque: null));
        dacl.InsertAce(1, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.FullControl, adminSid, isCallback: false, opaque: null));
        dacl.InsertAce(2, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.ReadAndExecute, interactiveSid, isCallback: false, opaque: null));
        var descriptor = new RawSecurityDescriptor(
            ControlFlags.DiscretionaryAclPresent | ControlFlags.SelfRelative,
            systemSid, null, null, dacl);
        byte[] descriptorBytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(descriptorBytes, 0);
        return descriptorBytes;
    }

    private static void VerifyLocalUiTokenKeyAcl(CngKey key)
    {
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var interactiveSid = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        byte[] readBack = key.GetProperty("Security Descr", CngPropertyOptions.None).GetValue()
            ?? throw new CryptographicException("TPM local-UI wrapping key security descriptor could not be read back.");
        try
        {
            var verified = new RawSecurityDescriptor(readBack, 0);
            bool interactiveAllowed = false;
            bool systemAllowed = false;
            bool adminAllowed = false;
            if (verified.DiscretionaryAcl != null)
            {
                foreach (GenericAce ace in verified.DiscretionaryAcl)
                {
                    if (ace is not CommonAce common || common.AceQualifier != AceQualifier.AccessAllowed ||
                        common.SecurityIdentifier == null) continue;
                    if (common.SecurityIdentifier.Equals(interactiveSid) &&
                        (common.AccessMask & (int)FileSystemRights.ReadAndExecute) == (int)FileSystemRights.ReadAndExecute)
                        interactiveAllowed = true;
                    if (common.SecurityIdentifier.Equals(systemSid)) systemAllowed = true;
                    if (common.SecurityIdentifier.Equals(adminSid)) adminAllowed = true;
                }
            }

            if (!interactiveAllowed || !systemAllowed || !adminAllowed)
                throw new CryptographicException("TPM local-UI wrapping key ACL failed read-back verification.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(readBack);
        }
    }

    private static RSACng OpenExistingTpmWrappingKey(bool machineKey, string keyName)
    {
        lock (KeyGate)
        {
            var options = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
            if (!CngKey.Exists(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options))
                throw new CryptographicException("The required TPM 2.0 wrapping key is not provisioned.");
            var key = CngKey.Open(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options);
            EnsureNonExportable(key);
            return new RSACng(key);
        }
    }

    private static void EnsureNonExportable(CngKey key)
    {
        if (key.ExportPolicy != CngExportPolicies.None)
        {
            key.Dispose();
            throw new CryptographicException("TPM 2.0 wrapping key must be non-exportable.");
        }
    }
}
