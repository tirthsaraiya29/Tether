using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tether.Shared.Security;

public sealed record LocalUiTokenRecord(string Token, DateTimeOffset ExpiresUtc);

/// <summary>
/// Shared DPAPI (machine-scope) storage for the local desktop UI bearer token. The service runs
/// as SYSTEM while the desktop UI runs as the interactive user, so both must be able to decrypt
/// the same value. DPAPI machine scope provides OS-managed protection; the restrictive token-file
/// ACL is the user-isolation boundary and grants read access only to the active console user,
/// SYSTEM, and Administrators. TPM CNG key ACLs cannot reliably grant this cross-identity access
/// on the Microsoft Platform Crypto Provider.
/// </summary>
[SupportedOSPlatform("windows")]
public static class LocalUiTokenFile
{
    private static readonly byte[] Entropy = "Tether_LocalUiToken_DPAPI_v2"u8.ToArray();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Tether",
        "local_ui_token.dat");

    public static byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        return ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.LocalMachine);
    }

    public static byte[] Unprotect(byte[] protectedBytes)
    {
        ArgumentNullException.ThrowIfNull(protectedBytes);
        return ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.LocalMachine);
    }

    internal static byte[] ProtectForTesting(byte[] plaintext, Func<byte[], byte[]> wrap) => wrap(plaintext);
    internal static byte[] UnprotectForTesting(byte[] protectedBytes, Func<byte[], byte[]> unwrap) => unwrap(protectedBytes);

    private static bool IsHex(string value)
    {
        foreach (char c in value)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    public static bool TryReadToken(string? path, out LocalUiTokenRecord? record) =>
        TryReadTokenCore(path, out record, Unprotect);

    internal static bool TryReadTokenForTesting(
        string? path,
        out LocalUiTokenRecord? record,
        Func<byte[], byte[]> unwrap) =>
        TryReadTokenCore(path, out record, unwrap);

    private static bool TryReadTokenCore(
        string? path,
        out LocalUiTokenRecord? record,
        Func<byte[], byte[]> unwrap)
    {
        record = null;
        string file = path ?? DefaultPath;
        byte[]? protectedBytes = null;
        byte[]? plain = null;
        try
        {
            if (!File.Exists(file)) return false;

            protectedBytes = File.ReadAllBytes(file);
            if (protectedBytes.Length == 0 || protectedBytes.Length > 8192) return false;

            plain = unwrap(protectedBytes);
            var parsed = JsonSerializer.Deserialize<LocalUiTokenRecord>(plain);
            if (parsed == null ||
                string.IsNullOrWhiteSpace(parsed.Token) ||
                parsed.Token.Length != 64 ||
                !IsHex(parsed.Token) ||
                parsed.ExpiresUtc <= DateTimeOffset.UtcNow)
            {
                return false;
            }

            record = parsed;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (plain != null) CryptographicOperations.ZeroMemory(plain);
            if (protectedBytes != null) CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }
}
