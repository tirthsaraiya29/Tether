using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.Shared.Authorization;
using Tether.Shared.Protocol;
using Tether.Shared.Security;
using Tether.Shared.Transport;

namespace Tether.Shared.Sessions;

public sealed record ValidatedHandshakeContext(
    HandshakeInit Init,
    byte[] RawInitFrameBytes,
    string PhoneFingerprint,
    byte[] PhonePqcPublicKeyBytes,
    byte[] ClientNonce,
    string ServerX25519Pub,
    string MlKemCt,
    HybridSessionCipher PendingHybridCipher);

public static class SessionHandshakeCore
{
    public static async Task<(ValidatedHandshakeContext? Context, string Reason)> ReadAndValidateInitAsync(
        Stream stream,
        X509Certificate2? clientCertificate,
        IHostIdentity hostIdentity,
        TimeSpan timeout,
        CancellationToken ct)
    {
        byte[]? initFrameBytes;
        using (var initCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            initCts.CancelAfter(timeout);
            try
            {
                initFrameBytes = await FrameCodec.ReadFrameAsync(stream, initCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (null, $"HANDSHAKE_INIT timed out after {timeout.TotalSeconds:0}s");
            }
        }
        if (initFrameBytes == null)
            return (null, "closed stream before HANDSHAKE_INIT");

        HandshakeInit? init;
        try
        {
            init = JsonSerializer.Deserialize<HandshakeInit>(initFrameBytes);
        }
        catch (JsonException ex)
        {
            return (null, $"malformed HANDSHAKE_INIT: {ex.Message}");
        }

        if (!SessionPolicy.ValidateHandshakeInit(init, out string policyReason))
            return (null, policyReason);

        string? phoneFingerprint = FingerprintUtils.ComputeFromSpkiBase64(init.PublicKey);
        if (phoneFingerprint == null)
            return (null, "invalid public key base64");

        byte[] phonePqcPublicKeyBytes;
        byte[] clientNonce;
        try
        {
            phonePqcPublicKeyBytes = Convert.FromBase64String(init.PqcPublicKey);
            clientNonce = Convert.FromBase64String(init.Nonce);
        }
        catch (FormatException)
        {
            return (null, "invalid base64 in pqcPublicKey or nonce");
        }

        if (!MlDsa87Signature.IsValidPublicKey(phonePqcPublicKeyBytes) || clientNonce.Length != 32)
            return (null, "invalid PQ identity key or client nonce length");

        if (!TlsClientCertificateBinding.IsValid(clientCertificate, init.PublicKey))
            return (null, "TLS client certificate missing, expired, or not bound to advertised identity");

        if (string.IsNullOrWhiteSpace(init.HybridX25519Pub) || string.IsNullOrWhiteSpace(init.HybridMlKem1024Pub))
            return (null, "missing mandatory X25519 + ML-KEM-1024 hybrid key establishment");

        try
        {
            var (serverX25519Pub, mlKemCt, pendingHybridCipher) = HybridKemExchange.ServerEncapsulate(
                init.HybridX25519Pub,
                init.HybridMlKem1024Pub,
                hostIdentity.GetPublicKeySpkiDer(),
                Convert.FromBase64String(init.PublicKey));

            return (new ValidatedHandshakeContext(
                init,
                initFrameBytes,
                phoneFingerprint,
                phonePqcPublicKeyBytes,
                clientNonce,
                serverX25519Pub,
                mlKemCt,
                pendingHybridCipher), "");
        }
        catch (Exception ex)
        {
            return (null, $"hybrid X25519+ML-KEM-1024 encapsulation failed: {ex.GetType().Name}");
        }
    }

    public static HandshakeResponse BuildReconnectResponse(
        IHostIdentity hostIdentity,
        ValidatedHandshakeContext ctx,
        string capabilities,
        string osName,
        out byte[] serverNonce,
        out byte[] hostPqcPublicKeyBytes,
        out byte[] pqcTranscript,
        string? buildProfile = null)
    {
        serverNonce = RandomNumberGenerator.GetBytes(32);
        hostPqcPublicKeyBytes = hostIdentity.GetPqcPublicKeyBytes();
        pqcTranscript = PqcHandshakeTranscript.Build(
            "reconnect",
            ctx.ClientNonce,
            serverNonce,
            hostPqcPublicKeyBytes,
            ctx.PhonePqcPublicKeyBytes,
            hostIdentity.GetPublicKeySpkiDer(),
            Convert.FromBase64String(ctx.Init.PublicKey),
            Convert.FromBase64String(ctx.ServerX25519Pub),
            Convert.FromBase64String(ctx.MlKemCt),
            "");

        return new HandshakeResponse
        {
            DeviceId = hostIdentity.DeviceId,
            DeviceName = hostIdentity.DeviceName,
            PublicKey = hostIdentity.GetPublicKeySpkiBase64(),
            Status = HandshakeStatus.Paired,
            Capabilities = capabilities,
            Os = osName,
            BuildProfile = buildProfile,
            Pqc = true,
            HybridX25519Pub = ctx.ServerX25519Pub,
            HybridMlKem1024Ct = ctx.MlKemCt,
            PqcPublicKey = Convert.ToBase64String(hostPqcPublicKeyBytes),
            PqcSignature = Convert.ToBase64String(hostIdentity.SignPqc(pqcTranscript)),
            ServerNonce = Convert.ToBase64String(serverNonce)
        };
    }
}
