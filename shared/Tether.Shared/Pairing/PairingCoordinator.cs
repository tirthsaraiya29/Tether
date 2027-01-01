using System;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;
using Tether.Shared.Protocol;

namespace Tether.Shared.Pairing;

public static class PairingCoordinator
{
    public const int MaxFailedAttempts = 3;
    public const int ExpirationSeconds = 120;
    public const int MaxPendingPerPhone = 2;
    public const int MaxPendingPerSource = 2;
    public const int MaxPendingGlobal = 32;
    public const int MaxFailuresPerSource = 10;
    public const int MaxTrackedFailureSources = 1024;
    public static readonly TimeSpan SourceFailureWindow = TimeSpan.FromMinutes(10);

    public static string GeneratePin() =>
        RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");

    public static HandshakeResponse BuildDeniedResponse(
        string hostDeviceId,
        string hostDeviceName,
        string hostSpkiBase64,
        string hostCapabilities,
        string reason,
        string osName,
        string? buildProfile = null) => new()
        {
            DeviceId = hostDeviceId,
            DeviceName = hostDeviceName,
            PublicKey = hostSpkiBase64,
            Status = HandshakeStatus.PairingDenied,
            Capabilities = hostCapabilities,
            Pqc = false,
            Os = osName,
            BuildProfile = buildProfile,
            Reason = reason
        };

    public static (string HostParticipantId, string PhoneParticipantId, JPakeParticipant Participant, JPakeRound1Payload Round1)
        StartPakeRound1(string hostFingerprint, string phoneFingerprint, string pin)
    {
        string hostParticipantId = PakeProtocol.ServerParticipantId(hostFingerprint);
        string phoneParticipantId = PakeProtocol.PhoneParticipantId(phoneFingerprint);
        JPakeParticipant participant = PakeProtocol.CreateParticipant(hostParticipantId, pin);
        JPakeRound1Payload round1 = participant.CreateRound1PayloadToSend();
        return (hostParticipantId, phoneParticipantId, participant, round1);
    }

    public static (JPakeParticipant Participant, JPakeRound1Payload RetryRound1)
        RestartPakeRound1(string hostParticipantId, string pin)
    {
        JPakeParticipant restarted = PakeProtocol.CreateParticipant(hostParticipantId, pin);
        JPakeRound1Payload retryRound1 = restarted.CreateRound1PayloadToSend();
        return (restarted, retryRound1);
    }

    public static bool TryAdvanceRound1(
        JPakeParticipant participant,
        PakeRound1Wire clientRound1,
        out JPakeRound2Payload? serverRound2,
        out PakeRound2Wire? serverRound2Wire,
        out string reason)
    {
        serverRound2 = null;
        serverRound2Wire = null;
        reason = "";
        try
        {
            participant.ValidateRound1PayloadReceived(PakeProtocol.FromWire(clientRound1));
            JPakeRound2Payload round2 = participant.CreateRound2PayloadToSend();
            serverRound2 = round2;
            serverRound2Wire = PakeProtocol.ToWire(round2);
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    public static bool TryCompleteRound2And3(
        JPakeParticipant participant,
        PakeRound2Wire clientRound2,
        PakeRound3Wire clientRound3,
        byte[] transcriptHash,
        string requestId,
        byte[] hostSpkiDer,
        byte[] phoneSpkiDer,
        out JPakeRound3Payload? serverRound3,
        out byte[]? authKey,
        out string reason)
    {
        serverRound3 = null;
        authKey = null;
        reason = "";
        try
        {
            participant.ValidateRound2PayloadReceived(PakeProtocol.FromWire(clientRound2));
            BigInteger keyingMaterial = participant.CalculateKeyingMaterial();
            serverRound3 = participant.CreateRound3PayloadToSend(keyingMaterial);
            participant.ValidateRound3PayloadReceived(PakeProtocol.FromWire(clientRound3), keyingMaterial);
            authKey = PakeProtocol.DeriveAuthKey(keyingMaterial, transcriptHash, requestId, hostSpkiDer, phoneSpkiDer);
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }
}
