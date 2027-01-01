using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tether.Shared.Security;

namespace Tether.Shared.Sessions;

public static class ReconnectProofVerifier
{
    public const string ProofMessageType = "HANDSHAKE_PROOF";

    public static bool TryVerifyBothProofs(
        byte[] proofBytes,
        string storedPhoneSpkiBase64,
        string storedPqcPublicKeyBase64,
        string hostSpkiBase64,
        byte[] serverNonce,
        byte[] expectedClientNonce,
        string presentedPhoneSpkiBase64,
        byte[] pqcTranscript,
        out string failureReason)
    {
        if (!TryVerifyClassicalProof(
                proofBytes,
                storedPhoneSpkiBase64,
                hostSpkiBase64,
                serverNonce,
                expectedClientNonce,
                presentedPhoneSpkiBase64,
                out failureReason))
        {
            return false;
        }

        return TryVerifyPqcProof(proofBytes, storedPqcPublicKeyBase64, pqcTranscript, out failureReason);
    }

    public static bool TryVerifyClassicalProof(
        byte[] proofBytes,
        string storedPhoneSpkiBase64,
        string hostSpkiBase64,
        byte[] serverNonce,
        byte[] expectedClientNonce,
        string presentedPhoneSpkiBase64,
        out string failureReason)
    {
        failureReason = "";
        if (proofBytes.Length == 0)
        {
            failureReason = "Empty HANDSHAKE_PROOF payload";
            return false;
        }

        JsonDocument proofDoc;
        try
        {
            proofDoc = JsonDocument.Parse(proofBytes);
        }
        catch (JsonException ex)
        {
            failureReason = $"Malformed JSON ({ex.Message})";
            return false;
        }

        using (proofDoc)
        {
            var root = proofDoc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp) ||
                !string.Equals(typeProp.GetString(), ProofMessageType, StringComparison.Ordinal))
            {
                failureReason = "Missing or invalid 'type'";
                return false;
            }
            if (!root.TryGetProperty("signature", out var sigProp) ||
                !root.TryGetProperty("clientNonce", out var cNonceProp))
            {
                failureReason = "Missing 'signature' or 'clientNonce'";
                return false;
            }

            string? sigStr = sigProp.GetString();
            string? nonceStr = cNonceProp.GetString();
            if (string.IsNullOrEmpty(sigStr) || string.IsNullOrEmpty(nonceStr))
            {
                failureReason = "'signature' or 'clientNonce' is empty";
                return false;
            }

            byte[] signature;
            byte[] clientNonce;
            try
            {
                signature = Convert.FromBase64String(sigStr);
                clientNonce = Convert.FromBase64String(nonceStr);
            }
            catch (FormatException)
            {
                failureReason = "Invalid base64 in signature/clientNonce";
                return false;
            }

            if (signature.Length == 0 || clientNonce.Length == 0)
            {
                failureReason = "Empty signature or clientNonce bytes";
                return false;
            }

            if (!CryptographicOperations.FixedTimeEquals(clientNonce, expectedClientNonce))
            {
                failureReason = "clientNonce does not match the handshake nonce";
                return false;
            }

            if (!string.Equals(presentedPhoneSpkiBase64, storedPhoneSpkiBase64, StringComparison.Ordinal))
            {
                failureReason = "Presented SPKI does not match stored SPKI";
                return false;
            }

            byte[] transcript = BuildHandshakeTranscript(
                serverNonce,
                clientNonce,
                hostSpkiBase64,
                presentedPhoneSpkiBase64);

            if (!VerifyEcdsaSignature(storedPhoneSpkiBase64, transcript, signature))
            {
                failureReason = "ECDSA signature verification failed";
                return false;
            }

            return true;
        }
    }

    public static bool TryVerifyPqcProof(
        byte[] proofBytes,
        string storedPqcPublicKeyBase64,
        byte[] transcript,
        out string failureReason)
    {
        failureReason = "";
        try
        {
            using var document = JsonDocument.Parse(proofBytes);
            if (!document.RootElement.TryGetProperty("pqcSignature", out var signatureElement))
            {
                failureReason = "Missing ML-DSA-87 proof";
                return false;
            }

            byte[] publicKey = Convert.FromBase64String(storedPqcPublicKeyBase64);
            byte[] signature = Convert.FromBase64String(signatureElement.GetString() ?? "");
            try
            {
                if (!MlDsa87Signature.Verify(publicKey, transcript, signature))
                {
                    failureReason = "ML-DSA-87 proof verification failed";
                    return false;
                }
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(publicKey);
                CryptographicOperations.ZeroMemory(signature);
            }
        }
        catch
        {
            failureReason = "Malformed ML-DSA-87 proof";
            return false;
        }
    }

    public static byte[] BuildHandshakeTranscript(
        byte[] serverNonce,
        byte[] clientNonce,
        string hostSpkiBase64,
        string phoneSpkiBase64)
    {
        byte[] hostPubKeyBytes = Encoding.UTF8.GetBytes(hostSpkiBase64);
        byte[] phonePubKeyBytes = Encoding.UTF8.GetBytes(phoneSpkiBase64);
        int totalSize = 4 + serverNonce.Length +
                        4 + clientNonce.Length +
                        4 + hostPubKeyBytes.Length +
                        4 + phonePubKeyBytes.Length;
        byte[] result = new byte[totalSize];
        int offset = 0;
        WritePrefixed(result, ref offset, serverNonce);
        WritePrefixed(result, ref offset, clientNonce);
        WritePrefixed(result, ref offset, hostPubKeyBytes);
        WritePrefixed(result, ref offset, phonePubKeyBytes);
        return result;
    }

    public static bool VerifyEcdsaSignature(string phoneSpkiBase64, byte[] data, byte[] signature)
    {
        try
        {
            byte[] spki = Convert.FromBase64String(phoneSpkiBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            return ecdsa.VerifyData(
                data,
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch
        {
            return false;
        }
    }

    private static void WritePrefixed(byte[] dest, ref int offset, byte[] data)
    {
        BinaryPrimitives.WriteInt32BigEndian(dest.AsSpan(offset, 4), data.Length);
        offset += 4;
        Buffer.BlockCopy(data, 0, dest, offset, data.Length);
        offset += data.Length;
    }
}
