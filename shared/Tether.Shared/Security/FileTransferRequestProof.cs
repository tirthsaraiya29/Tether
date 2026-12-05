using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Tether.Shared.Security;

/// <summary>
/// Canonical, length-prefixed request proof transcript shared by Windows and Linux hosts.
/// It binds the bearer token, timestamp, pinned host identity, HTTP method, exact raw target,
/// and SHA-512 digest of the request body.
/// </summary>
public static class FileTransferRequestProof
{
    private static readonly byte[] Domain = "TETHER-HTTP-REQUEST-PROOF-v2-MLDSA87"u8.ToArray();

    public static byte[] Build(
        string token,
        string timestampMs,
        string serverSpkiBase64,
        string method,
        string rawTarget,
        string contentSha512)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(timestampMs);
        ArgumentNullException.ThrowIfNull(serverSpkiBase64);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(rawTarget);
        ArgumentNullException.ThrowIfNull(contentSha512);

        if (token.Length is < 32 or > 128 ||
            timestampMs.Length is < 1 or > 32 ||
            serverSpkiBase64.Length is < 1 or > 4096 ||
            method.Length is < 1 or > 16 ||
            rawTarget.Length is < 1 or > 8192 ||
            !rawTarget.StartsWith("/", StringComparison.Ordinal) ||
            rawTarget.Contains('#') ||
            contentSha512.Length != 128 ||
            !IsHex(contentSha512))
        {
            throw new ArgumentException("Request proof field is outside protocol limits.");
        }

        using var output = new MemoryStream();
        WriteField(output, Domain);
        WriteField(output, Encoding.UTF8.GetBytes(token));
        WriteField(output, Encoding.UTF8.GetBytes(timestampMs));
        WriteField(output, Encoding.UTF8.GetBytes(serverSpkiBase64));
        WriteField(output, Encoding.ASCII.GetBytes(method.ToUpperInvariant()));
        WriteField(output, Encoding.UTF8.GetBytes(rawTarget));
        WriteField(output, Encoding.ASCII.GetBytes(contentSha512.ToLowerInvariant()));
        return output.ToArray();
    }

    private static bool IsHex(string value)
    {
        foreach (char c in value)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    private static void WriteField(Stream output, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)value.Length));
        output.Write(length);
        output.Write(value);
    }
}
