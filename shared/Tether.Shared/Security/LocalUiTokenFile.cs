using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tether.Shared.Security;

public sealed record LocalUiTokenRecord(string Token, DateTimeOffset ExpiresUtc);

/// <summary>
/// Shared DPAPI (machine scope) storage for the local desktop UI bearer token. Machine scope is
/// deliberate: the service runs as SYSTEM and the desktop UI runs as the console user, and both
/// must be able to read the same token. DPAPI alone therefore provides no user isolation here;
/// the file ACL applied at creation (SYSTEM/Administrators write, active console user read) is
/// the actual access boundary. The service never creates the file with a weaker descriptor.
/// </summary>
[SupportedOSPlatform("windows")]
public static class LocalUiTokenFile
{
    public static readonly byte[] Entropy = "Tether_LocalUiToken_DPAPI_v2"u8.ToArray();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Tether",
        "local_ui_token.dat");

    public static byte[] Protect(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.LocalMachine);

    public static byte[] Unprotect(byte[] protectedBytes) =>
        ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.LocalMachine);

    private static bool IsHex(string value)
    {
        foreach (char c in value)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    public static bool TryReadToken(string? path, out LocalUiTokenRecord? record)
    {
        record = null;
        string file = path ?? DefaultPath;
        try
        {
            if (!File.Exists(file)) return false;

            byte[] protectedBytes = File.ReadAllBytes(file);
            if (protectedBytes.Length == 0 || protectedBytes.Length > 8192) return false;

            byte[] plain = Unprotect(protectedBytes);
            try
            {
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
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch
        {
            return false;
        }
    }
}
