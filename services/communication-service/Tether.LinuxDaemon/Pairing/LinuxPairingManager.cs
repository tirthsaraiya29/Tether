using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;
using Tether.EventBus;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Protocol;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Events;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.Pairing;

public sealed class PendingLinuxPairing
{
    public string RequestId { get; init; } = "";
    public string PhoneFingerprint { get; init; } = "";
    public string PhoneSpkiBase64 { get; init; } = "";
    public byte[] PhoneSpkiDer { get; init; } = Array.Empty<byte>();
    public string DisplayName { get; init; } = "";
    public string Pin { get; init; } = "";
    public byte[] TranscriptHash { get; init; } = Array.Empty<byte>();
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public int FailedAttempts { get; set; }
    public object Gate { get; } = new();
    public string HostParticipantId { get; init; } = "";
    public string PhoneParticipantId { get; init; } = "";
    public JPakeParticipant? Pake { get; set; }
    public JPakeRound1Payload? ServerRound1 { get; set; }
    public JPakeRound2Payload? ServerRound2 { get; set; }
}

public sealed record LinuxPairingCompletion(
    bool Success,
    string Reason,
    int RemainingAttempts,
    string HostProofBase64,
    PakeRound3Wire? ServerRound3,
    PakeRound1Wire? RetryRound1);

public sealed class LinuxPairingManager
{
    [DllImport("libc", SetLastError = true, EntryPoint = "chown")]
    private static extern int Chown(string pathname, uint owner, uint group);
    public const int MaxFailedAttempts = 3;
    public const int ExpirationSeconds = 120;
    public const int MaxPendingPerPhone = 2;
    public const int MaxPendingGlobal = 32;

    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly IHostIdentity _identity;
    private readonly LinuxDeviceManager _deviceManager;
    private readonly LinuxTrustStore _trustStore;
    private readonly ConcurrentDictionary<string, PendingLinuxPairing> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _pendingCreationGate = new();

    public LinuxPairingManager(
        IEventBus eventBus,
        ITetherLogger logger,
        IHostIdentity identity,
        LinuxDeviceManager deviceManager,
        LinuxTrustStore trustStore)
    {
        _eventBus = eventBus;
        _logger = logger;
        _identity = identity;
        _deviceManager = deviceManager;
        _trustStore = trustStore;
    }

