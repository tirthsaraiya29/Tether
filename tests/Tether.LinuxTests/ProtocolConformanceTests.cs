using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.Shared.Authorization;
using Tether.Shared.Pairing;
using Tether.Shared.Protocol;
using Tether.Shared.Security;
using Tether.Shared.Sessions;
using Tether.Shared.Transport;
using Xunit;

namespace Tether.LinuxTests;

public sealed class ProtocolConformanceTests
{
    private static string VectorsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "protocol", "test-vectors");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate protocol/test-vectors directory.");
    }

    [Fact]
    public async Task FramingVectors_MatchFrameCodecBehavior()
    {
        var path = Path.Combine(VectorsDir(), "framing.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(FrameCodec.MaxFrameBytes, doc.RootElement.GetProperty("maxFrameBytes").GetInt32());

        foreach (var vector in doc.RootElement.GetProperty("vectors").EnumerateArray())
        {
            string name = vector.GetProperty("name").GetString()!;
            string hex = vector.GetProperty("frameHex").GetString()!;
            bool expectNull = vector.GetProperty("expectNull").GetBoolean();
            byte[] bytes = hex.Length == 0 ? Array.Empty<byte>() : Convert.FromHexString(hex);

            using var ms = new MemoryStream(bytes);
            byte[]? result = await FrameCodec.ReadFrameAsync(ms, CancellationToken.None);
            if (expectNull)
            {
                Assert.True(result is null, $"Vector '{name}' expected null frame.");
            }
            else
            {
                Assert.NotNull(result);
                string expectedUtf8 = vector.GetProperty("expectedUtf8").GetString()!;
                Assert.Equal(expectedUtf8, Encoding.UTF8.GetString(result!));
            }
        }
    }

    [Fact]
    public void MessageVectors_MatchProtocolVersionAndRoundTrip()
    {
        var path = Path.Combine(VectorsDir(), "messages.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        string expectedVersion = root.GetProperty("protocolVersion").GetString()!;
        Assert.Equal(ProtocolVersion.Current, expectedVersion);

        var validInit = JsonSerializer.Deserialize<HandshakeInit>(
            root.GetProperty("handshakeInit").GetRawText(), FrameCodec.JsonOptions);
        Assert.NotNull(validInit);
        Assert.True(SessionPolicy.ValidateHandshakeInit(validInit, out string okReason), okReason);

        byte[] reserializedInit = JsonSerializer.SerializeToUtf8Bytes(validInit, FrameCodec.JsonOptions);
        var roundTrippedInit = JsonSerializer.Deserialize<HandshakeInit>(reserializedInit, FrameCodec.JsonOptions);
        Assert.Equal(validInit, roundTrippedInit);

        foreach (var rejected in root.GetProperty("rejectedVersions").EnumerateArray())
        {
            string badVersion = rejected.GetString()!;
            var badInit = validInit! with { Version = badVersion };
            Assert.False(SessionPolicy.ValidateHandshakeInit(badInit, out _),
                $"Version '{badVersion}' should be rejected.");
        }

        var cmd = JsonSerializer.Deserialize<CommandExecute>(
            root.GetProperty("commandExecuteUnlock").GetRawText(), FrameCodec.JsonOptions);
        Assert.NotNull(cmd);
        Assert.Equal("chal-01", cmd!.UnlockChallenge);
        Assert.Equal("proof-01", cmd.UnlockProof);
        Assert.Equal("pqc-proof-01", cmd.PqcUnlockProof);

        var confirm = JsonSerializer.Deserialize<ConfirmCommand>(
            root.GetProperty("confirmCommand").GetRawText(), FrameCodec.JsonOptions);
        Assert.NotNull(confirm);
        Assert.True(confirm!.Success);
        Assert.Equal("COMPLETED", confirm.State);
        Assert.Equal(50, confirm.VolumeLevel);
        Assert.Equal(75, confirm.BrightnessLevel);
    }

    [Fact]
    public void HandshakeTranscriptVector_MatchesCanonicalByteEncoding()
    {
        var path = Path.Combine(VectorsDir(), "messages.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var tv = doc.RootElement.GetProperty("handshakeTranscript");

        byte[] serverNonce = Convert.FromHexString(tv.GetProperty("serverNonceHex").GetString()!);
        byte[] clientNonce = Convert.FromHexString(tv.GetProperty("clientNonceHex").GetString()!);
        string hostSpki = tv.GetProperty("hostSpkiBase64").GetString()!;
        string phoneSpki = tv.GetProperty("phoneSpkiBase64").GetString()!;
        string expectedHex = tv.GetProperty("expectedTranscriptHex").GetString()!;

        byte[] actual = ReconnectProofVerifier.BuildHandshakeTranscript(serverNonce, clientNonce, hostSpki, phoneSpki);
        Assert.Equal(expectedHex, Convert.ToHexString(actual).ToLowerInvariant());
    }

    [Fact]
    public void ReconnectProofVerifier_ValidatesClassicalProofAndRejectsTampering()
    {
        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string phoneSpki = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        string hostSpki = Convert.ToBase64String(Encoding.UTF8.GetBytes("host-spki-der"));
        byte[] serverNonce = RandomNumberGenerator.GetBytes(32);
        byte[] clientNonce = RandomNumberGenerator.GetBytes(32);

        byte[] transcript = ReconnectProofVerifier.BuildHandshakeTranscript(serverNonce, clientNonce, hostSpki, phoneSpki);
        byte[] signature = phoneKey.SignData(transcript, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        byte[] validProof = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "HANDSHAKE_PROOF",
            signature = Convert.ToBase64String(signature),
            clientNonce = Convert.ToBase64String(clientNonce)
        });

        Assert.True(ReconnectProofVerifier.TryVerifyClassicalProof(
            validProof, phoneSpki, hostSpki, serverNonce, clientNonce, phoneSpki, out string reason), reason);

        byte[] wrongNonce = RandomNumberGenerator.GetBytes(32);
        Assert.False(ReconnectProofVerifier.TryVerifyClassicalProof(
            validProof, phoneSpki, hostSpki, serverNonce, wrongNonce, phoneSpki, out _));

        byte[] tamperedSig = (byte[])signature.Clone();
        tamperedSig[0] ^= 0xFF;
        byte[] badSigProof = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "HANDSHAKE_PROOF",
            signature = Convert.ToBase64String(tamperedSig),
            clientNonce = Convert.ToBase64String(clientNonce)
        });
        Assert.False(ReconnectProofVerifier.TryVerifyClassicalProof(
            badSigProof, phoneSpki, hostSpki, serverNonce, clientNonce, phoneSpki, out _));

        Assert.False(ReconnectProofVerifier.TryVerifyClassicalProof(
            validProof, phoneSpki, hostSpki, serverNonce, clientNonce, "OTHER-SPKI", out _));

        Assert.False(ReconnectProofVerifier.TryVerifyClassicalProof(
            Encoding.UTF8.GetBytes("{not-json"), phoneSpki, hostSpki, serverNonce, clientNonce, phoneSpki, out _));

        byte[] wrongType = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "WRONG_TYPE",
            signature = Convert.ToBase64String(signature),
            clientNonce = Convert.ToBase64String(clientNonce)
        });
        Assert.False(ReconnectProofVerifier.TryVerifyClassicalProof(
            wrongType, phoneSpki, hostSpki, serverNonce, clientNonce, phoneSpki, out _));

        Assert.False(ReconnectProofVerifier.TryVerifyPqcProof(
            validProof, Convert.ToBase64String(new byte[32]), transcript, out _));

        byte[] badPqcProof = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "HANDSHAKE_PROOF",
            pqcSignature = "not-valid-base64!!!"
        });
        Assert.False(ReconnectProofVerifier.TryVerifyPqcProof(
            badPqcProof, Convert.ToBase64String(new byte[32]), transcript, out _));
    }

    [Fact]
    public void PakeVectors_MatchCanonicalConstants()
    {
        var path = Path.Combine(VectorsDir(), "pake.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        Assert.Equal(PakeProtocol.Version, root.GetProperty("version").GetString());
        Assert.Equal(PakeProtocol.AuthKeyDomain, root.GetProperty("authKeyDomain").GetString());
        Assert.Equal(
            root.GetProperty("expectedHostParticipantId").GetString(),
            PakeProtocol.ServerParticipantId(root.GetProperty("hostFingerprint").GetString()!));
        Assert.Equal(
            root.GetProperty("expectedPhoneParticipantId").GetString(),
            PakeProtocol.PhoneParticipantId(root.GetProperty("phoneFingerprint").GetString()!));
    }

    [Fact]
    public void FingerprintUtils_ValidatesSpkiBinding()
    {
        string spki = Convert.ToBase64String(Encoding.UTF8.GetBytes("test-spki-bytes"));
        string? fp = FingerprintUtils.ComputeFromSpkiBase64(spki);
        Assert.NotNull(fp);
        Assert.True(FingerprintUtils.VerifySpkiMatchesFingerprint(spki, fp!));
        Assert.False(FingerprintUtils.VerifySpkiMatchesFingerprint(spki, "00:00:00:00"));
        Assert.Null(FingerprintUtils.ComputeFromSpkiBase64("not-valid-base64!!!"));
    }
}
