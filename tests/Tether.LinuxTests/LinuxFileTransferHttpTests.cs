using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.FileTransfer;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Security;
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxFileTransferHttpTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly LinuxDaemonConfig _config;
    private readonly SerilogTetherLogger _logger = new();
    private readonly LinuxIdentity _identity;
    private readonly LinuxTrustStore _trustStore;
    private readonly LinuxTokenStore _tokenStore = new();
    private readonly LinuxFileTransferServer _server;
    private readonly HttpClient _client;
    private readonly byte[] _phoneSeed;
    private readonly string _phoneFingerprint;
    private readonly string _hostSpki;

    public LinuxFileTransferHttpTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tether_http_test_" + Guid.NewGuid().ToString("N"));
        _config = new LinuxDaemonConfig
        {
            DataDir = _tempDir,
            RunDir = Path.Combine(_tempDir, "run"),
            LogDir = Path.Combine(_tempDir, "log"),
            FileTransferPort = 0,
            AllowSoftwareSealingForTests = true
        };
        _config.EnsureDirectories();
        _identity = new LinuxIdentity(_logger, _config);
        _trustStore = new LinuxTrustStore(_logger, _config);
        _phoneSeed = MlDsa87Signature.GenerateSeed();
        using var phoneEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(phoneEcdsa.ExportSubjectPublicKeyInfo());
        _phoneFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(spki)!;
        _trustStore.AddOrUpdate("phone-http-test", "HTTP Test Phone", spki,
            new[] { TetherCapabilities.Files }, "3.0",
            Convert.ToBase64String(MlDsa87Signature.GetPublicKey(_phoneSeed)));
        _hostSpki = _identity.GetPublicKeySpkiBase64();

        _server = new LinuxFileTransferServer(
            _logger, _identity, _config, _tokenStore, _trustStore);

        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
                EnabledSslProtocols = SslProtocols.Tls13
            }
        };
        _client = new HttpClient(handler);
    }

    public async Task InitializeAsync()
    {
        if (!OperatingSystem.IsLinux()) return;
        await _server.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        if (OperatingSystem.IsLinux())
            await _server.StopAsync(CancellationToken.None);
        CryptographicOperations.ZeroMemory(_phoneSeed);
        _identity.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private string BaseUrl => $"https://127.0.0.1:{_server.BoundPort}";

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await _client.SendAsync(request, cts.Token);
    }

    private static HttpRequestMessage CreateRequest(string target, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, target);
        if (!string.IsNullOrEmpty(token))
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        return request;
    }

    [Fact]
    public async Task HealthEndpoint_Returns200OverTls13()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var resp = await SendAsync(CreateRequest(BaseUrl + "/health"));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("OK", await resp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ProtectedEndpoints_RequireTokenAndRejectLocalUiFsAccess()
    {
        if (!OperatingSystem.IsLinux()) return;

        using (var noToken = await SendAsync(CreateRequest(BaseUrl + "/api/fs/list")))
            Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);

        string localUiToken = _tokenStore.GenerateToken(
            TimeSpan.FromMinutes(1), "LOCAL_UI", new[] { TetherCapabilities.Files });
        using (var localUi = await SendAsync(CreateRequest(BaseUrl + "/api/fs/list", localUiToken)))
            Assert.Equal(HttpStatusCode.Forbidden, localUi.StatusCode);

        string filesToken = _tokenStore.GenerateToken(
            TimeSpan.FromMinutes(1), _phoneFingerprint, new[] { TetherCapabilities.Files });
        using (var unknown = await SendAsync(CreateRequest(BaseUrl + "/api/unknown/route", filesToken)))
            Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);

        using (var wrongCapability = await SendAsync(CreateRequest(BaseUrl + "/api/desktop/stream", filesToken)))
            Assert.Equal(HttpStatusCode.Forbidden, wrongCapability.StatusCode);

        using (var missingProof = await SendAsync(CreateRequest(BaseUrl + "/api/fs/list", filesToken)))
            Assert.Equal(HttpStatusCode.Unauthorized, missingProof.StatusCode);
    }

    [Fact]
    public async Task CanonicalProof_RejectsWhitespaceAndReplays()
    {
        if (!OperatingSystem.IsLinux()) return;

        string token = _tokenStore.GenerateToken(
            TimeSpan.FromMinutes(1), _phoneFingerprint, new[] { TetherCapabilities.Files }, maxUses: 5);
        const string rawTarget = "/api/fs/list";
        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        string emptyDigest = Convert.ToHexString(SHA512.HashData(Array.Empty<byte>())).ToLowerInvariant();
        byte[] proofData = FileTransferRequestProof.Build(
            token, timestamp, _hostSpki, "GET", rawTarget, emptyDigest);
        string proofBase64 = Convert.ToBase64String(MlDsa87Signature.Sign(_phoneSeed, proofData));

        HttpRequestMessage BuildProofRequest(string proof)
        {
            var request = CreateRequest(BaseUrl + rawTarget, token);
            request.Headers.TryAddWithoutValidation("X-Tether-Device", _phoneFingerprint);
            request.Headers.TryAddWithoutValidation("X-Tether-Client-WinSpki", _hostSpki);
            request.Headers.TryAddWithoutValidation("X-Tether-Client-Timestamp", timestamp);
            request.Headers.TryAddWithoutValidation("X-Tether-Client-Proof", proof);
            request.Headers.TryAddWithoutValidation("X-Tether-Content-SHA512", emptyDigest);
            return request;
        }

        string nonCanonical = proofBase64.Substring(0, 8) + " " + proofBase64.Substring(8);
        using (var whitespace = await SendAsync(BuildProofRequest(nonCanonical)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, whitespace.StatusCode);
            Assert.Contains("Non-canonical", await whitespace.Content.ReadAsStringAsync());
        }

        using (var accepted = await SendAsync(BuildProofRequest(proofBase64)))
        {
            Assert.NotEqual(HttpStatusCode.Unauthorized, accepted.StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, accepted.StatusCode);
        }

        using (var replay = await SendAsync(BuildProofRequest(proofBase64)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
            Assert.Contains("Replayed", await replay.Content.ReadAsStringAsync());
        }
    }
}
