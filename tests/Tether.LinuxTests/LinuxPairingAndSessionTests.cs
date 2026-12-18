using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Math;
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
using Xunit;

namespace Tether.LinuxTests;

public class LinuxPairingAndSessionTests : IDisposable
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

    public LinuxPairingAndSessionTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "tether_pairing_test_" + Guid.NewGuid().ToString("N"));
        _config = new LinuxDaemonConfig
        {
            DataDir = _testDir,
            RunDir = Path.Combine(_testDir, "run"),
            LogDir = Path.Combine(_testDir, "log"),
            AllowSoftwareSealingForTests = true,
        };
        _logger = new SerilogTetherLogger();
        _trustStore = new LinuxTrustStore(_logger, _config);
        _deviceManager = new LinuxDeviceManager(_logger, _trustStore);
        _identity = new LinuxIdentity(_logger, _config);
        _eventBus = new InMemoryEventBus(_logger);
        _pairingManager = new LinuxPairingManager(_eventBus, _logger, _identity, _deviceManager, _trustStore);
        _sessionManager = new LinuxSessionManager(_logger);
    }

    public void Dispose()
    {
        _identity.Dispose();
        try
        {
            if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true);
        }
        catch { }
    }

    private static (string spkiBase64, ECDsa key) GeneratePhoneKey()
    {
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()), ecdsa);
    }

    private static (string publicKeyBase64, byte[] seed) GeneratePhonePqcIdentity()
    {
        byte[] seed = MlDsa87Signature.GenerateSeed();
        return (Convert.ToBase64String(MlDsa87Signature.GetPublicKey(seed)), seed);
    }

    private static string[] HybridTestParameters() =>
        new[] { Convert.ToBase64String(new byte[32]), Convert.ToBase64String(new byte[1568]) };

    [Fact]
    public void LinuxPairing_DefaultGrantsExcludeSensitiveCapabilities()
    {
        var requested = LinuxPairingManager.ParseRequestedSensitiveCapabilities(
            "FILES,APP_LAUNCH,INPUT,TERMINAL,APP_MANAGEMENT,POWER_ELEVATED,LINUX_ADMIN,MEDIA");
        var granted = LinuxPairingManager.ResolveGrantedCapabilities(requested, Array.Empty<string>());

        Assert.Contains("MEDIA", granted);
        Assert.Contains("NOTIFICATIONS", granted);
        Assert.Contains("LOCK", granted);
        Assert.DoesNotContain("FILES", granted);
        Assert.DoesNotContain("APP_LAUNCH", granted);
        Assert.DoesNotContain("INPUT", granted);
        Assert.DoesNotContain("TERMINAL", granted);
        Assert.DoesNotContain("APP_MANAGEMENT", granted);
        Assert.DoesNotContain("POWER_ELEVATED", granted);
        Assert.DoesNotContain("LINUX_ADMIN", granted);
    }

    [Fact]
    public void LinuxPairing_GrantsOnlyRequestedAndExplicitlyApprovedSensitiveCapabilities()
    {
        var requested = LinuxPairingManager.ParseRequestedSensitiveCapabilities(
            "FILES,APP_LAUNCH,TERMINAL,LINUX_ADMIN");
        var granted = LinuxPairingManager.ResolveGrantedCapabilities(
            requested,
            new[] { "FILES", "LINUX_ADMIN", "WINDOWS_ADMIN" });

        Assert.Contains("FILES", granted);
        Assert.Contains("LINUX_ADMIN", granted);
        Assert.DoesNotContain("APP_LAUNCH", granted);
        Assert.DoesNotContain("TERMINAL", granted);
        Assert.DoesNotContain("WINDOWS_ADMIN", granted);
    }

    [Fact]
    public void LegacyTrustRecord_DoesNotGainLinuxAdministratorCapability()
    {
        var (phoneSpki, _) = GeneratePhoneKey();
        string fingerprint = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpki)!;
        _trustStore.AddOrUpdate(fingerprint, "Legacy Phone", phoneSpki, new[] { "LOCK" }, "2.0");
        _deviceManager.ReloadFromTrustStore();

        var device = _deviceManager.GetDevice(fingerprint);
        Assert.NotNull(device);
        Assert.Contains("LOCK", device!.Capabilities);
        Assert.DoesNotContain("LINUX_ADMIN", device.Capabilities);
    }

    [Fact]
    public void PairingManager_CreatesPairingResponse_With6DigitPinAndJpake()
    {
        var (phoneSpki, _) = GeneratePhoneKey();
        var (phonePqcPublicKey, phonePqcSeed) = GeneratePhonePqcIdentity();
        var hybrid = HybridTestParameters();
        byte[] initBytes = "test-init-bytes"u8.ToArray();

        var (pending, response, responseBytes) = _pairingManager.CreatePairingResponse(
            _identity.DeviceId,
            _identity.DeviceName,
            _identity.GetPublicKeySpkiBase64(),
            "MEDIA,LOCK",
            phoneSpki,
            "Pixel 9 Pro",
            initBytes,
            PakeProtocol.Version,
            pqc: true,
            hybridX25519Pub: hybrid[0],
            hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: phonePqcPublicKey,
            clientNonce: new byte[32]);

        CryptographicOperations.ZeroMemory(phonePqcSeed);
        Assert.NotNull(pending);
        Assert.Equal(HandshakeStatus.PairingPending, response.Status);
        Assert.Equal(PakeProtocol.Version, response.PairingProtocol);
        Assert.NotNull(response.PakeRound1);
        Assert.False(string.IsNullOrEmpty(response.RequestId));
        Assert.Equal(6, pending.Pin.Length);
        Assert.True(int.TryParse(pending.Pin, out _));
        Assert.True(responseBytes.Length > 0);
    }

    [Fact]
    public void PairingManager_LimitsPendingRequestsPerRemoteSource()
    {
        var (phone1, key1) = GeneratePhoneKey();
        var (phone2, key2) = GeneratePhoneKey();
        var (phone3, key3) = GeneratePhoneKey();
        using (key1)
        using (key2)
        using (key3)
        {
            var (phonePqcPublicKey, phonePqcSeed) = GeneratePhonePqcIdentity();
            var hybrid = HybridTestParameters();
            var first = _pairingManager.CreatePairingResponse(
                _identity.DeviceId, _identity.DeviceName, _identity.GetPublicKeySpkiBase64(),
                "MEDIA,LOCK", phone1, "Phone 1", "init-1"u8.ToArray(),
                PakeProtocol.Version, source: "192.0.2.80", pqc: true,
                hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
                phonePqcPublicKeyBase64: phonePqcPublicKey, clientNonce: new byte[32]);
            var second = _pairingManager.CreatePairingResponse(
                _identity.DeviceId, _identity.DeviceName, _identity.GetPublicKeySpkiBase64(),
                "MEDIA,LOCK", phone2, "Phone 2", "init-2"u8.ToArray(),
                PakeProtocol.Version, source: "::ffff:192.0.2.80", pqc: true,
                hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
                phonePqcPublicKeyBase64: phonePqcPublicKey, clientNonce: new byte[32]);
            var third = _pairingManager.CreatePairingResponse(
                _identity.DeviceId, _identity.DeviceName, _identity.GetPublicKeySpkiBase64(),
                "MEDIA,LOCK", phone3, "Phone 3", "init-3"u8.ToArray(),
                PakeProtocol.Version, source: "192.0.2.80", pqc: true,
                hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
                phonePqcPublicKeyBase64: phonePqcPublicKey, clientNonce: new byte[32]);

            Assert.Equal(HandshakeStatus.PairingPending, first.response.Status);
            Assert.Equal(HandshakeStatus.PairingPending, second.response.Status);
            Assert.Equal(HandshakeStatus.PairingDenied, third.response.Status);
            CryptographicOperations.ZeroMemory(phonePqcSeed);
        }
    }

    [Fact]
    public void PairingManager_ThrottlesRepeatedFailuresAndNormalizesMappedIpv4()
    {
        const string ipv4 = "192.0.2.81";
        for (int i = 0; i < LinuxPairingManager.MaxFailuresPerSource; i++)
            _pairingManager.RecordSourceFailure("::ffff:192.0.2.81");

        Assert.True(_pairingManager.IsSourceThrottled(ipv4));
    }

    [Fact]
    public void PairingManager_FailureTrackingIsBoundedAndFailsClosedForNewSources()
    {
        for (int i = 0; i < LinuxPairingManager.MaxTrackedFailureSources; i++)
            _pairingManager.RecordSourceFailure($"198.51.{i / 256}.{i % 256}");

        Assert.True(_pairingManager.IsSourceThrottled("203.0.113.250"));
    }

    [Fact]
    public void PairingManager_CompletesJpakeAndPinsPhoneIdentity()
    {
        var (phoneSpki, phoneKey) = GeneratePhoneKey();
        var (phonePqcPublicKey, phonePqcSeed) = GeneratePhonePqcIdentity();
        var hybrid = HybridTestParameters();
        byte[] initBytes = "test-init-jpake"u8.ToArray();

        var (pending, response, _) = _pairingManager.CreatePairingResponse(
            _identity.DeviceId,
            _identity.DeviceName,
            _identity.GetPublicKeySpkiBase64(),
            "MEDIA,LOCK",
            phoneSpki,
            "Pixel 9 Pro",
            initBytes,
            PakeProtocol.Version,
            pqc: true,
            hybridX25519Pub: hybrid[0],
            hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: phonePqcPublicKey,
            clientNonce: new byte[32]);

        string phoneFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpki)!;
        string phoneParticipantId = PakeProtocol.PhoneParticipantId(phoneFingerprint);
        var participant = PakeProtocol.CreateParticipant(phoneParticipantId, pending.Pin);

        PakeRound1Wire clientRound1 = PakeProtocol.ToWire(participant.CreateRound1PayloadToSend());
        participant.ValidateRound1PayloadReceived(PakeProtocol.FromWire(response.PakeRound1!));

        bool round1Accepted = _pairingManager.TryProcessPakeRound1(
            response.RequestId!,
            clientRound1,
            out PakeRound2Wire? serverRound2,
            out _,
            out _,
            out string round1Reason);
        Assert.True(round1Accepted, round1Reason);
        Assert.NotNull(serverRound2);

        var clientRound2Payload = participant.CreateRound2PayloadToSend();
        participant.ValidateRound2PayloadReceived(PakeProtocol.FromWire(serverRound2!));
        BigInteger keyingMaterial = participant.CalculateKeyingMaterial();
        var clientRound3Payload = participant.CreateRound3PayloadToSend(keyingMaterial);

        byte[] authKey = PakeProtocol.DeriveAuthKey(
            keyingMaterial,
            pending.TranscriptHash,
            response.RequestId!,
            _identity.GetPublicKeySpkiDer(),
            Convert.FromBase64String(phoneSpki));
        byte[] signature = phoneKey.SignData(
            authKey,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
        byte[] pqcSignature = MlDsa87Signature.Sign(phonePqcSeed, authKey);

        LinuxPairingCompletion completion = _pairingManager.CompletePake(
            response.RequestId!,
            PakeProtocol.ToWire(clientRound2Payload),
            PakeProtocol.ToWire(clientRound3Payload),
            Convert.ToBase64String(signature),
            Convert.ToBase64String(pqcSignature));

        Assert.True(completion.Success, completion.Reason);
        Assert.False(string.IsNullOrWhiteSpace(completion.HostProofBase64));
        Assert.True(MlDsa87Signature.Verify(_identity.GetPqcPublicKeyBytes(), authKey, Convert.FromBase64String(completion.HostPqcSignatureBase64)));
        CryptographicOperations.ZeroMemory(authKey);
        CryptographicOperations.ZeroMemory(phonePqcSeed);
        CryptographicOperations.ZeroMemory(pqcSignature);
        Assert.NotNull(completion.ServerRound3);
        Assert.NotNull(completion.PendingRecord);
        Assert.Null(_trustStore.FindByFingerprint(phoneFingerprint));
        var pendingRecord = completion.PendingRecord!;
        Assert.Contains("MEDIA", pendingRecord.Capabilities);
        Assert.Contains("NOTIFICATIONS", pendingRecord.Capabilities);
        Assert.Contains("LOCK", pendingRecord.Capabilities);
        Assert.DoesNotContain("FILES", pendingRecord.Capabilities);
        Assert.DoesNotContain("TERMINAL", pendingRecord.Capabilities);
        Assert.DoesNotContain("POWER_ELEVATED", pendingRecord.Capabilities);
        Assert.DoesNotContain("LINUX_ADMIN", pendingRecord.Capabilities);
    }

    [Fact]
    public void PairingManager_WrongPin_RequiresFreshJpakeExchangeAndExpiresAfterThreeAttempts()
    {
        var (phoneSpki, phoneKey) = GeneratePhoneKey();
        var (phonePqcPublicKey, phonePqcSeed) = GeneratePhonePqcIdentity();
        var hybrid = HybridTestParameters();
        byte[] initBytes = "test-init-jpake-wrong-pin"u8.ToArray();

        var (pending, response, _) = _pairingManager.CreatePairingResponse(
            _identity.DeviceId,
            _identity.DeviceName,
            _identity.GetPublicKeySpkiBase64(),
            "MEDIA,LOCK",
            phoneSpki,
            "Pixel 9 Pro",
            initBytes,
            PakeProtocol.Version,
            pqc: true,
            hybridX25519Pub: hybrid[0],
            hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: phonePqcPublicKey,
            clientNonce: new byte[32]);

        string phoneFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpki)!;
        string phoneParticipantId = PakeProtocol.PhoneParticipantId(phoneFingerprint);

        for (int attempt = 1; attempt <= LinuxPairingManager.MaxFailedAttempts; attempt++)
        {
            var participant = PakeProtocol.CreateParticipant(phoneParticipantId, "000000");
            PakeRound1Wire clientRound1 = PakeProtocol.ToWire(participant.CreateRound1PayloadToSend());
            participant.ValidateRound1PayloadReceived(
                PakeProtocol.FromWire(pending.ServerRound1 is null
                    ? response.PakeRound1!
                    : PakeProtocol.ToWire(pending.ServerRound1)));
            bool accepted = _pairingManager.TryProcessPakeRound1(
                response.RequestId!,
                clientRound1,
                out PakeRound2Wire? serverRound2,
                out PakeRound1Wire? retryRound1,
                out int remainingFromRound1,
                out string round1Reason);
            Assert.True(accepted, round1Reason);
            Assert.NotNull(serverRound2);

            var clientRound2 = participant.CreateRound2PayloadToSend();
            participant.ValidateRound2PayloadReceived(PakeProtocol.FromWire(serverRound2!));
            BigInteger wrongPinKeyingMaterial = participant.CalculateKeyingMaterial();
            var clientRound3 = participant.CreateRound3PayloadToSend(wrongPinKeyingMaterial);

            byte[] wrongPinAuthKey = PakeProtocol.DeriveAuthKey(
                wrongPinKeyingMaterial,
                pending.TranscriptHash,
                response.RequestId!,
                _identity.GetPublicKeySpkiDer(),
                Convert.FromBase64String(phoneSpki));
            byte[] wrongPinSignature = phoneKey.SignData(
                wrongPinAuthKey,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
            byte[] wrongPinPqcSignature = MlDsa87Signature.Sign(phonePqcSeed, wrongPinAuthKey);
            CryptographicOperations.ZeroMemory(wrongPinAuthKey);

            // Send a complete but wrong-PIN PAKE proof. The server must reject the
            // key-confirmation MAC, rotate the PAKE challenge, and count the attempt.
            LinuxPairingCompletion completion = _pairingManager.CompletePake(
                response.RequestId!,
                PakeProtocol.ToWire(clientRound2),
                PakeProtocol.ToWire(clientRound3),
                Convert.ToBase64String(wrongPinSignature),
                Convert.ToBase64String(wrongPinPqcSignature));

            Assert.False(completion.Success);
            if (attempt < LinuxPairingManager.MaxFailedAttempts)
            {
                Assert.NotNull(completion.RetryRound1);
                Assert.Equal(LinuxPairingManager.MaxFailedAttempts - attempt, completion.RemainingAttempts);
            }
            else
            {
                Assert.Null(completion.RetryRound1);
                Assert.Equal(0, completion.RemainingAttempts);
            }
        }

        Assert.Null(_trustStore.FindByFingerprint(phoneFingerprint));
        CryptographicOperations.ZeroMemory(phonePqcSeed);
    }

    [Fact]
    public async Task LinuxSession_Reconnect_RequiresProofOfPossession_AndRejectsSpoofedPublicKey()
    {
        var (phoneSpki, phoneKey) = GeneratePhoneKey();
        string phoneFp = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpki)!;

        // Pre-trust the phone in trust store
        var (phonePqcPublicKey, phonePqcSeed) = GeneratePhonePqcIdentity();
        _trustStore.AddOrUpdate(phoneFp, "Trusted Phone", phoneSpki, new[] { "FILES", "MEDIA" }, "3.0", phonePqcPublicKey);

        var session = new LinuxSession(
            _eventBus,
            _logger,
            _identity,
            _deviceManager,
            _sessionManager,
            _pairingManager,
            _trustStore,
            (_, _, _) => Task.CompletedTask);

        // Simulate paired reconnect over a real loopback TLS connection.
        var rng = new Org.BouncyCastle.Security.SecureRandom();
        var xGen = new Org.BouncyCastle.Crypto.Generators.X25519KeyPairGenerator();
        xGen.Init(new Org.BouncyCastle.Crypto.Parameters.X25519KeyGenerationParameters(rng));
        var xPair = xGen.GenerateKeyPair();
        var kemGen = new Org.BouncyCastle.Crypto.Generators.MLKemKeyPairGenerator();
        kemGen.Init(new Org.BouncyCastle.Crypto.Parameters.MLKemKeyGenerationParameters(
            rng, Org.BouncyCastle.Crypto.Parameters.MLKemParameters.ml_kem_1024));
        var kemPair = kemGen.GenerateKeyPair();

        var initPayload = new HandshakeInit
        {
            Type = "HANDSHAKE_INIT",
            Version = "3.0",
            DeviceId = phoneFp,
            DeviceName = "Trusted Phone",
            PublicKey = phoneSpki,
            PqcPublicKey = phonePqcPublicKey,
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            HybridX25519Pub = Convert.ToBase64String(
                ((Org.BouncyCastle.Crypto.Parameters.X25519PublicKeyParameters)xPair.Public).GetEncoded()),
            HybridMlKem1024Pub = Convert.ToBase64String(
                ((Org.BouncyCastle.Crypto.Parameters.MLKemPublicKeyParameters)kemPair.Public).GetEncoded()),
            IsPairingRequested = false
        };

        // Negative Test: Spoofed client connects and provides NO proof or wrong signature
        // Server sends serverNonce in HandshakeResponse (Status=Paired)
        // Client responds with invalid HANDSHAKE_PROOF signed by an attacker key
        var (attackerSpki, attackerKey) = GeneratePhoneKey();

        byte[] serverNonce = RandomNumberGenerator.GetBytes(32);
        byte[] clientNonce = RandomNumberGenerator.GetBytes(32);

        // Build transcript as expected
        byte[] hostPubKeyBytes = Encoding.UTF8.GetBytes(_identity.GetPublicKeySpkiBase64());
        byte[] phonePubKeyBytes = Encoding.UTF8.GetBytes(phoneSpki);

        int totalSize = 4 + serverNonce.Length + 4 + clientNonce.Length + 4 + hostPubKeyBytes.Length + 4 + phonePubKeyBytes.Length;
        byte[] transcript = new byte[totalSize];
        int offset = 0;

        BinaryPrimitives.WriteInt32BigEndian(transcript.AsSpan(offset, 4), serverNonce.Length);
        offset += 4;
        Buffer.BlockCopy(serverNonce, 0, transcript, offset, serverNonce.Length);
        offset += serverNonce.Length;

        BinaryPrimitives.WriteInt32BigEndian(transcript.AsSpan(offset, 4), clientNonce.Length);
        offset += 4;
        Buffer.BlockCopy(clientNonce, 0, transcript, offset, clientNonce.Length);
        offset += clientNonce.Length;

        BinaryPrimitives.WriteInt32BigEndian(transcript.AsSpan(offset, 4), hostPubKeyBytes.Length);
        offset += 4;
        Buffer.BlockCopy(hostPubKeyBytes, 0, transcript, offset, hostPubKeyBytes.Length);
        offset += hostPubKeyBytes.Length;

        BinaryPrimitives.WriteInt32BigEndian(transcript.AsSpan(offset, 4), phonePubKeyBytes.Length);
        offset += 4;
        Buffer.BlockCopy(phonePubKeyBytes, 0, transcript, offset, phonePubKeyBytes.Length);

        // Attacker attempts to sign transcript with their own key instead of paired phone's key
        byte[] attackerSig = attackerKey.SignData(transcript, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        var badProofFrame = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "HANDSHAKE_PROOF",
            signature = Convert.ToBase64String(attackerSig),
            clientNonce = Convert.ToBase64String(clientNonce)
        });

        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var tcpClient = new System.Net.Sockets.TcpClient();
        await tcpClient.ConnectAsync(System.Net.IPAddress.Loopback, port);
        using var tcpServer = await listener.AcceptTcpClientAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var runTask = session.RunAsync(tcpServer, cts.Token);

        var certRequest = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=TetherSpoofTest", phoneKey, HashAlgorithmName.SHA256);
        using var clientCert = certRequest.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
        using var ssl = new System.Net.Security.SslStream(tcpClient.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls13,
            ClientCertificates = new System.Security.Cryptography.X509Certificates.X509CertificateCollection { clientCert }
        }, cts.Token);

        await FrameCodec.WriteJsonFrameAsync(ssl, initPayload, cts.Token);
        using var responseDoc = await FrameCodec.ReadJsonFrameAsync(ssl, cts.Token);
        Assert.NotNull(responseDoc);
        Assert.Equal(HandshakeStatus.Paired, responseDoc.RootElement.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(responseDoc.RootElement.GetProperty("serverNonce").GetString()));

        await FrameCodec.WriteFrameAsync(ssl, badProofFrame, cts.Token);
        await ssl.FlushAsync(cts.Token);
        await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(session.Device);
        Assert.Null(_sessionManager.GetAllSessions().FirstOrDefault(s => ReferenceEquals(s, session)));
        CryptographicOperations.ZeroMemory(phonePqcSeed);
    }
}
