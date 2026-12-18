using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Tether.LinuxDaemon.FileTransfer;
using Tether.Shared.Security;
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxSecurityHardeningTests
{
    [Fact]
    public void LinuxTokenStore_StripsWildcard_RejectsUnbound_AndRevokesForDevice()
    {
        var store = new LinuxTokenStore();
        string unbound = store.GenerateToken(TimeSpan.FromMinutes(10), deviceFingerprint: null, capabilities: new[] { "*", "FILES" });
        Assert.False(store.ValidateToken(unbound, "FILES", "DEVICE_A"));
        Assert.False(store.ValidateToken(unbound, "*", "DEVICE_A"));

        string boundA = store.GenerateToken(TimeSpan.FromMinutes(10), deviceFingerprint: "DEVICE_A", capabilities: new[] { "*", "FILES" });
        string boundB = store.GenerateToken(TimeSpan.FromMinutes(10), deviceFingerprint: "DEVICE_B", capabilities: new[] { "FILES" });
        Assert.False(store.ValidateToken(boundA, "*", "DEVICE_A"));
        Assert.True(store.ValidateToken(boundA, "FILES", "DEVICE_A"));
        Assert.False(store.ValidateToken(boundA, "FILES", "DEVICE_B"));

        store.RevokeDeviceTokens("DEVICE_A");
        Assert.False(store.ValidateToken(boundA, "FILES", "DEVICE_A"));
        Assert.True(store.ValidateToken(boundB, "FILES", "DEVICE_B"));
    }

    [Fact]
    public void PairingThrottleStore_PersistsAcrossDaemonRestarts()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"tether_linux_throttle_{Guid.NewGuid():N}.json");
        try
        {
            var now = DateTimeOffset.UtcNow;
            var store1 = new PairingThrottleStore(tempFile);
            store1.RecordFailure("192.168.1.77", nowUtc: now);
            store1.RecordFailure("192.168.1.77", nowUtc: now);
            store1.RecordFailure("192.168.1.77", nowUtc: now);

            var store2 = new PairingThrottleStore(tempFile);
            Assert.True(store2.IsThrottled("192.168.1.77", nowUtc: now.AddSeconds(1)));
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public void AndroidAttestationVerifier_VerifiesStrongBoxChain_AndRejectsSpoofed()
    {
        var store = new AttestationChallengeStore();
        byte[]? challenge = store.IssueChallenge("FP_LINUX_PHONE");
        Assert.NotNull(challenge);
        Assert.True(store.TryConsumeChallenge("FP_LINUX_PHONE", challenge!));
        Assert.False(store.TryConsumeChallenge("FP_LINUX_PHONE", challenge!));

        byte[] sigDigest = SHA256.HashData(Encoding.UTF8.GetBytes("release-apk-cert"));
        var random = new SecureRandom();
        var rootKp = GeneratorUtilities.GetKeyPairGenerator("EC");
        rootKp.Init(new KeyGenerationParameters(random, 256));
        AsymmetricCipherKeyPair rootKeys = rootKp.GenerateKeyPair();

        var rootGen = new X509V3CertificateGenerator();
        rootGen.SetSerialNumber(BigInteger.ValueOf(1));
        rootGen.SetIssuerDN(new X509Name("CN=Test Google Attestation Root"));
        rootGen.SetSubjectDN(new X509Name("CN=Test Google Attestation Root"));
        rootGen.SetNotBefore(DateTime.UtcNow.AddDays(-1));
        rootGen.SetNotAfter(DateTime.UtcNow.AddDays(30));
        rootGen.SetPublicKey(rootKeys.Public);
        rootGen.AddExtension(X509Extensions.BasicConstraints, true, new BasicConstraints(true));
        X509Certificate rootCert = rootGen.Generate(new Asn1SignatureFactory("SHA256withECDSA", rootKeys.Private, random));

        using var leafEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var leafPubInfo = SubjectPublicKeyInfo.GetInstance(leafEcdsa.ExportSubjectPublicKeyInfo());
        var leafBcPub = PublicKeyFactory.CreateKey(leafPubInfo);

        var rootOfTrust = new DerSequence(new DerOctetString(new byte[32]), DerBoolean.GetInstance(true), new DerEnumerated(0), new DerOctetString(new byte[32]));
        var teeEnforced = new DerSequence(new DerTaggedObject(true, 704, rootOfTrust));
        var pkgInfo = new DerSequence(new DerOctetString(Encoding.UTF8.GetBytes("com.tether.phone")), new DerInteger(1));
        var appId = new DerSequence(new DerSet((Asn1Encodable)pkgInfo), new DerSet(new DerOctetString(sigDigest)));
        var swEnforced = new DerSequence(new DerTaggedObject(true, 709, new DerOctetString(appId.GetDerEncoded())));
        var keyDesc = new DerSequence(
            new DerInteger(3), new DerEnumerated(2), new DerInteger(4), new DerEnumerated(2),
            new DerOctetString(challenge!), new DerOctetString(Array.Empty<byte>()), swEnforced, teeEnforced);

        var leafGen = new X509V3CertificateGenerator();
        leafGen.SetSerialNumber(BigInteger.ValueOf(42));
        leafGen.SetIssuerDN(new X509Name("CN=Test Google Attestation Root"));
        leafGen.SetSubjectDN(new X509Name("CN=TetherAndroidAttestation"));
        leafGen.SetNotBefore(DateTime.UtcNow.AddDays(-1));
        leafGen.SetNotAfter(DateTime.UtcNow.AddDays(30));
        leafGen.SetPublicKey(leafBcPub);
        leafGen.AddExtension(new DerObjectIdentifier(AndroidAttestationVerifier.KeyDescriptionOid), false, keyDesc);
        X509Certificate leafCert = leafGen.Generate(new Asn1SignatureFactory("SHA256withECDSA", rootKeys.Private, random));

        byte[] phoneSpki = new byte[] { 1, 2, 3, 4 };
        byte[] toSign = new byte[challenge!.Length + phoneSpki.Length];
        Buffer.BlockCopy(challenge, 0, toSign, 0, challenge.Length);
        Buffer.BlockCopy(phoneSpki, 0, toSign, challenge.Length, phoneSpki.Length);
        byte[] bindingSig = leafEcdsa.SignData(toSign, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        var policy = new AndroidAttestationPolicy(
            ExpectedPackageName: "com.tether.phone",
            ExpectedSignatureSha256Hex: new[] { Convert.ToHexString(sigDigest) },
            TrustedRootCertificatesDer: new[] { rootCert.GetEncoded() },
            RevokedSerialHexSet: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            RequireRevocationList: true,
            RevocationListIssuedAtUtc: DateTimeOffset.UtcNow);

        var chain = new List<byte[]> { leafCert.GetEncoded(), rootCert.GetEncoded() };
        var res = AndroidAttestationVerifier.VerifyWithBinding(chain, challenge, phoneSpki, bindingSig, policy);
        Assert.True(res.IsValid, res.Reason);

        // Negative attestation tests: tampered binding signature, replayed/wrong challenge,
        // wrong package policy, and revoked attestation certificate must all fail closed.
        byte[] tamperedBindingSig = (byte[])bindingSig.Clone();
        tamperedBindingSig[0] ^= 0x01;
        Assert.False(AndroidAttestationVerifier.VerifyWithBinding(chain, challenge, phoneSpki, tamperedBindingSig, policy).IsValid);
        var wrongChallenge = new byte[challenge!.Length];
        wrongChallenge[0] ^= 0x01;
        Assert.False(AndroidAttestationVerifier.VerifyWithBinding(chain, wrongChallenge, phoneSpki, bindingSig, policy).IsValid);
        Assert.False(AndroidAttestationVerifier.VerifyWithBinding(chain, challenge, phoneSpki, bindingSig,
            policy with { ExpectedPackageName = "com.attacker.phone" }).IsValid);
        Assert.False(AndroidAttestationVerifier.VerifyWithBinding(chain, challenge, phoneSpki, bindingSig,
            policy with { RevokedSerialHexSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2a" } }).IsValid);

        var revoked = AndroidAttestationVerifier.ParseGoogleRevocationListJson("{\"entries\":{\"2a\":{\"status\":\"REVOKED\"},\"ff\":{\"status\":\"VALID\"}}}");
        Assert.Contains("2a", revoked);
        Assert.DoesNotContain("ff", revoked);

        var state = new SessionAttestationState();
        Assert.False(state.IsCurrentlyValid());
        state.RecordResult(res);
        Assert.True(state.IsCurrentlyValid());
        state.Invalidate("device_revoked");
        Assert.False(state.IsCurrentlyValid());
        Assert.True(state.HasFailed);
    }

    [Fact]
    public void PairingThrottleStore_TamperedEnvelopeFailsClosed()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "tether_tamper_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string tempFile = Path.Combine(tempDir, "throttle.json");
        try
        {
            var now = DateTimeOffset.UtcNow;
            var store = new PairingThrottleStore(tempFile);
            store.RecordFailure("192.168.1.77", nowUtc: now);
            Assert.False(store.IsInSafeFailureState);

            string json = File.ReadAllText(tempFile);
            File.WriteAllText(tempFile, json.Replace("\"GlobalCount\":1", "\"GlobalCount\":0"));
            var tampered = new PairingThrottleStore(tempFile);
            Assert.True(tampered.IsInSafeFailureState);
            Assert.True(tampered.IsThrottled("192.168.1.77", nowUtc: now));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void PairingThrottleStore_RejectsSymlinkedLockFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        string tempDir = Path.Combine(Path.GetTempPath(), "tether_locklink_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string tempFile = Path.Combine(tempDir, "throttle.json");
        string lockTarget = Path.Combine(tempDir, "target.txt");
        try
        {
            File.WriteAllText(lockTarget, "unchanged");
            File.CreateSymbolicLink(tempFile + ".lock", lockTarget);

            var store = new PairingThrottleStore(tempFile);
            store.RecordFailure("192.168.1.88");

            Assert.True(store.IsInSafeFailureState);
            Assert.Equal("unchanged", File.ReadAllText(lockTarget));
            Assert.False(File.Exists(tempFile));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void PairingThrottleStore_CorruptStateFailsClosed_AndBlocksDistributedGuessing()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"tether_linux_corrupt_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, "{ corrupt json !!!");
            var corruptStore = new PairingThrottleStore(tempFile);
            Assert.True(corruptStore.IsInSafeFailureState);
            Assert.True(corruptStore.IsThrottled("192.168.1.10"));

            corruptStore.ResetByAdministrator();
            Assert.False(corruptStore.IsInSafeFailureState);
            Assert.False(corruptStore.IsThrottled("192.168.1.10"));

            var now = DateTimeOffset.UtcNow;
            for (int i = 0; i < PairingThrottleStore.MaxFailuresGlobal; i++)
            {
                corruptStore.RecordFailure($"10.1.0.{i}", $"DEV_{i}", now);
            }
            Assert.True(corruptStore.IsThrottled("10.2.0.1", "DEV_NEW", now));
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }
}
