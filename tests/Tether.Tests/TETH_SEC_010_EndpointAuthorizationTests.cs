using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Tether.Shared.Security;
using Tether.CommunicationService.FileTransfer;
using Tether.CommunicationService.Trust;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_010_EndpointAuthorizationTests
{
    private const string ServerSpki = "SERVER_SPKI_TEST_VALUE";

    private sealed class Fixture : IDisposable
    {
        public TestLogger Logger { get; } = new();
        public TokenStore Tokens { get; } = new();
        public TrustStore Trust { get; }
        public ECDsa ClientKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public byte[] PqcSeed { get; } = MlDsa87Signature.GenerateSeed();
        public string PqcPublicKeyBase64 { get; }
        public string Spki { get; }
        public string Fingerprint { get; }
        public string Directory { get; }

        public Fixture(params string[] deviceCapabilities)
        {
            Directory = Path.Combine(Path.GetTempPath(), "tether_ep_" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            Trust = new TrustStore(Logger, Directory);
            Spki = Convert.ToBase64String(ClientKey.ExportSubjectPublicKeyInfo());
            Fingerprint = TrustStore.ComputeFingerprintOrNull(Spki)!;
            PqcPublicKeyBase64 = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(PqcSeed));
            Trust.AddOrUpdate("dev-1", "Phone", Spki, deviceCapabilities, "2.0", PqcPublicKeyBase64);
        }

        public (FileTransferAuthMiddleware middleware, bool[] called, DefaultHttpContext context) Build(
            string token,
            string path,
            string serverSpki = ServerSpki,
            IPAddress? remote = null,
            bool signWithServerSpki = true,
            string method = "GET",
            byte[]? body = null)
        {
            bool[] called = { false };
            RequestDelegate next = ctx =>
            {
                called[0] = true;
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            };

            var middleware = new FileTransferAuthMiddleware(
                next, Tokens, trustStore: Trust, identity: null, logger: Logger, serverSpkiBase64: serverSpki);

            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = remote ?? IPAddress.Parse("192.168.1.50");
            context.Request.Headers["Authorization"] = $"Bearer {token}";
            context.Request.Method = method;
            context.Request.Path = path;
            string rawTarget = path;
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = rawTarget;
            byte[] requestBody = body ?? Array.Empty<byte>();
            context.Request.Body = new MemoryStream(requestBody);
            context.Request.ContentLength = requestBody.Length;
            context.Response.Body = new MemoryStream();

            string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
            string contentSha512 = Convert.ToHexString(SHA512.HashData(requestBody)).ToLowerInvariant();
            context.Request.Headers["X-Tether-Content-SHA512"] = contentSha512;
            context.Request.Headers["X-Tether-Client-WinSpki"] = serverSpki;
            string signedSpki = signWithServerSpki && !string.IsNullOrEmpty(serverSpki) ? serverSpki : "OTHER_SERVER_SPKI";
            byte[] proofData = FileTransferRequestProof.Build(
                token, ts, signedSpki, method, rawTarget, contentSha512);
            byte[] signature = MlDsa87Signature.Sign(PqcSeed, proofData);
            CryptographicOperations.ZeroMemory(proofData);
            context.Request.Headers["X-Tether-Client-Proof"] = Convert.ToBase64String(signature);
            context.Request.Headers["X-Tether-Client-Timestamp"] = ts;

            return (middleware, called, context);
        }

        public void Dispose()
        {
            ClientKey.Dispose();
            CryptographicOperations.ZeroMemory(PqcSeed);
            try { System.IO.Directory.Delete(Directory, true); } catch { }
        }
    }

    [Fact]
    public async Task UnboundTransferToken_IsRejectedEvenWhenProofMatchesPairedPhone()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), null, new[] { "FILES" });
        var (middleware, called, context) = f.Build(token, "/api/fs/list");

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task DesktopStream_WithoutInputCapability_IsForbidden()
    {
        using var f = new Fixture("FILES", "APP_MANAGEMENT");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES", "APP_MANAGEMENT" });
        var (middleware, called, context) = f.Build(token, "/api/desktop/stream");

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task DesktopStream_WithInputCapability_IsAllowed()
    {
        using var f = new Fixture("FILES", "INPUT");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES", "INPUT" });
        var (middleware, called, context) = f.Build(token, "/api/desktop/stream");

        await middleware.InvokeAsync(context);

        Assert.True(called[0]);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task WindowsDiscovery_RequiresAppManagement()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        var (middleware, called, context) = f.Build(token, "/api/desktop/windows");

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task AppCatalog_WithAppManagement_IsAllowed()
    {
        using var f = new Fixture("FILES", "APP_MANAGEMENT");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES", "APP_MANAGEMENT" });
        var (middleware, called, context) = f.Build(token, "/api/apps/catalog");

        await middleware.InvokeAsync(context);

        Assert.True(called[0]);
    }

    [Fact]
    public async Task UnknownApiPath_FailsClosed()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        var (middleware, called, context) = f.Build(token, "/api/internal/secrets");

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/api/fs/%2e%2e/list")]
    [InlineData("/api/fs/..%2fdownload")]
    [InlineData("/api/fs\\list")]
    public async Task MalformedOrTraversalPath_IsRejected(string path)
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        var (middleware, called, context) = f.Build(token, path);

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task EmptyServerSpkiProofCandidate_IsNotAccepted()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        var (middleware, called, context) = f.Build(
            token, "/api/fs/list", signWithServerSpki: false);

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task MissingServerIdentity_FailsClosed()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        var (middleware, called, context) = f.Build(token, "/api/fs/list", serverSpki: "");

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task ReplayedHttpProof_IsRejected()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        var (middleware, _, context) = f.Build(token, "/api/fs/list");

        bool[] called = { false };
        RequestDelegate next = ctx =>
        {
            called[0] = true;
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        };
        var replayMiddleware = new FileTransferAuthMiddleware(
            next, f.Tokens, trustStore: f.Trust, identity: null, logger: f.Logger, serverSpkiBase64: ServerSpki);

        await replayMiddleware.InvokeAsync(context);
        Assert.True(called[0]);

        var replayContext = new DefaultHttpContext();
        replayContext.Connection.RemoteIpAddress = context.Connection.RemoteIpAddress;
        replayContext.Request.Headers["Authorization"] = context.Request.Headers["Authorization"];
        replayContext.Request.Headers["X-Tether-Client-Proof"] = context.Request.Headers["X-Tether-Client-Proof"];
        replayContext.Request.Headers["X-Tether-Client-Timestamp"] = context.Request.Headers["X-Tether-Client-Timestamp"];
        replayContext.Request.Method = "GET";
        replayContext.Request.Path = "/api/fs/list";
        replayContext.Features.Get<IHttpRequestFeature>()!.RawTarget = "/api/fs/list";
        replayContext.Request.Headers["X-Tether-Client-WinSpki"] = ServerSpki;
        replayContext.Request.Headers["X-Tether-Content-SHA512"] = Convert.ToHexString(SHA512.HashData(Array.Empty<byte>())).ToLowerInvariant();
        replayContext.Response.Body = new MemoryStream();

        called[0] = false;
        await replayMiddleware.InvokeAsync(replayContext);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status401Unauthorized, replayContext.Response.StatusCode);
    }


    [Fact]
    public async Task RequestProof_CannotBeReplayedAgainstAnotherEndpoint()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        var (middleware, called, context) = f.Build(token, "/api/fs/list");
        context.Request.Path = "/api/fs/delete";
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = "/api/fs/delete";

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task RequestProof_BindsTheActualControlBody()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), f.Fingerprint, new[] { "FILES" });
        byte[] signedBody = Encoding.UTF8.GetBytes("{\"path\":\"safe.txt\"}");
        var (middleware, called, context) = f.Build(
            token, "/api/fs/rename", method: "POST", body: signedBody);
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"path\":\"other.txt\"}"));

        await middleware.InvokeAsync(context);

        Assert.False(called[0]);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task LocalUiToken_AllowsDesktopButNotDirectFilesystem()
    {
        using var f = new Fixture("FILES");
        string token = f.Tokens.GenerateToken(TimeSpan.FromMinutes(5), "LOCAL_UI", new[] { "FILES" });

        var (desktopMiddleware, desktopCalled, desktopContext) = f.Build(
            token, "/api/desktop/screenshot", remote: IPAddress.Loopback, signWithServerSpki: false);
        await desktopMiddleware.InvokeAsync(desktopContext);
        Assert.True(desktopCalled[0]);

        var (fsMiddleware, fsCalled, fsContext) = f.Build(
            token, "/api/fs/list", remote: IPAddress.Loopback, signWithServerSpki: false);
        await fsMiddleware.InvokeAsync(fsContext);
        Assert.False(fsCalled[0]);
        Assert.Equal(StatusCodes.Status403Forbidden, fsContext.Response.StatusCode);
    }
}
