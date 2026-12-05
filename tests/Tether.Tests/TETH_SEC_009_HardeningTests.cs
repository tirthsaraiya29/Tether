using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Tether.CommunicationService;
using Tether.CommunicationService.Capabilities;
using Tether.CommunicationService.FileTransfer;
using Tether.CommunicationService.Pairing;
using Tether.CommunicationService.Transport;
using Tether.Shared.Logging;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_009_HardeningTests
{
    // ---- F11: explicit capability grants ----

    [Fact]
    public void CapabilityManager_WildcardDoesNotGrantAnything()
    {
        Assert.False(CapabilityManager.HasCapability(new[] { "*" }, "FILES"));
        Assert.False(CapabilityManager.HasCapability(new[] { "*" }, "TERMINAL"));
        Assert.False(CapabilityManager.HasCapability(new[] { "*" }, "*"));
    }

    [Fact]
    public void CapabilityManager_ContainerScopesDoNotImplyPrivileges()
    {
        Assert.False(CapabilityManager.HasCapability(new[] { "APP_MANAGEMENT" }, "APP_LAUNCH"));
        Assert.False(CapabilityManager.HasCapability(new[] { "SYSTEM_UNLOCK" }, "POWER_ELEVATED"));
        Assert.False(CapabilityManager.HasCapability(new[] { "SYSTEM_CONTROL" }, "POWER_ELEVATED"));
    }

    [Fact]
    public void CapabilityManager_ExplicitGrantSucceeds()
    {
        Assert.True(CapabilityManager.HasCapability(new[] { "APP_LAUNCH" }, "APP_LAUNCH"));
        Assert.True(CapabilityManager.HasCapability(new[] { "power_elevated" }, "POWER_ELEVATED"));
        Assert.True(CapabilityManager.HasCapability(new[] { "FILES" }, "FILES"));
    }

    // ---- F07/F08: pairing grants and proof key derivation ----

    [Fact]
    public void PairingManager_SensitiveCapabilitiesRequireExplicitApproval()
    {
        var granted = PairingManager.ResolveGrantedCapabilities(
            "FILES,TERMINAL,WINDOWS_ADMIN,POWER_ELEVATED",
            new[] { "TERMINAL" });

        Assert.Contains("TERMINAL", granted);
        Assert.DoesNotContain("FILES", granted);
        Assert.DoesNotContain("WINDOWS_ADMIN", granted);
        Assert.DoesNotContain("POWER_ELEVATED", granted);
        Assert.DoesNotContain("*", granted);
    }

    [Fact]
    public void PairingManager_UnrequestedApprovalIsIgnored()
    {
        var granted = PairingManager.ResolveGrantedCapabilities(
            "FILES",
            new[] { "TERMINAL", "POWER_ELEVATED" });

        Assert.DoesNotContain("TERMINAL", granted);
        Assert.DoesNotContain("POWER_ELEVATED", granted);
    }

    [Fact]
    public void PairingManager_OldClientWithoutCapabilities_GetsOnlySafeGrants()
    {
        var granted = PairingManager.ResolveGrantedCapabilities("", Array.Empty<string>());
        Assert.DoesNotContain("TERMINAL", granted);
        Assert.DoesNotContain("INPUT", granted);
        Assert.DoesNotContain("WINDOWS_ADMIN", granted);
        Assert.Contains("NOTIFICATIONS", granted);
        Assert.Contains("MEDIA", granted);
        Assert.DoesNotContain("FILES", granted);
        Assert.DoesNotContain("APP_LAUNCH", granted);
    }

    [Fact]
    public void PairingManager_UsesStandardPakeProtocol()
    {
        // The PIN must be a PAKE password, not the input to an offline-verifiable KDF proof.
        Assert.Equal("JPAKE-v1", PakeProtocol.Version);
        // Domain separation is versioned with the current PQC-first pairing suite.
        Assert.Equal("TETHER-PAIRING-JPAKE-v5-CNSA2-MLKEM1024-MLDSA87", PakeProtocol.AuthKeyDomain);
    }

    // ---- F03: local UI token storage ----

    [Fact]
    public void LocalUiToken_IsEncryptedAtRest_AndScopeIsExplicit()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tether_token_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new TokenStore(dir, null, FallbackCredentialTestProtector.Wrap, FallbackCredentialTestProtector.Unwrap);
            string token = store.GetOrCreateLocalUiToken();

            string file = Path.Combine(dir, "local_ui_token.dat");
            Assert.True(File.Exists(file));
            byte[] raw = File.ReadAllBytes(file);
            Assert.DoesNotContain(token, Encoding.UTF8.GetString(raw));

            Assert.True(LocalUiTokenFile.TryReadTokenForTesting(file, out var record, FallbackCredentialTestProtector.Unwrap));
            Assert.Equal(token, record!.Token);
            Assert.True(record.ExpiresUtc - DateTimeOffset.UtcNow > TimeSpan.FromDays(6));

            Assert.True(store.ValidateToken(token, "LOCAL_UI", "FILES"));
            Assert.False(store.ValidateToken(token, "LOCAL_UI", "TERMINAL"));
            Assert.False(store.ValidateToken(token, "LOCAL_UI", "*"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void GenerateToken_StripsWildcardCapability()
    {
        var store = new TokenStore(Path.Combine(Path.GetTempPath(), "tether_token_" + Guid.NewGuid().ToString("N")));
        string token = store.GenerateToken(TimeSpan.FromMinutes(5), "dev", new[] { "*", "FILES" });

        Assert.True(store.ValidateToken(token, "dev", "FILES"));
        Assert.False(store.ValidateToken(token, "dev", "TERMINAL"));
    }

    // ---- F06: TLS client certificate binding ----

    private static X509Certificate2 CreateCert(DateTimeOffset notBefore, DateTimeOffset notAfter, out string spki)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=TetherTestDevice", key, HashAlgorithmName.SHA256);
        var cert = req.CreateSelfSigned(notBefore, notAfter);
        spki = Convert.ToBase64String(cert.PublicKey.ExportSubjectPublicKeyInfo());
        return cert;
    }

    [Fact]
    public void TlsBinding_ValidCertificateMatchingPinnedKey_IsAccepted()
    {
        using var cert = CreateCert(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), out string spki);
        Assert.True(TetherSession.ValidateClientCertificateBinding(cert, spki));
    }

    [Fact]
    public void TlsBinding_ExpiredCertificate_IsRejected()
    {
        using var cert = CreateCert(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(-5), out string spki);
        Assert.False(TetherSession.ValidateClientCertificateBinding(cert, spki));
    }

    [Fact]
    public void TlsBinding_WrongIdentity_IsRejected()
    {
        using var cert = CreateCert(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), out _);
        using var other = CreateCert(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), out string otherSpki);
        Assert.False(TetherSession.ValidateClientCertificateBinding(cert, otherSpki));
    }

    [Fact]
    public void TlsBinding_MissingCertificate_IsRejected()
    {
        Assert.False(TetherSession.ValidateClientCertificateBinding(null, "whatever"));
        using var cert = CreateCert(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), out _);
        Assert.False(TetherSession.ValidateClientCertificateBinding(cert, ""));
    }

    // ---- F05: least-privilege session tokens ----

    [Fact]
    public void DesktopHelperTokens_MustBeMediumIntegrityOrLower()
    {
        Assert.True(HardwareExecutor.IsIntegrityLevelAtMostMedium(0x1000)); // Low
        Assert.True(HardwareExecutor.IsIntegrityLevelAtMostMedium(0x2000)); // Medium
        Assert.False(HardwareExecutor.IsIntegrityLevelAtMostMedium(0x2100)); // Medium+
        Assert.False(HardwareExecutor.IsIntegrityLevelAtMostMedium(0x3000)); // High
        Assert.False(HardwareExecutor.IsIntegrityLevelAtMostMedium(0x4000)); // System
    }

    // ---- F02: service pipe ACL ----

    [Fact]
    public void ServicePipeAcl_DoesNotGrantAuthenticatedUsers()
    {
        var security = PipeServer.CreatePipeSecurity();
        var rules = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));

        var authenticatedUsers = new System.Security.Principal.SecurityIdentifier(
            System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null);

        bool grantsAuthenticatedUsers = rules.Cast<System.IO.Pipes.PipeAccessRule>()
            .Any(r => r.AccessControlType == System.Security.AccessControl.AccessControlType.Allow &&
                      r.IdentityReference.Equals(authenticatedUsers));

        Assert.False(grantsAuthenticatedUsers);
        Assert.Contains(rules.Cast<System.IO.Pipes.PipeAccessRule>(),
            r => r.AccessControlType == System.Security.AccessControl.AccessControlType.Deny &&
                 r.IdentityReference is System.Security.Principal.SecurityIdentifier sid &&
                 sid.IsWellKnown(System.Security.Principal.WellKnownSidType.NetworkSid));
    }

    // ---- Newly reported: log redaction ----

    [Fact]
    public void LogSanitizer_RedactsSecrets()
    {
        string message =
            "Bearer abcdef0123456789abcdef password=hunter2 token:abc123 hexPayload=DEADBEEF " +
            "key=" + new string('A', 80);

        string sanitized = SerilogTetherLogger.SanitizeLogInput(message);

        Assert.DoesNotContain("hunter2", sanitized);
        Assert.DoesNotContain("abcdef0123456789", sanitized);
        Assert.DoesNotContain(new string('A', 80), sanitized);
    }

    [Fact]
    public void LogSanitizer_KeepsOrdinaryDiagnosticsAndRemovesNewlines()
    {
        string sanitized = SerilogTetherLogger.SanitizeLogInput("Session started\r\nfor device fp-1");
        Assert.Equal("Session startedfor device fp-1", sanitized);
    }

    [Fact]
    public void LogSanitizer_RedactsPrefixedAndQuotedSecretsAndFormatControls()
    {
        string sanitized = SerilogTetherLogger.SanitizeLogInput(
            "access_token=abc123 client_secret=\"secret value with spaces\" api_key=key-material pairing_code=123456 safe=visible\u202Ehidden");

        Assert.DoesNotContain("abc123", sanitized);
        Assert.DoesNotContain("secret value with spaces", sanitized);
        Assert.DoesNotContain("key-material", sanitized);
        Assert.DoesNotContain("123456", sanitized);
        Assert.DoesNotContain('\u202E', sanitized);
        Assert.Contains("access_token=<redacted>", sanitized);
        Assert.Contains("client_secret=<redacted>", sanitized);
        Assert.Contains("api_key=<redacted>", sanitized);
        Assert.Contains("pairing_code=<redacted>", sanitized);
        Assert.Contains("safe=visible", sanitized);
    }

    [Fact]
    public void LogSanitizer_RedactsQuotedJsonKeysAndSecretsSplitByFormatControls()
    {
        string message = "{\"password\":\"json-secret\",\"api_key\":\"json-api-key\"} " +
                         "pa\u200Bssword=hidden-by-zero-width";
        string sanitized = SerilogTetherLogger.SanitizeLogInput(message);

        Assert.DoesNotContain("json-secret", sanitized);
        Assert.DoesNotContain("json-api-key", sanitized);
        Assert.DoesNotContain("hidden-by-zero-width", sanitized);
        Assert.DoesNotContain('\u200B', sanitized);
    }

    [Fact]
    public void LogSanitizer_BoundsLineLength()
    {
        string sanitized = SerilogTetherLogger.SanitizeLogInput(new string('x', 10_000));
        Assert.True(sanitized.Length <= 4100);
    }
}
