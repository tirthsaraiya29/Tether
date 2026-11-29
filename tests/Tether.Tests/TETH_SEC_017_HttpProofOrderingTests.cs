using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Tether.CommunicationService.FileTransfer;
using Tether.CommunicationService.Trust;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_017_HttpProofOrderingTests
{
    private sealed class Fixture : IDisposable
    {
        public ECDsa PhoneKey { get; }
        public string PhoneSpki { get; }
        public string PhoneFingerprint { get; }
        public string Token { get; }
        public string ServerSpki { get; }
        public FileTransferAuthMiddleware Middleware { get; }
        public bool NextCalled;
        public string Dir { get; }

        public Fixture(bool grantFiles = true)
        {
            var logger = new TestLogger();
            Dir = Path.Combine(Path.GetTempPath(), "tether_http_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);

            PhoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            PhoneSpki = Convert.ToBase64String(PhoneKey.ExportSubjectPublicKeyInfo());
            PhoneFingerprint = TrustStore.ComputeFingerprintOrNull(PhoneSpki)!;

            using (var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                ServerSpki = Convert.ToBase64String(serverKey.ExportSubjectPublicKeyInfo());
            }

            var trust = new TrustStore(logger, Dir);
            trust.AddOrUpdate(PhoneFingerprint, "Phone", PhoneSpki,
                grantFiles ? new[] { "FILES" } : Array.Empty<string>(), "2.0");

            var tokens = new TokenStore(Dir, logger);
            Token = tokens.GenerateToken(TimeSpan.FromMinutes(5), PhoneFingerprint,
                grantFiles ? new[] { "FILES" } : Array.Empty<string>());

            Middleware = new FileTransferAuthMiddleware(
                _ => { NextCalled = true; return Task.CompletedTask; },
                tokens,
                trust,
                identity: null,
                logger: logger,
                serverSpkiBase64: ServerSpki);
        }

        public (DefaultHttpContext context, string proof, string timestamp) Request(ECDsa? signer = null)
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string tsStr = ts.ToString();
            byte[] data = Encoding.UTF8.GetBytes($"{Token}:{tsStr}:{ServerSpki}");
            byte[] signature = (signer ?? PhoneKey).SignData(data, HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);

            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.50");
            context.Request.Method = "GET";
            context.Request.Path = "/api/fs/remote/list";
            context.Request.Headers["Authorization"] = "Bearer " + Token;
            context.Request.Headers["X-Tether-Client-Proof"] = Convert.ToBase64String(signature);
            context.Request.Headers["X-Tether-Client-Timestamp"] = tsStr;
            context.Request.Headers["X-Tether-Client-WinSpki"] = ServerSpki;
            return (context, Convert.ToBase64String(signature), tsStr);
        }

        public async Task<int> InvokeAsync(DefaultHttpContext context)
        {
            await Middleware.InvokeAsync(context);
            return context.Response.StatusCode;
        }

        public void Dispose()
        {
            PhoneKey.Dispose();
            try { Directory.Delete(Dir, true); } catch { }
        }
    }

    [Fact]
    public async Task FirstValidProof_IsAccepted()
    {
        using var fixture = new Fixture();
        var (context, _, _) = fixture.Request();
        Assert.Equal(StatusCodes.Status200OK, await fixture.InvokeAsync(context));
        Assert.True(fixture.NextCalled);
    }

    [Fact]
    public async Task DuplicateValidProof_IsRejected()
    {
        using var fixture = new Fixture();
        var (first, _, _) = fixture.Request();
        Assert.Equal(StatusCodes.Status200OK, await fixture.InvokeAsync(first));

        // Rebuild the same proof (same token/timestamp/signature) in a new request.
        var (second, _, _) = fixture.Request();
        second.Request.Headers["X-Tether-Client-Proof"] = first.Request.Headers["X-Tether-Client-Proof"];
        second.Request.Headers["X-Tether-Client-Timestamp"] = first.Request.Headers["X-Tether-Client-Timestamp"];

        Assert.Equal(StatusCodes.Status401Unauthorized, await fixture.InvokeAsync(second));
    }

    [Fact]
    public async Task InvalidSignatures_DoNotPoisonLaterValidProofs()
    {
        using var fixture = new Fixture();
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        for (int i = 0; i < 50; i++)
        {
            var (bad, _, _) = fixture.Request(attacker);
            Assert.Equal(StatusCodes.Status401Unauthorized, await fixture.InvokeAsync(bad));
        }

        var (good, _, _) = fixture.Request();
        Assert.Equal(StatusCodes.Status200OK, await fixture.InvokeAsync(good));
    }

    [Fact]
    public async Task TokenWithoutCapability_IsForbiddenBeforeProofRegistration()
    {
        using var fixture = new Fixture(grantFiles: false);
        var (context, proof, ts) = fixture.Request();
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.InvokeAsync(context));

        // The proof was never consumed; a second request with the same proof is still forbidden,
        // not reported as a replay.
        var (again, _, _) = fixture.Request();
        again.Request.Headers["X-Tether-Client-Proof"] = proof;
        again.Request.Headers["X-Tether-Client-Timestamp"] = ts;
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.InvokeAsync(again));
    }

    [Fact]
    public async Task OversizedProofMaterial_IsRejectedWithoutParsing()
    {
        using var fixture = new Fixture();
        var (context, _, _) = fixture.Request();
        context.Request.Headers["X-Tether-Client-Proof"] = new string('A', 4096);
        Assert.Equal(StatusCodes.Status401Unauthorized, await fixture.InvokeAsync(context));
    }

    [Fact]
    public async Task WrongDeviceProof_IsRejected()
    {
        using var fixture = new Fixture();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (context, _, _) = fixture.Request(other);
        Assert.Equal(StatusCodes.Status401Unauthorized, await fixture.InvokeAsync(context));
    }
}
