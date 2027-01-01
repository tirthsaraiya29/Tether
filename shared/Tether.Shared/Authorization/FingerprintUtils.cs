using System;
using System.Linq;
using System.Security.Cryptography;

namespace Tether.Shared.Authorization;

public static class FingerprintUtils
{
    public static string? ComputeFromSpkiBase64(string spkiBase64)
    {
        try
        {
            byte[] spki = Convert.FromBase64String(spkiBase64);
            byte[] hash = SHA256.HashData(spki);
            return string.Join(":", hash.Select(b => b.ToString("X2")));
        }
        catch
        {
            return null;
        }
    }

    public static bool VerifySpkiMatchesFingerprint(string spkiBase64, string expectedFingerprint)
    {
        string? computed = ComputeFromSpkiBase64(spkiBase64);
        return computed != null &&
               string.Equals(computed, expectedFingerprint, StringComparison.OrdinalIgnoreCase);
    }
}
