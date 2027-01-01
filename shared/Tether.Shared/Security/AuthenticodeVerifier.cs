using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
namespace Tether.Shared.Security;
public static class AuthenticodeVerifier
{
    #region WinVerifyTrust Native Interop
    private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
    private const uint WTD_UI_NONE = 2;
    private const uint WTD_REVOKE_NONE = 0;
    private const uint WTD_REVOKE_WHOLECHAIN = 1;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_IGNORE = 0;
    private const uint WTD_SAFER_FLAG = 0x00000100;
    private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 =
        new Guid("{00AAC56B-CD44-11d0-8CC2-00C04FC295EE}");
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile; 
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(
        IntPtr hwnd,
        [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID,
        IntPtr pWVTData);
    #endregion
    public const string ExpectedPublisherSubject = "CN=Tether Project, O=Tether, C=US";
    public const string ExpectedPublisherOrganization = "Tether Project";
    public const string PinnedManifestPublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEBOKjo1fTCzu80u60neU94VHRXMQHvUPtFX2Cnl+zyJp2GIKrS3Zw3Ignio5Tdwba/jHl3vD6AJPt3RsQF0Db9Q==";
    public static bool VerifyFileAuthenticode(string filePath, string? pinnedThumbprint = null, string? pinnedPublicKey = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }
        if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
        {
            return false;
        }
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = Path.GetFullPath(filePath),
            hFile = IntPtr.Zero,
            pgKnownSubject = IntPtr.Zero
        };
        IntPtr pFileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        IntPtr pWintrustData = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_DATA>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFileInfo, false);
            var wvtData = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                pPolicyCallbackData = IntPtr.Zero,
                pSIPClientData = IntPtr.Zero,
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = pFileInfo,
                dwStateAction = WTD_STATEACTION_IGNORE,
                hWVTStateData = IntPtr.Zero,
                pwszURLReference = null,
                dwProvFlags = WTD_SAFER_FLAG,
                dwUIContext = 0,
                pSignatureSettings = IntPtr.Zero
            };
            Marshal.StructureToPtr(wvtData, pWintrustData, false);
            int result = WinVerifyTrust(INVALID_HANDLE_VALUE, WINTRUST_ACTION_GENERIC_VERIFY_V2, pWintrustData);
            if (result != 0) 
            {
                return false;
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pFileInfo != IntPtr.Zero) Marshal.FreeHGlobal(pFileInfo);
            if (pWintrustData != IntPtr.Zero) Marshal.FreeHGlobal(pWintrustData);
        }
        try
        {
#pragma warning disable SYSLIB0057
            using var rawCert = X509Certificate.CreateFromSignedFile(filePath);
            if (rawCert == null) return false;
            using var cert2 = new X509Certificate2(rawCert);
            DateTime now = DateTime.UtcNow;
            if (now < cert2.NotBefore.ToUniversalTime() || now > cert2.NotAfter.ToUniversalTime())
            {
                return false;
            }
            bool hasPinnedIdentifier = !string.IsNullOrEmpty(pinnedThumbprint) || !string.IsNullOrEmpty(pinnedPublicKey);
            if (!string.IsNullOrEmpty(pinnedThumbprint))
            {
                string cleanPinned = pinnedThumbprint.Replace(":", "").Replace(" ", "");
                if (!string.Equals(cert2.Thumbprint, cleanPinned, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            if (!string.IsNullOrEmpty(pinnedPublicKey))
            {
                string pubKeyBase64 = Convert.ToBase64String(cert2.GetPublicKey());
                if (!string.Equals(pubKeyBase64, pinnedPublicKey, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            bool subjectMatches = MatchesExpectedPublisher(cert2);
            if (!hasPinnedIdentifier && !subjectMatches)
            {
                return false;
            }
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; 
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
            bool chainValid = chain.Build(cert2);
            if (!chainValid)
            {
                if (chain.ChainStatus.Length > 0 && 
                    chain.ChainStatus[0].Status == X509ChainStatusFlags.UntrustedRoot &&
                    !string.IsNullOrEmpty(pinnedThumbprint))
                {
                    return true;
                }
                return false;
            }
            return true;
#pragma warning restore SYSLIB0057
        }
        catch
        {
            return false;
        }
    }
    public static bool MatchesExpectedPublisher(X509Certificate2 cert)
    {
        if (cert == null) return false;
        string subject = cert.Subject;
        if (string.IsNullOrWhiteSpace(subject)) return false;
        if (string.Equals(subject.Trim(), ExpectedPublisherSubject, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var rdns = ParseDistinguishedName(subject);
        if (!rdns.TryGetValue("CN", out string? cn) ||
            !string.Equals(cn, ExpectedPublisherOrganization, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (rdns.TryGetValue("O", out string? org) &&
            !string.Equals(org, "Tether", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (rdns.TryGetValue("C", out string? country) &&
            !string.Equals(country, "US", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }
    private static Dictionary<string, string> ParseDistinguishedName(string dn)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(dn)) return dict;
        var parts = dn.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            int eqIdx = part.IndexOf('=');
            if (eqIdx > 0 && eqIdx < part.Length - 1)
            {
                string key = part.Substring(0, eqIdx).Trim();
                string val = part.Substring(eqIdx + 1).Trim().Trim('"', '\'');
                dict[key] = val;
            }
        }
        return dict;
    }
    public const string PinnedManifestMlDsa65PublicKey = "";
    public static bool VerifyManifestMlDsa65Signature(
        byte[] manifestBytes,
        byte[] signatureBytes,
        string pinnedPublicKeyBase64)
    {
        if (manifestBytes == null || manifestBytes.Length == 0 ||
            signatureBytes == null || signatureBytes.Length != MlDsa65ManifestSignature.SignatureSizeBytes ||
            string.IsNullOrWhiteSpace(pinnedPublicKeyBase64))
            return false;
        byte[] publicKey = Array.Empty<byte>();
        try
        {
            publicKey = Convert.FromBase64String(pinnedPublicKeyBase64);
            return MlDsa65ManifestSignature.Verify(publicKey, manifestBytes, signatureBytes);
        }
        catch
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(publicKey);
        }
    }
    public static ECDsa CreatePinnedManifestPublicKey(string? spkiBase64 = null)
    {
        var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(spkiBase64 ?? PinnedManifestPublicKey), out _);
        return ecdsa;
    }
    public static bool VerifyManifestSignature(byte[] manifestBytes, byte[] signatureBytes, string? pinnedPublicKeySpki = null) =>
        VerifyManifestSignatureWithPins(
            manifestBytes,
            signatureBytes,
            pinnedPublicKeySpki,
            PinnedManifestMlDsa65PublicKey);
    internal static bool VerifyManifestSignatureWithPins(
        byte[] manifestBytes,
        byte[] signatureBytes,
        string? pinnedEcdsaPublicKeySpki,
        string? pinnedMlDsa65PublicKeyBase64)
    {
        if (manifestBytes == null || manifestBytes.Length == 0 ||
            signatureBytes == null || signatureBytes.Length == 0)
            return false;
        if (!string.IsNullOrWhiteSpace(pinnedMlDsa65PublicKeyBase64))
            return VerifyManifestMlDsa65Signature(
                manifestBytes, signatureBytes, pinnedMlDsa65PublicKeyBase64);
        if (signatureBytes.Length == MlDsa65ManifestSignature.SignatureSizeBytes)
            return false;
        try
        {
            using var ecdsa = CreatePinnedManifestPublicKey(pinnedEcdsaPublicKeySpki);
            return VerifyManifestSignature(manifestBytes, signatureBytes, ecdsa);
        }
        catch
        {
            return false;
        }
    }
    public static bool VerifyManifestSignature(byte[] manifestBytes, byte[] signatureBytes, ECDsa publisherKey)
    {
        if (manifestBytes == null || manifestBytes.Length == 0 || signatureBytes == null || signatureBytes.Length == 0 || publisherKey == null)
        {
            return false;
        }
        try
        {
            if (publisherKey.VerifyData(manifestBytes, signatureBytes, HashAlgorithmName.SHA256))
            {
                return true;
            }
            string sigText = Encoding.UTF8.GetString(signatureBytes).Trim();
            if (!string.IsNullOrEmpty(sigText))
            {
                try
                {
                    byte[] decoded = Convert.FromBase64String(sigText);
                    if (decoded.Length > 0 && publisherKey.VerifyData(manifestBytes, decoded, HashAlgorithmName.SHA256))
                    {
                        return true;
                    }
                }
                catch (FormatException) { }
                try
                {
                    byte[] hexDecoded = Convert.FromHexString(sigText);
                    if (hexDecoded.Length > 0 && publisherKey.VerifyData(manifestBytes, hexDecoded, HashAlgorithmName.SHA256))
                    {
                        return true;
                    }
                }
                catch (FormatException) { }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
