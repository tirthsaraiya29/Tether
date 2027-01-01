using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.Shared.Authorization;
using Tether.Shared.Pairing;
using Tether.Shared.Protocol;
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
        Assert.Equal(expectedVersion, ProtocolVersion.Current);

        var validInit = JsonSerializer.Deserialize<HandshakeInit>(
            root.GetProperty("handshakeInit").GetRawText(), FrameCodec.JsonOptions);
        Assert.NotNull(validInit);
        Assert.True(SessionPolicy.ValidateHandshakeInit(validInit, out string okReason), okReason);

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
    public void PakeVectors_MatchCanonicalConstants()
    {
        var path = Path.Combine(VectorsDir(), "pake.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        Assert.Equal(root.GetProperty("version").GetString(), PakeProtocol.Version);
        Assert.Equal(root.GetProperty("authKeyDomain").GetString(), PakeProtocol.AuthKeyDomain);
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
