using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.EventBus;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Pairing;
using Tether.LinuxDaemon.Protocol;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Sessions;
using Tether.LinuxDaemon.Transport;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Security;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Xunit;

namespace Tether.LinuxTests;

public class InProcessDaemonIntegrationTests : IAsyncLifetime
{
    private readonly string _testDir;
    private readonly LinuxDaemonConfig _config;
    private readonly ITetherLogger _logger;
    private readonly LinuxTrustStore _trustStore;
    private readonly LinuxDeviceManager _deviceManager;
    private readonly LinuxIdentity _identity;
    private readonly IEventBus _eventBus;
    private readonly LinuxPairingManager _pairingManager;
    private readonly LinuxSessionManager _sessionManager;
    private readonly LinuxTcpServer _server;

    public InProcessDaemonIntegrationTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "tether_inproc_test_" + Guid.NewGuid().ToString("N"));
        _config = new LinuxDaemonConfig
        {
            DataDir = _testDir,
            RunDir = Path.Combine(_testDir, "run"),
            LogDir = Path.Combine(_testDir, "log"),
            AllowSoftwareSealingForTests = true,
            ControlPort = 0 // Ephemeral port
        };
        _logger = new SerilogTetherLogger();
        _trustStore = new LinuxTrustStore(_logger, _config);
        _deviceManager = new LinuxDeviceManager(_logger, _trustStore);
        _identity = new LinuxIdentity(_logger, _config);
        _eventBus = new InMemoryEventBus(_logger);
        _pairingManager = new LinuxPairingManager(_eventBus, _logger, _identity, _deviceManager, _trustStore);
        _sessionManager = new LinuxSessionManager(_logger);

        _server = new LinuxTcpServer(
            _eventBus,
            _logger,
            _identity,
            _config,
            _deviceManager,
            _sessionManager,
            _pairingManager,
            _trustStore,
            (memory, sess, ct) => Task.CompletedTask);
    }

    public async Task InitializeAsync()
    {
        _server.Start();
        await _server.WaitForStartAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
    }

    public Task DisposeAsync()
    {
        _server.Dispose();
        _identity.Dispose();
        try
        {
            if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true);
        }
        catch { }
        return Task.CompletedTask;
    }

    private static (string spkiBase64, ECDsa key) GenerateClientKey()
    {
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()), ecdsa);
    }

    private static (string x25519PublicKey, string mlKemPublicKey) GenerateHybridKemPublicKeys()
    {
        var rng = new SecureRandom();
        var xGenerator = new X25519KeyPairGenerator();
        xGenerator.Init(new X25519KeyGenerationParameters(rng));
        var xPair = xGenerator.GenerateKeyPair();
        var kemGenerator = new MLKemKeyPairGenerator();
        kemGenerator.Init(new MLKemKeyGenerationParameters(rng, MLKemParameters.ml_kem_1024));
        var kemPair = kemGenerator.GenerateKeyPair();
        return (
            Convert.ToBase64String(((X25519PublicKeyParameters)xPair.Public).GetEncoded()),
            Convert.ToBase64String(((MLKemPublicKeyParameters)kemPair.Public).GetEncoded()));
    }

    private static X509Certificate2 CreateClientCertificate(ECDsa key)
    {
        var request = new CertificateRequest("CN=TetherInProcessPhone", key, HashAlgorithmName.SHA256);
        using var temp = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // SChannel requires a persisted key container for client authentication.
        byte[] pfx = temp.Export(X509ContentType.Pfx);
        return new X509Certificate2(pfx, (string?)null,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
    }

    private static SslClientAuthenticationOptions ClientOptions(ECDsa key) => new()
    {
        TargetHost = "localhost",
        EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls13,
        ClientCertificates = new X509CertificateCollection { CreateClientCertificate(key) }
    };

    [Fact]
    public async Task InProcess_TlsHandshake_EstablishesTls13WithValidSpkiCertificate()
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", _server.BoundPort);

        X509Certificate? serverCert = null;
        using var ssl = new SslStream(tcp.GetStream(), false, (sender, cert, chain, errors) =>
        {
            serverCert = cert;
            return true;
        });

        using var clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await ssl.AuthenticateAsClientAsync(ClientOptions(clientKey));

        Assert.NotNull(serverCert);
        byte[] spki = serverCert.GetPublicKey();
        Assert.True(spki.Length > 0);
    }

    [Fact]
    public async Task InProcess_HandshakeInit_ReturnsValidPendingPairing()
    {
        var (phoneSpki, phoneKey) = GenerateClientKey();
        var hybrid = GenerateHybridKemPublicKeys();
        byte[] phonePqcSeed = MlDsa87Signature.GenerateSeed();
        string phonePqcPublicKey = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(phonePqcSeed));

        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", _server.BoundPort);

        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(ClientOptions(phoneKey));

        var init = new HandshakeInit
        {
            Version = "3.0",
            DeviceId = "TEST_PHONE_INPROC_01",
            DeviceName = "Test Pixel Device",
            PublicKey = phoneSpki,
            PqcPublicKey = phonePqcPublicKey,
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            HybridX25519Pub = hybrid.x25519PublicKey,
            HybridMlKem1024Pub = hybrid.mlKemPublicKey,
            IsPairingRequested = true,
            Capabilities = "FILES,MEDIA,TERMINAL,ADMIN",
            Pake = PakeProtocol.Version
        };

        await FrameCodec.WriteJsonFrameAsync(ssl, init, CancellationToken.None);

        using var respDoc = await FrameCodec.ReadJsonFrameAsync(ssl, CancellationToken.None);
        Assert.NotNull(respDoc);

        var root = respDoc.RootElement;
        Assert.Equal("HANDSHAKE_RESPONSE", root.GetProperty("type").GetString());
        Assert.Equal("PAIRING_PENDING", root.GetProperty("status").GetString());
        Assert.Equal("linux", root.GetProperty("os").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("requestId").GetString()));
        Assert.False(string.IsNullOrEmpty(root.GetProperty("publicKey").GetString()));
        Assert.False(string.IsNullOrEmpty(root.GetProperty("pqcPublicKey").GetString()));
        Assert.False(string.IsNullOrEmpty(root.GetProperty("pqcSignature").GetString()));
        CryptographicOperations.ZeroMemory(phonePqcSeed);
    }

    [Fact]
    public async Task InProcess_JpakeHandshake_AdvertisesRequiredProtocolAndRejectsLegacyProof()
    {
        var (phoneSpkiBase64, phoneKey) = GenerateClientKey();
        var hybrid = GenerateHybridKemPublicKeys();
        byte[] phonePqcSeed = MlDsa87Signature.GenerateSeed();
        string phonePqcPublicKey = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(phonePqcSeed));

        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", _server.BoundPort);

        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(ClientOptions(phoneKey));

        var init = new HandshakeInit
        {
            Version = "3.0",
            DeviceId = "TEST_PHONE_E2E_01",
            DeviceName = "Test Pixel E2E",
            PublicKey = phoneSpkiBase64,
            PqcPublicKey = phonePqcPublicKey,
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            HybridX25519Pub = hybrid.x25519PublicKey,
            HybridMlKem1024Pub = hybrid.mlKemPublicKey,
            IsPairingRequested = true,
            Capabilities = "FILES,MEDIA,TERMINAL,ADMIN",
            Pake = PakeProtocol.Version
        };

        byte[] initBytes = JsonSerializer.SerializeToUtf8Bytes(init);
        await FrameCodec.WriteFrameAsync(ssl, initBytes, CancellationToken.None);

        using var response = await FrameCodec.ReadJsonFrameAsync(ssl, CancellationToken.None);
        Assert.NotNull(response);
        var root = response.RootElement;
        Assert.Equal("HANDSHAKE_RESPONSE", root.GetProperty("type").GetString());
        Assert.Equal("PAIRING_PENDING", root.GetProperty("status").GetString());
        Assert.Equal(PakeProtocol.Version, root.GetProperty("pairingProtocol").GetString());
        Assert.Equal("linux", root.GetProperty("os").GetString());
        Assert.True(root.GetProperty("pakeRound1").ValueKind == JsonValueKind.Object);

        // The PAKE handshake must not accept the obsolete client-side PIN/HMAC proof.
        await FrameCodec.WriteJsonFrameAsync(ssl, new
        {
            type = "PAIRING_CONFIRMED",
            requestId = root.GetProperty("requestId").GetString(),
            proof = Convert.ToBase64String(new byte[] { 1, 2, 3 })
        }, CancellationToken.None);

        using var rejected = await FrameCodec.ReadJsonFrameAsync(ssl, CancellationToken.None);
        Assert.Null(rejected);
        string phoneFp = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpkiBase64)!;
        Assert.Null(_trustStore.FindByFingerprint(phoneFp));
    }

    [Fact]
    public async Task InProcess_LegacyPairingWithoutPake_IsDenied()
    {
        var (phoneSpkiBase64, phoneKey) = GenerateClientKey();
        var hybrid = GenerateHybridKemPublicKeys();
        byte[] phonePqcSeed = MlDsa87Signature.GenerateSeed();
        string phonePqcPublicKey = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(phonePqcSeed));

        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", _server.BoundPort);

        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(ClientOptions(phoneKey));

        var init = new HandshakeInit
        {
            Version = "3.0",
            DeviceId = "TEST_PHONE_LEGACY_01",
            DeviceName = "Legacy Test Phone",
            PublicKey = phoneSpkiBase64,
            PqcPublicKey = phonePqcPublicKey,
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            HybridX25519Pub = hybrid.x25519PublicKey,
            HybridMlKem1024Pub = hybrid.mlKemPublicKey,
            IsPairingRequested = true,
            Capabilities = "FILES,MEDIA,TERMINAL,ADMIN"
            // Deliberately omit Pake: the server must refuse insecure downgrade.
        };

        await FrameCodec.WriteJsonFrameAsync(ssl, init, CancellationToken.None);

        using var response = await FrameCodec.ReadJsonFrameAsync(ssl, CancellationToken.None);
        Assert.NotNull(response);
        Assert.Equal("HANDSHAKE_RESPONSE", response.RootElement.GetProperty("type").GetString());
        Assert.Equal("PAIRING_DENIED", response.RootElement.GetProperty("status").GetString());
        Assert.Contains(PakeProtocol.Version, response.RootElement.GetProperty("reason").GetString());
        CryptographicOperations.ZeroMemory(phonePqcSeed);

        string phoneFp = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpkiBase64)!;
        Assert.Null(_trustStore.FindByFingerprint(phoneFp));
    }

    [Fact]
    public async Task InProcess_MalformedJson_GracefullyClosed()
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", _server.BoundPort);

        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        using var clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await ssl.AuthenticateAsClientAsync(ClientOptions(clientKey));

        byte[] garbage = "{ this is not valid json !@#$%^&* }"u8.ToArray();
        await FrameCodec.WriteFrameAsync(ssl, garbage, CancellationToken.None);

        byte[] buf = new byte[16];
        int read = await ssl.ReadAsync(buf, 0, buf.Length);
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task InProcess_OversizedFrame_GracefullyClosed()
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", _server.BoundPort);

        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        using var clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await ssl.AuthenticateAsClientAsync(ClientOptions(clientKey));

        byte[] fakeHeader = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(fakeHeader, 50 * 1024 * 1024);

        await ssl.WriteAsync(fakeHeader, 0, fakeHeader.Length);
        await ssl.FlushAsync();

        byte[] buf = new byte[16];
        int read = await ssl.ReadAsync(buf, 0, buf.Length);
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task InProcess_RapidConnectDisconnect_StressTest()
    {
        for (int i = 0; i < 15; i++)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", _server.BoundPort);

            using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            using var clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await ssl.AuthenticateAsClientAsync(ClientOptions(clientKey));

            ssl.Close();
        }

        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", _server.BoundPort);
        Assert.True(client.Connected);
    }
}