    public (PendingLinuxPairing pending, HandshakeResponse response, byte[] responseBytes) CreatePairingResponse(
        string hostDeviceId,
        string hostDeviceName,
        string hostSpkiBase64,
        string hostCapabilities,
        string phoneSpkiBase64,
        string phoneDisplayName,
        byte[] initBytes,
        string pakeVersion)
    {
        // Capacity checks and insertion must be atomic across concurrent handshake requests.
        lock (_pendingCreationGate)
        {
        CleanupExpired();

        byte[] phoneSpkiDer = Convert.FromBase64String(phoneSpkiBase64);
        string phoneFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpkiBase64)
            ?? throw new ArgumentException("Invalid phone public key base64.", nameof(phoneSpkiBase64));

        if (!string.Equals(pakeVersion, PakeProtocol.Version, StringComparison.Ordinal))
        {
            _logger.Warning($"LinuxPairingManager: Refusing insecure pairing downgrade (client PAKE='{pakeVersion}').");
            var denied = new HandshakeResponse
            {
                DeviceId = hostDeviceId,
                DeviceName = hostDeviceName,
                PublicKey = hostSpkiBase64,
                Status = HandshakeStatus.PairingDenied,
                Capabilities = hostCapabilities,
                Pqc = false,
                Os = "linux",
                Reason = $"This Linux host requires secure {PakeProtocol.Version} pairing. Update the Tether Android app and try again."
            };
            return (new PendingLinuxPairing(), denied, JsonSerializer.SerializeToUtf8Bytes(denied));
        }

        int existingFromSamePhone = _pending.Values.Count(p =>
            string.Equals(p.PhoneFingerprint, phoneFingerprint, StringComparison.OrdinalIgnoreCase));
        if (existingFromSamePhone >= MaxPendingPerPhone || _pending.Count >= MaxPendingGlobal)
        {
            _logger.Warning($"LinuxPairingManager: Pending pairing limit reached; rejecting '{phoneDisplayName}'.");
            var denied = new HandshakeResponse
            {
                DeviceId = hostDeviceId,
                DeviceName = hostDeviceName,
                PublicKey = hostSpkiBase64,
                Status = HandshakeStatus.PairingDenied,
                Capabilities = hostCapabilities,
                Pqc = false,
                Os = "linux",
                Reason = "Too many pending pairing requests. Try again shortly."
            };
            return (new PendingLinuxPairing(), denied, JsonSerializer.SerializeToUtf8Bytes(denied));
        }

        string requestId = Guid.NewGuid().ToString("N");
        string pin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
        string hostFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(hostSpkiBase64)
            ?? throw new ArgumentException("Invalid host public key base64.", nameof(hostSpkiBase64));
        string hostParticipantId = PakeProtocol.ServerParticipantId(hostFingerprint);
        string phoneParticipantId = PakeProtocol.PhoneParticipantId(phoneFingerprint);
        JPakeParticipant pake = PakeProtocol.CreateParticipant(hostParticipantId, pin);
        JPakeRound1Payload serverRound1 = pake.CreateRound1PayloadToSend();

        var response = new HandshakeResponse
        {
            DeviceId = hostDeviceId,
            DeviceName = hostDeviceName,
            PublicKey = hostSpkiBase64,
            Status = HandshakeStatus.PairingPending,
            Capabilities = hostCapabilities,
            Pqc = false,
            Os = "linux",
            RequestId = requestId,
            Commitment = "",
            PairingProtocol = PakeProtocol.Version,
            PakeRound1 = PakeProtocol.ToWire(serverRound1)
        };

        byte[] responseBytes = JsonSerializer.SerializeToUtf8Bytes(response);
        byte[] transcriptHash;
        using (var sha = SHA512.Create())
        {
            byte[] combined = new byte[initBytes.Length + responseBytes.Length];
            Buffer.BlockCopy(initBytes, 0, combined, 0, initBytes.Length);
            Buffer.BlockCopy(responseBytes, 0, combined, initBytes.Length, responseBytes.Length);
            transcriptHash = sha.ComputeHash(combined);
        }

        var pending = new PendingLinuxPairing
        {
            RequestId = requestId,
            PhoneFingerprint = phoneFingerprint,
            PhoneSpkiBase64 = phoneSpkiBase64,
            PhoneSpkiDer = phoneSpkiDer,
            DisplayName = phoneDisplayName,
            Pin = pin,
            TranscriptHash = transcriptHash,
            CreatedUtc = DateTime.UtcNow,
            FailedAttempts = 0,
            HostParticipantId = hostParticipantId,
            PhoneParticipantId = phoneParticipantId,
            Pake = pake,
            ServerRound1 = serverRound1
        };

        _pending[requestId] = pending;
        _logger.Info($"LinuxPairingManager: Generated secure {PakeProtocol.Version} pairing request {requestId} for '{phoneDisplayName}' ({phoneFingerprint}).");

        _eventBus.Publish(new TetherEvent
        {
            EventType = TetherEventType.PAIRING_REQUESTED,
            Source = nameof(LinuxPairingManager),
            PayloadJson = JsonSerializer.Serialize(new
            {
                requestId,
                phoneFingerprint,
                displayName = phoneDisplayName,
                timestampUtcTicks = DateTime.UtcNow.Ticks
            })
        });

        ShowSecurePairingPrompt(phoneDisplayName, pin);
        return (pending, response, responseBytes);
        }
    }

    public IReadOnlyCollection<PendingLinuxPairing> GetPendingRequests()
    {
        var now = DateTime.UtcNow;
        return _pending.Values
            .Where(p => (now - p.CreatedUtc).TotalSeconds <= ExpirationSeconds)
            .ToArray();
    }

    public bool TryProcessPakeRound1(
        string requestId,
        PakeRound1Wire clientRound1,
        out PakeRound2Wire? serverRound2,
        out PakeRound1Wire? retryRound1,
        out int remainingAttempts,
        out string reason)
    {
        serverRound2 = null;
        retryRound1 = null;
        remainingAttempts = 0;
        reason = "";

        if (string.IsNullOrWhiteSpace(requestId) || clientRound1 == null)
        {
            reason = "Missing PAKE round 1";
            return false;
        }

        if (!_pending.TryGetValue(requestId, out var pending))
        {
            reason = "Unknown or expired pairing request ID";
            return false;
        }

        lock (pending.Gate)
        {
            if (IsExpired(pending))
            {
                RemovePending(requestId);
                reason = "Pairing request expired";
                return false;
            }

            if (pending.Pake == null || pending.ServerRound1 == null)
            {
                reason = "Pairing PAKE state is unavailable";
                return false;
            }

            if (!string.Equals(clientRound1.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal))
            {
                reason = "PAKE participant identity mismatch";
                return false;
            }

            try
            {
                pending.Pake.ValidateRound1PayloadReceived(PakeProtocol.FromWire(clientRound1));
                JPakeRound2Payload round2 = pending.Pake.CreateRound2PayloadToSend();
                pending.ServerRound2 = round2;
                serverRound2 = PakeProtocol.ToWire(round2);
                return true;
            }
            catch (Exception ex)
            {
                LinuxPairingCompletion failed = WrongPinOrInvalidExchange(pending, requestId);
                retryRound1 = failed.RetryRound1;
                remainingAttempts = failed.RemainingAttempts;
                reason = failed.Reason;
                _logger.Warning($"LinuxPairingManager: PAKE round 1 rejected for '{requestId}': {ex.Message}");
                return false;
            }
        }
    }

    public LinuxPairingCompletion CompletePake(
        string requestId,
        PakeRound2Wire clientRound2,
        PakeRound3Wire? clientRound3,
        string phoneSignatureBase64)
    {
        if (string.IsNullOrWhiteSpace(requestId) || clientRound2 == null)
            return Failure("Missing PAKE completion material", 0);

        if (!_pending.TryGetValue(requestId, out var pending))
            return Failure("Unknown or expired pairing request ID", 0);

        lock (pending.Gate)
        {
            if (IsExpired(pending))
            {
                RemovePending(requestId);
                return Failure("Pairing request expired", 0);
            }

            if (pending.Pake == null || pending.ServerRound2 == null)
                return Failure("Pairing PAKE state is unavailable", Remaining(pending));

            if (!string.Equals(clientRound2.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal) ||
                (clientRound3 != null &&
                 !string.Equals(clientRound3.ParticipantId, pending.PhoneParticipantId, StringComparison.Ordinal)))
                return Failure("PAKE participant identity mismatch", Remaining(pending));

            try
            {
                pending.Pake.ValidateRound2PayloadReceived(PakeProtocol.FromWire(clientRound2));
            }
            catch
            {
                return WrongPinOrInvalidExchange(pending, requestId);
            }

            if (clientRound3 == null)
                return Failure("Missing PAKE key confirmation", Remaining(pending));

            BigInteger keyingMaterial;
            JPakeRound3Payload serverRound3;
            try
            {
                keyingMaterial = pending.Pake.CalculateKeyingMaterial();
                serverRound3 = pending.Pake.CreateRound3PayloadToSend(keyingMaterial);
                pending.Pake.ValidateRound3PayloadReceived(PakeProtocol.FromWire(clientRound3), keyingMaterial);
            }
            catch
            {
                return WrongPinOrInvalidExchange(pending, requestId);
            }

            byte[] authKey = PakeProtocol.DeriveAuthKey(
                keyingMaterial,
                pending.TranscriptHash,
                requestId,
                _identity.GetPublicKeySpkiDer(),
                pending.PhoneSpkiDer);

            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(phoneSignatureBase64);
            }
            catch (FormatException)
            {
                CryptographicOperations.ZeroMemory(authKey);
                return Failure("Malformed phone pairing signature", Remaining(pending));
            }

            if (!VerifyPhoneSignature(pending.PhoneSpkiBase64, authKey, signature))
            {
                CryptographicOperations.ZeroMemory(authKey);
                RemovePending(requestId);
                return Failure("Phone identity signature verification failed", 0);
            }

            string[] capabilities =
            {
                "MEDIA", "LOCK", "INPUT", "NOTIFICATIONS", "TERMINAL",
                "FILES", "APP_LAUNCH", "APP_MANAGEMENT", "POWER_ELEVATED", "LINUX_ADMIN"
            };

            _trustStore.AddOrUpdate(
                deviceId: pending.PhoneFingerprint,
                displayName: pending.DisplayName,
                spkiBase64: pending.PhoneSpkiBase64,
                capabilities: capabilities,
                protocolVersion: "2.0");

            byte[] hostProof = ComputeServerProof(authKey, _identity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
            string hostProofBase64 = Convert.ToBase64String(hostProof);
            CryptographicOperations.ZeroMemory(authKey);

            RemovePending(requestId);
            _deviceManager.ReloadFromTrustStore();
            _deviceManager.MarkConnected(pending.PhoneFingerprint);

            _eventBus.Publish(new TetherEvent
            {
                EventType = TetherEventType.PAIRING_DECISION,
                Source = nameof(LinuxPairingManager),
                PayloadJson = JsonSerializer.Serialize(new
                {
                    requestId,
                    fingerprint = pending.PhoneFingerprint,
                    displayName = pending.DisplayName,
                    allowed = true
                })
            });

            _logger.Info($"LinuxPairingManager: Secure pairing completed for '{pending.DisplayName}' ({pending.PhoneFingerprint}).");
            return new LinuxPairingCompletion(
                true,
                "OK",
                0,
                hostProofBase64,
                PakeProtocol.ToWire(serverRound3),
                null);
        }
    }

    private LinuxPairingCompletion WrongPinOrInvalidExchange(PendingLinuxPairing pending, string requestId)
    {
        pending.FailedAttempts++;
        _logger.Warning($"LinuxPairingManager: J-PAKE confirmation failed for '{requestId}' ({pending.FailedAttempts}/{MaxFailedAttempts}).");

        if (pending.FailedAttempts >= MaxFailedAttempts)
        {
            RemovePending(requestId);
            return Failure("Incorrect PIN. Maximum attempts exhausted.", 0);
        }

        try
        {
            JPakeParticipant restarted = PakeProtocol.CreateParticipant(pending.HostParticipantId, pending.Pin);
            JPakeRound1Payload retryRound1 = restarted.CreateRound1PayloadToSend();
            pending.Pake = restarted;
            pending.ServerRound1 = retryRound1;
            pending.ServerRound2 = null;

            return new LinuxPairingCompletion(
                false,
                $"Incorrect PIN. {Remaining(pending)} attempt(s) remaining.",
                Remaining(pending),
                "",
                null,
                PakeProtocol.ToWire(retryRound1));
        }
        catch (Exception ex)
        {
            RemovePending(requestId);
            return Failure($"Pairing exchange could not be restarted: {ex.Message}", 0);
        }
    }

    private static LinuxPairingCompletion Failure(string reason, int remaining) =>
        new(false, reason, remaining, "", null, null);

    private static int Remaining(PendingLinuxPairing pending) =>
        Math.Max(0, MaxFailedAttempts - pending.FailedAttempts);

    private bool IsExpired(PendingLinuxPairing pending) =>
        DateTime.UtcNow - pending.CreatedUtc > TimeSpan.FromSeconds(ExpirationSeconds);

    public void CancelRequest(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return;
        if (_pending.TryRemove(requestId, out var pending))
            _logger.Info($"LinuxPairingManager: Cancelled pairing request '{requestId}' for '{pending.DisplayName}'.");
    }

    private static byte[] ComputeServerProof(byte[] authKey, byte[] hostSpki, byte[] phoneSpki)
    {
        using var mac = new HMACSHA256(authKey);
        using var ms = new MemoryStream();
        ms.Write(Encoding.UTF8.GetBytes("SERVER-OK"));
        ms.Write(authKey);
        ms.Write(hostSpki);
        ms.Write(phoneSpki);
        return mac.ComputeHash(ms.ToArray());
    }

    private static bool VerifyPhoneSignature(string phoneSpkiBase64, byte[] data, byte[] signature)
    {
        try
        {
            byte[] spki = Convert.FromBase64String(phoneSpkiBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            return ecdsa.VerifyData(
                data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch { return false; }
    }

    private void RemovePending(string requestId) => _pending.TryRemove(requestId, out _);

    private void CleanupExpired()
    {
        DateTime now = DateTime.UtcNow;
        foreach (var kvp in _pending)
        {
            if ((now - kvp.Value.CreatedUtc).TotalSeconds > ExpirationSeconds)
                RemovePending(kvp.Key);
        }
    }

    private void ShowSecurePairingPrompt(string phoneName, string pin)
    {
        // 1. Display strictly on the active console screen (per SECURITY.md pairing protocol mandate)
        try
        {
            Console.WriteLine();
            Console.WriteLine("=================================================");
            Console.WriteLine("          TETHER DEVICE PAIRING REQUEST          ");
            Console.WriteLine("=================================================");
            Console.WriteLine($" Device:       {phoneName}");
            Console.WriteLine(" Pairing code is shown only in the desktop pairing dialog.");
            Console.WriteLine(" Enter this 6-digit PIN on your phone to pair.");
            Console.WriteLine("=================================================");
            Console.WriteLine();
            Console.Out.Flush();
        }
        catch { }

        Task.Run(async () =>
        {
            try
            {
                var session = PlatformDetection.GetActiveSessionInfo();
                string title = "Tether Pairing Code";
                string body = $"Device: {phoneName}\n\nPairing code: {pin}\n\nEnter this one-time code on your phone.\n\nPairing grants remote media, lock, input, notifications, file access, terminal, application management, power control, and Linux administration permissions.";

                string runtimeDir = session.XdgRuntimeDir ?? $"/run/user/{session.Uid}";
                string busAddr = $"unix:path={runtimeDir}/bus";
                string display = session.DisplayName ?? "";
                string waylandDisplay = session.WaylandDisplay ?? "";
                string userHome = PlatformDetection.GetUserHomeDirectory(session.UserName) ?? $"/home/{session.UserName}";

                bool isRoot = PlatformDetection.IsRoot;
                bool shouldDropPrivileges = isRoot && PlatformDetection.IsSafeNonRootDesktopSession(session);
                if (!session.IsActive || session.DisplayServer is not (DisplayServer.X11 or DisplayServer.Wayland) ||
                    (isRoot && !shouldDropPrivileges) ||
                    (!isRoot && !string.Equals(session.UserName, Environment.UserName, StringComparison.Ordinal)))
                {
                    _logger.Warning("LinuxPairingManager: No verified interactive desktop session is available; pairing code will not be written to logs or notifications.");
                    return;
                }

                // 2. Try desktop notification via notify-send (dropping privileges to active desktop user)
                try
                {
                    ProcessStartInfo psiNotify;
                    if (shouldDropPrivileges)
                    {
                        psiNotify = new ProcessStartInfo
                        {
                            FileName = "runuser",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        psiNotify.ArgumentList.Add("-u");
                        psiNotify.ArgumentList.Add(session.UserName);
                        psiNotify.ArgumentList.Add("--");
                        psiNotify.ArgumentList.Add("env");
                        psiNotify.ArgumentList.Add($"XDG_RUNTIME_DIR={runtimeDir}");
                        psiNotify.ArgumentList.Add($"DBUS_SESSION_BUS_ADDRESS={busAddr}");
                        psiNotify.ArgumentList.Add($"DISPLAY={display}");
                        psiNotify.ArgumentList.Add($"WAYLAND_DISPLAY={waylandDisplay}");
                        psiNotify.ArgumentList.Add($"HOME={userHome}");
                        psiNotify.ArgumentList.Add("notify-send");
                        psiNotify.ArgumentList.Add("--app-name=Tether");
                        psiNotify.ArgumentList.Add("--urgency=critical");
                        psiNotify.ArgumentList.Add(title);
                        psiNotify.ArgumentList.Add($"Device '{phoneName}' is requesting to pair. Open the Tether pairing dialog to view the one-time code.");
                    }
                    else
                    {
                        psiNotify = new ProcessStartInfo
                        {
                            FileName = "notify-send",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        psiNotify.ArgumentList.Add("--app-name=Tether");
                        psiNotify.ArgumentList.Add("--urgency=critical");
                        psiNotify.ArgumentList.Add(title);
                        psiNotify.ArgumentList.Add($"Device '{phoneName}' is requesting to pair. Open the Tether pairing dialog to view the one-time code.");
                        psiNotify.EnvironmentVariables["XDG_RUNTIME_DIR"] = runtimeDir;
                        psiNotify.EnvironmentVariables["DBUS_SESSION_BUS_ADDRESS"] = busAddr;
                        psiNotify.EnvironmentVariables["DISPLAY"] = display;
                        psiNotify.EnvironmentVariables["WAYLAND_DISPLAY"] = waylandDisplay;
                        psiNotify.EnvironmentVariables["HOME"] = userHome;
                    }

                    using var p = Process.Start(psiNotify);
                    p?.WaitForExit(3000);
                }
                catch { }

                // 3. Display the PIN only through a private user-session dialog. It is never
                // placed in argv, desktop notifications, or persistent logs.
                string? temporaryPromptFile = null;
                try
                {
                    ProcessStartInfo? psiGui = null;
                    bool useZenity = File.Exists("/usr/bin/zenity") || File.Exists("/bin/zenity");
                    bool useKdialog = !useZenity && (File.Exists("/usr/bin/kdialog") || File.Exists("/bin/kdialog"));

                    if (useZenity)
                    {
                        psiGui = new ProcessStartInfo
                        {
                            FileName = shouldDropPrivileges ? "runuser" : "zenity",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardInput = true
                        };

                        if (shouldDropPrivileges)
                        {
                            psiGui.ArgumentList.Add("-u");
                            psiGui.ArgumentList.Add(session.UserName);
                            psiGui.ArgumentList.Add("--");
                            psiGui.ArgumentList.Add("env");
                            psiGui.ArgumentList.Add("LIBGL_ALWAYS_SOFTWARE=1");
                            psiGui.ArgumentList.Add("GSK_RENDERER=cairo");
                            psiGui.ArgumentList.Add("GDK_DEBUG=gl-disable");
                            psiGui.ArgumentList.Add("NO_AT_BRIDGE=1");
                            psiGui.ArgumentList.Add($"XDG_RUNTIME_DIR={runtimeDir}");
                            psiGui.ArgumentList.Add($"DBUS_SESSION_BUS_ADDRESS={busAddr}");
                            psiGui.ArgumentList.Add($"DISPLAY={display}");
                            psiGui.ArgumentList.Add($"WAYLAND_DISPLAY={waylandDisplay}");
                            psiGui.ArgumentList.Add($"HOME={userHome}");
                            psiGui.ArgumentList.Add("zenity");
                        }

                        psiGui.ArgumentList.Add("--text-info");
                        psiGui.ArgumentList.Add("--title=Tether Pairing Request");
                        psiGui.ArgumentList.Add("--filename=-");
                        psiGui.ArgumentList.Add("--timeout=60");
                    }
                    else if (useKdialog)
                    {
                        temporaryPromptFile = Path.Combine(Path.GetTempPath(), $"tether-pairing-{Guid.NewGuid():N}.txt");
                        using (var promptFile = new FileStream(
                            temporaryPromptFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        using (var writer = new StreamWriter(promptFile, new UTF8Encoding(false)))
                        {
                            writer.Write(body);
                            writer.Flush();
                            promptFile.Flush(flushToDisk: true);
                        }

                        if (OperatingSystem.IsLinux())
                        {
                            File.SetUnixFileMode(temporaryPromptFile,
                                UnixFileMode.UserRead | UnixFileMode.UserWrite);
                            if (shouldDropPrivileges && Chown(temporaryPromptFile, session.Uid, uint.MaxValue) != 0)
                                throw new IOException("Could not transfer the protected pairing prompt to the active desktop user.");
                        }

                        psiGui = new ProcessStartInfo
                        {
                            FileName = shouldDropPrivileges ? "runuser" : "kdialog",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        if (shouldDropPrivileges)
                        {
                            psiGui.ArgumentList.Add("-u");
                            psiGui.ArgumentList.Add(session.UserName);
                            psiGui.ArgumentList.Add("--");
                            psiGui.ArgumentList.Add("env");
                            psiGui.ArgumentList.Add($"XDG_RUNTIME_DIR={runtimeDir}");
                            psiGui.ArgumentList.Add($"DBUS_SESSION_BUS_ADDRESS={busAddr}");
                            psiGui.ArgumentList.Add($"DISPLAY={display}");
                            psiGui.ArgumentList.Add($"WAYLAND_DISPLAY={waylandDisplay}");
                            psiGui.ArgumentList.Add($"HOME={userHome}");
                            psiGui.ArgumentList.Add("kdialog");
                        }

                        psiGui.ArgumentList.Add("--title");
                        psiGui.ArgumentList.Add("Tether Pairing Request");
                        psiGui.ArgumentList.Add("--textbox");
                        psiGui.ArgumentList.Add(temporaryPromptFile);
                    }

                    if (psiGui != null)
                    {
                        psiGui.EnvironmentVariables["XDG_RUNTIME_DIR"] = runtimeDir;
                        psiGui.EnvironmentVariables["DBUS_SESSION_BUS_ADDRESS"] = busAddr;
                        psiGui.EnvironmentVariables["DISPLAY"] = display;
                        psiGui.EnvironmentVariables["WAYLAND_DISPLAY"] = waylandDisplay;
                        psiGui.EnvironmentVariables["HOME"] = userHome;
                        if (useZenity)
                        {
                            psiGui.EnvironmentVariables["LIBGL_ALWAYS_SOFTWARE"] = "1";
                            psiGui.EnvironmentVariables["GSK_RENDERER"] = "cairo";
                            psiGui.EnvironmentVariables["GDK_DEBUG"] = "gl-disable";
                            psiGui.EnvironmentVariables["NO_AT_BRIDGE"] = "1";
                        }

                        using var promptProcess = Process.Start(psiGui);
                        if (promptProcess != null)
                        {
                            if (useZenity)
                            {
                                await promptProcess.StandardInput.WriteAsync(body);
                                promptProcess.StandardInput.Close();
                            }

                            if (!promptProcess.WaitForExit(60_000))
                            {
                                try { promptProcess.Kill(entireProcessTree: true); } catch { }
                                try { promptProcess.WaitForExit(1000); } catch { }
                            }
                        }
                    }
                }
                finally
                {
                    if (temporaryPromptFile != null)
                    {
                        try { File.Delete(temporaryPromptFile); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"Could not display GUI pairing prompt: {ex.Message}");
            }
        });
    }
}
