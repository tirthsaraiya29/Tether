using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Tether.CommunicationService.FileTransfer;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public sealed class TETH_SEC_019_HardeningAndAttestationTests
{
    [Fact]
    public void PairingThrottleStore_PersistsAcrossRestarts_AndAppliesEscalatingCooldowns()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"tether_throttle_dir_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string tempFile = Path.Combine(tempDir, "throttle.json");
        try
        {
            var now = DateTimeOffset.UtcNow;
            var store1 = new PairingThrottleStore(tempFile);
            Assert.False(store1.IsThrottled("192.168.1.50", nowUtc: now));

            store1.RecordFailure("192.168.1.50", nowUtc: now);
            store1.RecordFailure("192.168.1.50", nowUtc: now);
            Assert.False(store1.IsThrottled("192.168.1.50", nowUtc: now));

            // 3rd failure triggers 5-second escalating cooldown.
            store1.RecordFailure("192.168.1.50", nowUtc: now);
            Assert.True(store1.IsThrottled("192.168.1.50", nowUtc: now.AddSeconds(2)));

            // Simulate service restart: new instance loads persisted throttle state.
            var store2 = new PairingThrottleStore(tempFile);
            Assert.True(store2.IsThrottled("192.168.1.50", nowUtc: now.AddSeconds(2)));
            Assert.False(store2.IsThrottled("192.168.1.50", nowUtc: now.AddSeconds(6)));

            // Never permanently locks out after the failure window expires.
            Assert.False(store2.IsThrottled("192.168.1.50", nowUtc: now + PairingThrottleStore.SourceFailureWindow + TimeSpan.FromSeconds(1)));
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public async Task PairingThrottleStore_ConcurrentFailures_DoNotBypassLimit()
    {
        var store = new PairingThrottleStore();
        var now = DateTimeOffset.UtcNow;
        var tasks = new List<Task>();
        for (int i = 0; i < 16; i++)
        {
            tasks.Add(Task.Run(() => store.RecordFailure("10.0.0.99", nowUtc: now)));
        }
        await Task.WhenAll(tasks);
        Assert.True(store.IsThrottled("10.0.0.99", nowUtc: now));
    }

    [Fact]
    public async Task PairingThrottleStore_IndependentInstancesSerializePersistentUpdates()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"tether_throttle_process_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string statePath = Path.Combine(tempDir, "throttle.json");
        try
        {
            var first = new PairingThrottleStore(statePath);
            var second = new PairingThrottleStore(statePath);
            var now = DateTimeOffset.UtcNow;
            var tasks = Enumerable.Range(0, 40)
                .Select(i => Task.Run(() => (i % 2 == 0 ? first : second).RecordFailure("203.0.113.77", nowUtc: now)))
                .ToArray();

            await Task.WhenAll(tasks);

            Assert.True(first.IsThrottled("203.0.113.77", nowUtc: now));
            Assert.True(second.IsThrottled("203.0.113.77", nowUtc: now));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void TokenStore_RevokeTokensForDevice_OnlyRevokesTargetDevice()
    {
        var store = new TokenStore(Path.Combine(Path.GetTempPath(), $"tether_tok_{Guid.NewGuid():N}"));
        string tokA1 = store.GenerateToken(TimeSpan.FromMinutes(15), "FP_DEVICE_A", new[] { "FILES" });
        string tokA2 = store.GenerateToken(TimeSpan.FromMinutes(15), "FP_DEVICE_A", new[] { "FILES" });
        string tokB1 = store.GenerateToken(TimeSpan.FromMinutes(15), "FP_DEVICE_B", new[] { "FILES" });

        int revoked = store.RevokeTokensForDevice("FP_DEVICE_A");
        Assert.Equal(2, revoked);
        Assert.False(store.ValidateToken(tokA1, "FP_DEVICE_A"));
        Assert.False(store.ValidateToken(tokA2, "FP_DEVICE_A"));
        Assert.True(store.ValidateToken(tokB1, "FP_DEVICE_B"));
    }

    [Fact]
    public void AndroidAttestationVerifier_ValidStrongBoxChain_WithChallengeBinding_Succeeds()
    {
        var store = new AttestationChallengeStore();
        byte[]? challenge = store.IssueChallenge("FP_PHONE_1");
        Assert.NotNull(challenge);
        Assert.True(store.TryConsumeChallenge("FP_PHONE_1", challenge!));
        // Single-use: replay must fail.
        Assert.False(store.TryConsumeChallenge("FP_PHONE_1", challenge!));

        byte[] sigDigest = SHA256.HashData(Encoding.UTF8.GetBytes("release-apk-cert"));
        string sigDigestHex = Convert.ToHexString(sigDigest);

        var (chain, rootDer, leafEcdsa) = CreateSyntheticAttestationChain(
            challenge!,
            AndroidSecurityLevel.StrongBox,
            AndroidSecurityLevel.StrongBox,
            deviceLocked: true,
            bootState: AndroidVerifiedBootState.Verified,
            packageName: "com.tether.phone",
            sigDigest: sigDigest,
            leafSerial: 12345);

        using (leafEcdsa)
        {
            byte[] phoneSpki = new byte[] { 1, 2, 3, 4, 5, 6 };
            byte[] toSign = new byte[challenge!.Length + phoneSpki.Length];
            Buffer.BlockCopy(challenge, 0, toSign, 0, challenge.Length);
            Buffer.BlockCopy(phoneSpki, 0, toSign, challenge.Length, phoneSpki.Length);
            byte[] bindingSig = leafEcdsa.SignData(toSign, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

            var policy = new AndroidAttestationPolicy(
                ExpectedPackageName: "com.tether.phone",
                ExpectedSignatureSha256Hex: new[] { sigDigestHex },
                TrustedRootCertificatesDer: new[] { rootDer },
                RevokedSerialHexSet: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                RequireRevocationList: true,
                RevocationListIssuedAtUtc: DateTimeOffset.UtcNow);

            var result = AndroidAttestationVerifier.VerifyWithBinding(chain, challenge, phoneSpki, bindingSig, policy);
            Assert.True(result.IsValid, result.Reason);
            Assert.Equal(AndroidSecurityLevel.StrongBox, result.AttestationSecurityLevel);
            Assert.True(result.DeviceLocked);

            var (bypassChain, bypassRootDer, bypassLeafEcdsa) = CreateSyntheticAttestationChain(
                challenge, AndroidSecurityLevel.StrongBox, AndroidSecurityLevel.StrongBox, true, AndroidVerifiedBootState.Verified, "com.tether.phone.bypass", sigDigest, 1005);
            using (bypassLeafEcdsa)
            {
                var bypassBasePolicy = policy with { TrustedRootCertificatesDer = new[] { bypassRootDer } };
                Assert.False(AndroidAttestationVerifier.Verify(bypassChain, challenge, bypassBasePolicy).IsValid);
                var bypassAllowedPolicy = bypassBasePolicy with { AdditionalAllowedPackageNames = new[] { "com.tether.phone.bypass" } };
                Assert.True(AndroidAttestationVerifier.Verify(bypassChain, challenge, bypassAllowedPolicy).IsValid);
            }
        }
    }

    [Fact]
    public void AndroidAttestationVerifier_RejectsSoftwareLevel_UnlockedBootloader_AndRevokedCert()
    {
        byte[] challenge = RandomNumberGenerator.GetBytes(32);
        byte[] sigDigest = SHA256.HashData(Encoding.UTF8.GetBytes("release-apk-cert"));
        var policyBase = new AndroidAttestationPolicy(
            ExpectedPackageName: "com.tether.phone",
            ExpectedSignatureSha256Hex: new[] { Convert.ToHexString(sigDigest) },
            RevokedSerialHexSet: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            RequireRevocationList: true,
            RevocationListIssuedAtUtc: DateTimeOffset.UtcNow);

        // 1. Software security level rejected
        var (swChain, swRoot, swLeaf) = CreateSyntheticAttestationChain(
            challenge, AndroidSecurityLevel.Software, AndroidSecurityLevel.Software, true, AndroidVerifiedBootState.Verified, "com.tether.phone", sigDigest, 1001);
        using (swLeaf)
        {
            var res = AndroidAttestationVerifier.Verify(swChain, challenge, policyBase with { TrustedRootCertificatesDer = new[] { swRoot } });
            Assert.False(res.IsValid);
        }

        // 2. Unlocked bootloader rejected
        var (ulChain, ulRoot, ulLeaf) = CreateSyntheticAttestationChain(
            challenge, AndroidSecurityLevel.StrongBox, AndroidSecurityLevel.StrongBox, false, AndroidVerifiedBootState.Unverified, "com.tether.phone", sigDigest, 1002);
        using (ulLeaf)
        {
            var res = AndroidAttestationVerifier.Verify(ulChain, challenge, policyBase with { TrustedRootCertificatesDer = new[] { ulRoot } });
            Assert.False(res.IsValid);
        }

        // 3. Revoked serial rejected
        var (revChain, revRoot, revLeaf) = CreateSyntheticAttestationChain(
            challenge, AndroidSecurityLevel.StrongBox, AndroidSecurityLevel.StrongBox, true, AndroidVerifiedBootState.Verified, "com.tether.phone", sigDigest, 0xCAFE);
        using (revLeaf)
        {
            var revokedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cafe" };
            var res = AndroidAttestationVerifier.Verify(revChain, challenge, policyBase with { TrustedRootCertificatesDer = new[] { revRoot }, RevokedSerialHexSet = revokedSet });
            Assert.False(res.IsValid);
        }

        // 4. Missing or malformed application signing pin fails closed
        var (pinChain, pinRoot, pinLeaf) = CreateSyntheticAttestationChain(
            challenge, AndroidSecurityLevel.StrongBox, AndroidSecurityLevel.StrongBox, true, AndroidVerifiedBootState.Verified, "com.tether.phone", sigDigest, 1003);
        using (pinLeaf)
        {
            var missingPinRes = AndroidAttestationVerifier.Verify(pinChain, challenge, policyBase with
            {
                TrustedRootCertificatesDer = new[] { pinRoot },
                ExpectedSignatureSha256Hex = Array.Empty<string>()
            });
            Assert.False(missingPinRes.IsValid);

            var wrongPinRes = AndroidAttestationVerifier.Verify(pinChain, challenge, policyBase with
            {
                TrustedRootCertificatesDer = new[] { pinRoot },
                ExpectedSignatureSha256Hex = new[] { new string('A', 64) }
            });
            Assert.False(wrongPinRes.IsValid);

            // 5. Missing or stale revocation list fails closed
            var missingCrlRes = AndroidAttestationVerifier.Verify(pinChain, challenge, policyBase with
            {
                TrustedRootCertificatesDer = new[] { pinRoot },
                RevokedSerialHexSet = null,
                RequireRevocationList = true
            });
            Assert.False(missingCrlRes.IsValid);

            var staleCrlRes = AndroidAttestationVerifier.Verify(pinChain, challenge, policyBase with
            {
                TrustedRootCertificatesDer = new[] { pinRoot },
                RevocationListIssuedAtUtc = DateTimeOffset.UtcNow.AddHours(-48)
            });
            Assert.False(staleCrlRes.IsValid);
        }
    }

    [Fact]
    public void PairingThrottleStore_CorruptStateFailsClosed_UntilAdminReset_AndBlocksDistributedGuessing()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"tether_corrupt_dir_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string tempFile = Path.Combine(tempDir, "throttle.json");
        try
        {
            File.WriteAllText(tempFile, "{ corrupt json !!!");
            var corruptStore = new PairingThrottleStore(tempFile);
            Assert.True(corruptStore.IsInSafeFailureState);
            Assert.True(corruptStore.IsThrottled("192.168.1.10"));

            corruptStore.ResetByAdministrator();
            Assert.False(corruptStore.IsInSafeFailureState);
            Assert.False(corruptStore.IsThrottled("192.168.1.10"));

            // Distributed guessing across distinct IPs hits global budget
            var now = DateTimeOffset.UtcNow;
            for (int i = 0; i < PairingThrottleStore.MaxFailuresGlobal; i++)
            {
                corruptStore.RecordFailure($"10.1.0.{i}", $"DEV_{i}", now);
            }
            Assert.True(corruptStore.IsThrottled("10.2.0.1", "DEV_NEW", now));

            // Per-device throttling across rotating IPs
            corruptStore.ResetByAdministrator();
            for (int i = 0; i < 3; i++)
            {
                corruptStore.RecordFailure($"10.3.0.{i}", "TARGET_PHONE", now);
            }
            Assert.True(corruptStore.IsThrottled("10.3.0.99", "TARGET_PHONE", now.AddSeconds(1)));

            // Missing/empty source is still tracked and throttled
            corruptStore.ResetByAdministrator();
            for (int i = 0; i < 3; i++)
            {
                corruptStore.RecordFailure("", null, now);
            }
            Assert.True(corruptStore.IsThrottled("", null, now.AddSeconds(1)));
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    private static (List<byte[]> Chain, byte[] RootDer, ECDsa LeafSigner) CreateSyntheticAttestationChain(
        byte[] challenge,
        AndroidSecurityLevel attLevel,
        AndroidSecurityLevel kmLevel,
        bool deviceLocked,
        AndroidVerifiedBootState bootState,
        string packageName,
        byte[] sigDigest,
        long leafSerial)
    {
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

        var rootOfTrust = new DerSequence(new DerOctetString(new byte[32]), DerBoolean.GetInstance(deviceLocked), new DerEnumerated((int)bootState), new DerOctetString(new byte[32]));
        var teeEnforced = new DerSequence(new DerTaggedObject(true, 704, rootOfTrust));

        var pkgInfo = new DerSequence(new DerOctetString(Encoding.UTF8.GetBytes(packageName)), new DerInteger(1));
        var appId = new DerSequence(new DerSet((Asn1Encodable)pkgInfo), new DerSet(new DerOctetString(sigDigest)));
        var swEnforced = new DerSequence(new DerTaggedObject(true, 709, new DerOctetString(appId.GetDerEncoded())));

        var keyDesc = new DerSequence(
            new DerInteger(3),
            new DerEnumerated((int)attLevel),
            new DerInteger(4),
            new DerEnumerated((int)kmLevel),
            new DerOctetString(challenge),
            new DerOctetString(Array.Empty<byte>()),
            swEnforced,
            teeEnforced);

        var leafGen = new X509V3CertificateGenerator();
        leafGen.SetSerialNumber(BigInteger.ValueOf(leafSerial));
        leafGen.SetIssuerDN(new X509Name("CN=Test Google Attestation Root"));
        leafGen.SetSubjectDN(new X509Name("CN=TetherAndroidAttestation"));
        leafGen.SetNotBefore(DateTime.UtcNow.AddDays(-1));
        leafGen.SetNotAfter(DateTime.UtcNow.AddDays(30));
        leafGen.SetPublicKey(leafBcPub);
        leafGen.AddExtension(new DerObjectIdentifier(AndroidAttestationVerifier.KeyDescriptionOid), false, keyDesc);
        X509Certificate leafCert = leafGen.Generate(new Asn1SignatureFactory("SHA256withECDSA", rootKeys.Private, random));

        byte[] rootDer = rootCert.GetEncoded();
        var chain = new List<byte[]> { leafCert.GetEncoded(), rootDer };
        var exportedLeaf = ECDsa.Create();
        exportedLeaf.ImportPkcs8PrivateKey(leafEcdsa.ExportPkcs8PrivateKey(), out _);
        return (chain, rootDer, exportedLeaf);
    }
}
