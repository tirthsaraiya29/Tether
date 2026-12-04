using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tether.Shared.Security;

public sealed record LocalUiTokenRecord(string Token, DateTimeOffset ExpiresUtc);

/// <summary>
/// TPM 2.0-backed storage for the local desktop UI bearer token. The dedicated non-exportable
/// TPM wrapping key grants private-key use only to SYSTEM, Administrators and the Interactive
/// logon group. The token file itself remains ACL-restricted to SYSTEM/Administrators and the
/// active console user; the broader key ACL does not expose the bearer token file.
/// </summary>
[SupportedOSPlatform("windows")]
public static class LocalUiTokenFile
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Tether",
        "local_ui_token.dat");

    public static byte[] Protect(byte[] plaintext) =>
        WindowsTpmCng.WrapLocalUiToken(plaintext);

    public static byte[] Unprotect(byte[] protectedBytes) =>
        WindowsTpmCng.UnwrapLocalUiToken(protectedBytes);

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
