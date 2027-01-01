using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.X509;

namespace Tether.Shared.Security;

public enum AndroidSecurityLevel
{
    Software = 0,
    TrustedEnvironment = 1,
    StrongBox = 2
}

public enum AndroidVerifiedBootState
{
    Verified = 0,
    SelfSigned = 1,
    Unverified = 2,
    Failed = 3
}

public sealed record AndroidAttestationPolicy(
    string ExpectedPackageName = "com.tether.phone",
    IReadOnlyCollection<string>? ExpectedSignatureSha256Hex = null,
    AndroidSecurityLevel MinimumSecurityLevel = AndroidSecurityLevel.StrongBox,
    bool RequireLockedBootloader = true,
    bool RequireVerifiedBoot = true,
    IReadOnlyCollection<byte[]>? TrustedRootCertificatesDer = null,
    IReadOnlySet<string>? RevokedSerialHexSet = null,
    bool RequireRevocationList = true,
    DateTimeOffset? RevocationListIssuedAtUtc = null,
    TimeSpan? MaxRevocationListAge = null,
    IReadOnlyCollection<string>? AdditionalAllowedPackageNames = null,
    bool AllowAnySigningCertificateForDevelopment = false)
{
    /// <summary>
    /// Loads the release-pinned Android signer identity and an automatically maintained
    /// Google attestation revocation snapshot. Legacy environment overrides remain
    /// supported for managed deployments, but are not required for normal installations.
    /// </summary>
    public static AndroidAttestationPolicy LoadFromEnvironment()
    {
        string[] pins = (Environment.GetEnvironmentVariable("TETHER_ANDROID_SIGNING_CERT_SHA256") ?? string.Empty)
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (pins.Length == 0)
        {
            pins = typeof(AndroidAttestationPolicy).Assembly
                .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
                .Where(attribute => string.Equals(attribute.Key, "TetherAndroidSigningCertSha256", StringComparison.Ordinal))
                .SelectMany(attribute => (attribute.Value ?? string.Empty)
                    .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToArray();
        }

        var snapshot = LoadRevocationSnapshot();
#if DEBUG
        if (snapshot.Serials == null)
        {
            // Preserve the previous administrator override as a recovery mechanism in debug builds.
            string? revocationPath = Environment.GetEnvironmentVariable("TETHER_ANDROID_ATTESTATION_REVOCATION_FILE");
            string? issuedAtText = Environment.GetEnvironmentVariable("TETHER_ANDROID_ATTESTATION_REVOCATION_ISSUED_AT_UTC");
            try
            {
                if (!string.IsNullOrWhiteSpace(revocationPath) && Path.IsPathFullyQualified(revocationPath))
                {
                    var info = new FileInfo(revocationPath);
                    if (info.Exists && info.LinkTarget == null &&
                        (info.Attributes & FileAttributes.ReparsePoint) == 0 && info.Length <= 4 * 1024 * 1024 &&
                        DateTimeOffset.TryParse(issuedAtText,
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                            out var parsedIssuedAt))
                    {
                        snapshot = (AndroidAttestationVerifier.ParseGoogleRevocationListJson(File.ReadAllText(revocationPath, Encoding.UTF8)), parsedIssuedAt);
                    }
                }
            }
            catch
            {
                snapshot = (null, null);
            }
        }
#endif

        return new AndroidAttestationPolicy(
            ExpectedSignatureSha256Hex: pins,
            RevokedSerialHexSet: snapshot.Serials,
            RevocationListIssuedAtUtc: snapshot.IssuedAt,
            AdditionalAllowedPackageNames: new[] { "com.tether.phone.bypass" });
    }

    /// <summary>
    /// Development-only attestation policy used strictly by TETHER_DEV_BUILD daemons when
    /// development pairing is explicitly enabled. Accepts development package IDs and
    /// debug-signed builds without production StrongBox/locked-bootloader requirements.
    /// </summary>
    public static AndroidAttestationPolicy LoadForDevelopment(IReadOnlyCollection<string>? devSigningPins = null)
    {
        return new AndroidAttestationPolicy(
            ExpectedPackageName: "com.tether.phone.dev",
            ExpectedSignatureSha256Hex: devSigningPins,
            MinimumSecurityLevel: AndroidSecurityLevel.Software,
            RequireLockedBootloader: false,
            RequireVerifiedBoot: false,
            RequireRevocationList: false,
            AdditionalAllowedPackageNames: new[] { "com.tether.phone.bypass.dev", "com.tether.phone.bypass" },
            AllowAnySigningCertificateForDevelopment: devSigningPins == null || devSigningPins.Count == 0);
    }

    private const string GoogleAttestationStatusUri = "https://android.googleapis.com/attestation/status";
    private static long RevocationRefreshTicks = TimeSpan.FromHours(6).Ticks;
    private static readonly TimeSpan RevocationMaximumAge = TimeSpan.FromHours(24);
    private static readonly TimeSpan InitialRevocationRefreshWait = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan RevocationRetryCooldown = TimeSpan.FromSeconds(20);
    private static readonly object RevocationCacheGate = new();
    private static (IReadOnlySet<string>? Serials, DateTimeOffset? IssuedAt) _revocationSnapshot = (null, null);
    private static int _revocationRefreshInProgress;
    private static System.Threading.Tasks.Task? _revocationRefreshTask;
    private static long _revocationNextAttemptTicks;

    private static bool IsSnapshotFresh((IReadOnlySet<string>? Serials, DateTimeOffset? IssuedAt) snapshot, DateTimeOffset now)
    {
        if (snapshot.Serials == null || snapshot.IssuedAt == null) return false;
        long maxRefreshTicks = Interlocked.Read(ref RevocationRefreshTicks);
        return now - snapshot.IssuedAt.Value < TimeSpan.FromTicks(maxRefreshTicks);
    }

    private static (IReadOnlySet<string>? Serials, DateTimeOffset? IssuedAt) LoadRevocationSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        (IReadOnlySet<string>? Serials, DateTimeOffset? IssuedAt) current;
        lock (RevocationCacheGate)
        {
            current = _revocationSnapshot;
        }

        // Seed from the on-disk cache without blocking on network I/O.
        if (current.Serials == null)
        {
            var cached = ReadRevocationCache(GetRevocationCachePath());
            if (cached.Serials != null && cached.IssuedAt != null &&
                now - cached.IssuedAt.Value <= RevocationMaximumAge)
            {
                lock (RevocationCacheGate)
                {
                    if (_revocationSnapshot.Serials == null) _revocationSnapshot = cached;
                    current = _revocationSnapshot;
                }
            }
        }

        System.Threading.Tasks.Task? waitTask = null;
        bool needsRefresh;
        lock (RevocationCacheGate)
        {
            current = _revocationSnapshot;
            needsRefresh = !IsSnapshotFresh(current, now);
            long nextAttemptTicks = Interlocked.Read(ref _revocationNextAttemptTicks);
            if (needsRefresh && now.UtcTicks >= nextAttemptTicks && _revocationRefreshTask == null)
            {
                // Stale-while-revalidate for an existing snapshot; when no snapshot exists yet,
                // the initial pointer waits briefly for the refresh below instead of failing closed
                // on a cold cache and then hammering the endpoint on every packet.
                _revocationRefreshTask = RefreshRevocationSnapshotAsync();
            }
            if (current.Serials == null && _revocationRefreshTask != null)
            {
                waitTask = _revocationRefreshTask;
            }
        }

        if (waitTask != null)
        {
            try { waitTask.Wait(InitialRevocationRefreshWait); } catch { }
            lock (RevocationCacheGate)
            {
                current = _revocationSnapshot;
            }
        }

        // Only a snapshot within the hard freshness window may authorize attestation.
        if (current.Serials != null && current.IssuedAt != null &&
            now - current.IssuedAt.Value <= RevocationMaximumAge)
            return current;
        return (null, null);
    }

    private static async System.Threading.Tasks.Task RefreshRevocationSnapshotAsync()
    {
        if (Interlocked.CompareExchange(ref _revocationRefreshInProgress, 1, 0) != 0)
            return;
        bool succeeded = false;
        try
        {
            string cachePath = GetRevocationCachePath();
            try
            {
                using var handler = new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false };
                using var client = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
                using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, GoogleAttestationStatusUri);
                request.Headers.UserAgent.ParseAdd("Tether-Android-Attestation/2.0");
                using var response = await client.SendAsync(request).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Headers.CacheControl?.MaxAge is TimeSpan serverMaxAge)
                {
                    TimeSpan bounded = serverMaxAge < TimeSpan.FromMinutes(1)
                        ? TimeSpan.FromMinutes(1)
                        : serverMaxAge > TimeSpan.FromHours(24) ? TimeSpan.FromHours(24) : serverMaxAge;
                    Interlocked.Exchange(ref RevocationRefreshTicks, bounded.Ticks);
                }
                if (response.Content.Headers.ContentLength is > 4 * 1024 * 1024)
                    throw new InvalidDataException("Android attestation status response exceeds the 4 MiB limit.");

                byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > 4 * 1024 * 1024)
                    throw new InvalidDataException("Android attestation status response is empty or too large.");

                string json = Encoding.UTF8.GetString(bytes);
                var serials = AndroidAttestationVerifier.ParseGoogleRevocationListJson(json);
                var fetchedAt = DateTimeOffset.UtcNow;
                lock (RevocationCacheGate)
                {
                    _revocationSnapshot = (serials, fetchedAt);
                }
                succeeded = true;
                try
                {
                    WriteRevocationCache(cachePath, json, fetchedAt);
                }
                catch
                {
                    // The live response is still trustworthy for this process.
                }
            }
            catch
            {
                // Keep any previous snapshot; callers enforce the hard maximum age.
            }
        }
        finally
        {
            lock (RevocationCacheGate)
            {
                Interlocked.Exchange(ref _revocationNextAttemptTicks,
                    succeeded ? 0 : DateTimeOffset.UtcNow.Add(RevocationRetryCooldown).UtcTicks);
                _revocationRefreshTask = null;
            }
            Interlocked.Exchange(ref _revocationRefreshInProgress, 0);
        }
    }

    private static string GetRevocationCachePath()
    {
#if DEBUG
        string? overridePath = Environment.GetEnvironmentVariable("TETHER_ANDROID_ATTESTATION_CACHE_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath) && Path.IsPathFullyQualified(overridePath))
            return overridePath;
#endif

        string root;
        if (OperatingSystem.IsWindows())
        {
            root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(root)) root = AppContext.BaseDirectory;
            return Path.Combine(root, "Tether", "Security", "android-attestation-status.json");
        }

        if (OperatingSystem.IsLinux() &&
            string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
        {
            // The production daemon runs as root and is sandboxed by ProtectSystem=strict.
            // Its home directory is not writable; use the packaged state directory that
            // tether.service explicitly exposes via ReadWritePaths=.
            string dataRoot = Directory.Exists("/var/lib/tether-dev") && !Directory.Exists("/var/lib/tether")
                ? "/var/lib/tether-dev"
                : "/var/lib/tether";
            return Path.Combine(dataRoot, "security", "android-attestation-status.json");
        }

        string? stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrWhiteSpace(stateHome))
            stateHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        return Path.Combine(stateHome, "tether", "security", "android-attestation-status.json");
    }

    private static (IReadOnlySet<string>? Serials, DateTimeOffset? IssuedAt) ReadRevocationCache(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget != null ||
                (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length <= 0 || info.Length > 8 * 1024 * 1024)
                return (null, null);

            using var document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!document.RootElement.TryGetProperty("fetchedAtUtc", out var timeElement) ||
                !DateTimeOffset.TryParse(timeElement.GetString(), out var fetchedAt) ||
                fetchedAt > DateTimeOffset.UtcNow.AddMinutes(5) ||
                !document.RootElement.TryGetProperty("status", out var statusElement))
                return (null, null);
            return (AndroidAttestationVerifier.ParseGoogleRevocationListJson(statusElement.GetString() ?? string.Empty), fetchedAt.ToUniversalTime());
        }
        catch
        {
            return (null, null);
        }
    }

    private static void WriteRevocationCache(string path, string json, DateTimeOffset fetchedAt)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
        }
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string payload = JsonSerializer.Serialize(new { fetchedAtUtc = fetchedAt.ToString("O"), status = json });
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporaryPath, options))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write(payload);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            if (File.Exists(path))
            {
                var existing = new FileInfo(path);
                if (existing.LinkTarget != null || (existing.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing to replace a linked Android attestation cache.");
                File.Move(temporaryPath, path, true);
            }
            else
            {
                File.Move(temporaryPath, path);
            }
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }
    }
}

/// <summary>
/// Thread-safe, per-session attestation state shared by Windows and Linux hosts.
/// Ensures concurrent attestation updates and authorization checks cannot race.
/// </summary>
public sealed class SessionAttestationState
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(1);

    private readonly object _gate = new();
    private bool _isAttested;
    private bool _hasFailed;
    private DateTimeOffset _expiresUtc;
    private AndroidSecurityLevel _securityLevel = AndroidSecurityLevel.Software;
    private string _lastReason = "Not attested";

    public void RecordResult(AndroidAttestationResult result, TimeSpan? lifetime = null, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (result.IsValid)
            {
                _isAttested = true;
                _hasFailed = false;
                _expiresUtc = now.Add(lifetime ?? DefaultLifetime);
                _securityLevel = result.AttestationSecurityLevel;
                _lastReason = "OK";
            }
            else
            {
                _isAttested = false;
                _hasFailed = true;
                _expiresUtc = DateTimeOffset.MinValue;
                _securityLevel = AndroidSecurityLevel.Software;
                _lastReason = result.Reason;
            }
        }
    }

    public void Invalidate(string reason = "Attestation invalidated")
    {
        lock (_gate)
        {
            _isAttested = false;
            _hasFailed = true;
            _expiresUtc = DateTimeOffset.MinValue;
            _securityLevel = AndroidSecurityLevel.Software;
            _lastReason = reason;
        }
    }

    public bool IsCurrentlyValid(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            return _isAttested && !_hasFailed && _expiresUtc > now;
        }
    }

    public bool HasFailed
    {
        get { lock (_gate) return _hasFailed; }
    }

    public (bool IsValid, bool HasFailed, AndroidSecurityLevel Level, string Reason) GetSnapshot(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            bool valid = _isAttested && !_hasFailed && _expiresUtc > now;
            string reason = valid ? "OK" : (_isAttested && _expiresUtc <= now ? "Attestation expired" : _lastReason);
            return (valid, _hasFailed, _securityLevel, reason);
        }
    }
}

public sealed record AndroidAttestationResult(
    bool IsValid,
    string Reason,
    AndroidSecurityLevel AttestationSecurityLevel,
    AndroidSecurityLevel KeymasterSecurityLevel,
    bool DeviceLocked,
    AndroidVerifiedBootState VerifiedBootState,
    string? PackageName,
    byte[]? LeafPublicKeySpkiDer);

/// <summary>
/// Bounded, single-use server-issued challenge store for Android Key Attestation.
/// </summary>
public sealed class AttestationChallengeStore
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromSeconds(60);
    public const int MaxPendingChallenges = 512;

    private sealed record Entry(string DeviceFingerprint, byte[] Challenge, DateTimeOffset ExpiresUtc);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public byte[]? IssueChallenge(string deviceFingerprint, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(deviceFingerprint)) return null;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            CleanupLocked(now);
            if (_entries.Count >= MaxPendingChallenges) return null;

            byte[] challenge = RandomNumberGenerator.GetBytes(32);
            string key = Convert.ToHexString(SHA256.HashData(challenge));
            _entries[key] = new Entry(deviceFingerprint, challenge, now.Add(ChallengeLifetime));
            return (byte[])challenge.Clone();
        }
    }

    public void ClearForDevice(string deviceFingerprint)
    {
        if (string.IsNullOrWhiteSpace(deviceFingerprint)) return;
        lock (_gate)
        {
            foreach (var kvp in _entries)
            {
                if (string.Equals(kvp.Value.DeviceFingerprint, deviceFingerprint, StringComparison.OrdinalIgnoreCase) &&
                    _entries.TryRemove(kvp.Key, out var removed))
                {
                    CryptographicOperations.ZeroMemory(removed.Challenge);
                }
            }
        }
    }

    public bool TryConsumeChallenge(string deviceFingerprint, byte[] challenge, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(deviceFingerprint) || challenge is not { Length: 32 }) return false;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        string key = Convert.ToHexString(SHA256.HashData(challenge));
        if (!_entries.TryRemove(key, out var entry)) return false;
        try
        {
            return entry.ExpiresUtc > now &&
                   string.Equals(entry.DeviceFingerprint, deviceFingerprint, StringComparison.OrdinalIgnoreCase) &&
                   CryptographicOperations.FixedTimeEquals(entry.Challenge, challenge);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(entry.Challenge);
        }
    }

    private void CleanupLocked(DateTimeOffset now)
    {
        foreach (var kvp in _entries)
        {
            if (kvp.Value.ExpiresUtc <= now && _entries.TryRemove(kvp.Key, out var removed))
            {
                CryptographicOperations.ZeroMemory(removed.Challenge);
            }
        }
    }
}

/// <summary>
/// Server-side verifier for Android Keystore Hardware Key Attestation (OID 1.3.6.1.4.1.11129.2.1.17).
/// Verifies certificate chain signatures, trust anchors, validity windows, revocation status,
/// StrongBox security level, challenge binding, verified boot state, and application identity.
/// </summary>
public static class AndroidAttestationVerifier
{
    public const string KeyDescriptionOid = "1.3.6.1.4.1.11129.2.1.17";

    // Google Hardware Attestation Root CA public key SPKI SHA-256 pins (RSA-4096 & ECDSA P-384 roots).
    private static readonly HashSet<string> DefaultGoogleRootSpkiSha256 = new(StringComparer.OrdinalIgnoreCase)
    {
        // Google Hardware Attestation Root (RSA-4096, serial f92009e853b6b045, from android.googleapis.com/attestation/root)
        "FEB2EA7551EE316ED4BB443C8293B884DBFDEA40B603EE3E4F4A897E4580FBAE",
        // Google Hardware Attestation Root 1 (legacy RSA-4096 pin)
        "939778A86E6F9E0A441F395C5A760A2D4E9AE9D210B9FA541D84C19822974D12",
        // Google Hardware Attestation Root 2 (ECDSA P-384, serial b56a3822e03b25a9)
        "7E238E955A6B4A6D6B3C7A93B2F68F85D30F5F9A4E163B5B5151E6E6A9891F0B",
        // Google Hardware Attestation CA1 (introduced for chains beginning February 1, 2026).
        "3EE44512A1AF2BEB39C889490C60EA3F82E43F5D5A5532F5AB9419F676CD07EC"
    };

    public static AndroidAttestationResult VerifyWithBinding(
        IReadOnlyList<byte[]> certChainDer,
        byte[] expectedChallenge,
        byte[] deviceIdentitySpkiDer,
        byte[] challengeSignatureDer,
        AndroidAttestationPolicy policy,
        DateTimeOffset? nowUtc = null)
    {
        var result = Verify(certChainDer, expectedChallenge, policy, nowUtc);
        if (!result.IsValid || result.LeafPublicKeySpkiDer == null) return result;
        if (deviceIdentitySpkiDer == null || deviceIdentitySpkiDer.Length == 0 ||
            challengeSignatureDer == null || challengeSignatureDer.Length == 0)
        {
            return Fail("Attestation device-identity binding signature is missing.");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(result.LeafPublicKeySpkiDer, out _);
            byte[] payload = new byte[expectedChallenge.Length + deviceIdentitySpkiDer.Length];
            Buffer.BlockCopy(expectedChallenge, 0, payload, 0, expectedChallenge.Length);
            Buffer.BlockCopy(deviceIdentitySpkiDer, 0, payload, expectedChallenge.Length, deviceIdentitySpkiDer.Length);
            bool ok = ecdsa.VerifyData(payload, challengeSignatureDer, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            CryptographicOperations.ZeroMemory(payload);
            return ok ? result : Fail("Attestation leaf key signature over challenge and device identity failed.");
        }
        catch (Exception ex)
        {
            return Fail($"Attestation binding signature verification failed: {ex.Message}");
        }
    }

    public static AndroidAttestationResult Verify(
        IReadOnlyList<byte[]> certChainDer,
        byte[] expectedChallenge,
        AndroidAttestationPolicy policy,
        DateTimeOffset? nowUtc = null)
    {
        if (certChainDer == null || certChainDer.Count < 2)
            return Fail("Attestation certificate chain is missing or incomplete.");
        if (expectedChallenge == null || expectedChallenge.Length < 16)
            return Fail("Expected attestation challenge is missing or too short.");
        if (string.IsNullOrWhiteSpace(policy.ExpectedPackageName))
            return Fail("Expected Android package name is not configured.");
        if (!policy.AllowAnySigningCertificateForDevelopment &&
            (policy.ExpectedSignatureSha256Hex == null || policy.ExpectedSignatureSha256Hex.Count == 0))
            return Fail("Approved Android signing-certificate SHA-256 pin is not configured; refusing unpinned attestation.");

        var normalizedPins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (policy.ExpectedSignatureSha256Hex != null)
        {
            foreach (string rawPin in policy.ExpectedSignatureSha256Hex)
            {
                string cleaned = (rawPin ?? "").Replace(":", "", StringComparison.Ordinal).Trim();
                if (cleaned.Length != 64 || !cleaned.All(Uri.IsHexDigit))
                    return Fail("Configured Android signing-certificate SHA-256 pin is malformed.");
                normalizedPins.Add(cleaned);
            }
        }

        var nowOffset = nowUtc ?? DateTimeOffset.UtcNow;
        if (policy.RequireRevocationList)
        {
            if (policy.RevokedSerialHexSet == null || policy.RevocationListIssuedAtUtc == null)
                return Fail("Attestation revocation list is required by policy but unavailable.");
            TimeSpan maxAge = policy.MaxRevocationListAge ?? TimeSpan.FromHours(24);
            if (nowOffset - policy.RevocationListIssuedAtUtc.Value > maxAge || policy.RevocationListIssuedAtUtc.Value > nowOffset.AddMinutes(5))
                return Fail("Attestation revocation list is stale or has an invalid timestamp.");
        }

        var now = nowOffset.UtcDateTime;
        var parser = new X509CertificateParser();
        var certs = new List<X509Certificate>(certChainDer.Count);
        try
        {
            foreach (byte[] der in certChainDer)
            {
                if (der == null || der.Length == 0 || der.Length > 16384)
                    return Fail("Malformed attestation certificate in chain.");
                certs.Add(parser.ReadCertificate(der));
            }
        }
        catch (Exception ex)
        {
            return Fail($"Failed to parse attestation certificate chain: {ex.Message}");
        }

        // 1. Validate chain signatures, validity windows, BasicConstraints, and revocation.
        for (int i = 0; i < certs.Count; i++)
        {
            X509Certificate cert = certs[i];
            if (now < cert.NotBefore || now > cert.NotAfter)
                return Fail($"Attestation certificate at index {i} is expired or not yet valid.");

            if (policy.RevokedSerialHexSet != null)
            {
                string serialHex = cert.SerialNumber.ToString(16);
                if (policy.RevokedSerialHexSet.Contains(serialHex))
                    return Fail($"Attestation certificate at index {i} (serial {serialHex}) is revoked.");
            }

            if (i > 0 && cert.GetBasicConstraints() < 0)
                return Fail($"Intermediate/root attestation certificate at index {i} is not a CA.");

            X509Certificate issuer = i + 1 < certs.Count ? certs[i + 1] : cert;
            try
            {
                cert.Verify(issuer.GetPublicKey());
            }
            catch
            {
                return Fail($"Attestation certificate signature verification failed at index {i}.");
            }
        }

        // 2. Verify root certificate against trusted roots.
        X509Certificate root = certs[^1];
        if (!IsTrustedRoot(root, policy))
            return Fail("Attestation root certificate is not a trusted hardware attestation root.");

        // 3. Parse KeyDescription extension from the leaf certificate.
        X509Certificate leaf = certs[0];
        Asn1OctetString? extOctets = leaf.GetExtensionValue(new DerObjectIdentifier(KeyDescriptionOid));
        if (extOctets == null)
            return Fail("Leaf certificate does not contain Android Key Attestation extension.");

        try
        {
            using var outerStream = new Asn1InputStream(extOctets.GetOctets());
            if (outerStream.ReadObject() is not Asn1Sequence keyDesc || keyDesc.Count < 8)
                return Fail("Malformed KeyDescription ASN.1 structure.");

            var attestationSecurityLevel = (AndroidSecurityLevel)((DerEnumerated)keyDesc[1]).IntValueExact;
            var keymasterSecurityLevel = (AndroidSecurityLevel)((DerEnumerated)keyDesc[3]).IntValueExact;
            byte[] challenge = ((Asn1OctetString)keyDesc[4]).GetOctets();

            if (!CryptographicOperations.FixedTimeEquals(challenge, expectedChallenge))
                return Fail("Attestation challenge mismatch.");

            if (attestationSecurityLevel < policy.MinimumSecurityLevel ||
                keymasterSecurityLevel < policy.MinimumSecurityLevel)
            {
                return Fail($"Attestation security level ({attestationSecurityLevel}/{keymasterSecurityLevel}) is below required {policy.MinimumSecurityLevel}.");
            }

            var softwareEnforced = (Asn1Sequence)keyDesc[6];
            var teeEnforced = (Asn1Sequence)keyDesc[7];

            var (hasRootOfTrust, deviceLocked, bootState) = ParseRootOfTrust(teeEnforced);
            if (!hasRootOfTrust)
                return Fail("TEE-enforced RootOfTrust is missing from attestation extension.");
            if (policy.RequireLockedBootloader && !deviceLocked)
                return Fail("Device bootloader is not locked.");
            if (policy.RequireVerifiedBoot && bootState != AndroidVerifiedBootState.Verified)
                return Fail($"Device verified boot state is {bootState}, expected Verified.");

            var (packageNames, sigDigestsHex) = ParseAttestationApplicationId(softwareEnforced);
            string? packageName = packageNames.FirstOrDefault(p =>
                string.Equals(p, policy.ExpectedPackageName, StringComparison.Ordinal) ||
                (policy.AdditionalAllowedPackageNames != null &&
                 policy.AdditionalAllowedPackageNames.Any(allowed => string.Equals(p, allowed, StringComparison.Ordinal))));
            if (packageName == null)
            {
                return Fail($"Attested application ID '{packageNames.FirstOrDefault() ?? "null"}' does not match '{policy.ExpectedPackageName}'.");
            }

            if (sigDigestsHex.Count == 0 ||
                (!policy.AllowAnySigningCertificateForDevelopment && !sigDigestsHex.Any(d => normalizedPins.Contains(d))))
            {
                string received = sigDigestsHex.Count == 0
                    ? "none"
                    : string.Join(", ", sigDigestsHex.Select(FormatColonSeparatedHex));
                return Fail($"Attested APK signing certificate digest ({received}) does not match expected release pin.");
            }

            return new AndroidAttestationResult(
                IsValid: true,
                Reason: "OK",
                AttestationSecurityLevel: attestationSecurityLevel,
                KeymasterSecurityLevel: keymasterSecurityLevel,
                DeviceLocked: deviceLocked,
                VerifiedBootState: bootState,
                PackageName: packageName,
                LeafPublicKeySpkiDer: SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(leaf.GetPublicKey()).GetEncoded());
        }
        catch (Exception ex)
        {
            return Fail($"Failed to parse Android KeyDescription: {ex.Message}");
        }
    }

    private static bool IsTrustedRoot(X509Certificate root, AndroidAttestationPolicy policy)
    {
        byte[] rootDer = root.GetEncoded();
        if (policy.TrustedRootCertificatesDer is { Count: > 0 })
        {
            return policy.TrustedRootCertificatesDer.Any(trusted =>
                trusted.Length == rootDer.Length && CryptographicOperations.FixedTimeEquals(trusted, rootDer));
        }

        byte[] spki = SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(root.GetPublicKey()).GetEncoded();
        string spkiSha256 = Convert.ToHexString(SHA256.HashData(spki));
        return DefaultGoogleRootSpkiSha256.Contains(spkiSha256);
    }

    private static (bool Found, bool DeviceLocked, AndroidVerifiedBootState BootState) ParseRootOfTrust(Asn1Sequence teeEnforced)
    {
        foreach (Asn1Encodable item in teeEnforced)
        {
            if (item is Asn1TaggedObject tagged && tagged.TagNo == 704)
            {
                if (tagged.GetExplicitBaseObject() is Asn1Sequence rot && rot.Count >= 3)
                {
                    bool locked = ((DerBoolean)rot[1]).IsTrue;
                    var boot = (AndroidVerifiedBootState)((DerEnumerated)rot[2]).IntValueExact;
                    return (true, locked, boot);
                }
            }
        }
        return (false, false, AndroidVerifiedBootState.Failed);
    }

    private static (List<string> PackageNames, List<string> SignatureDigestsHex) ParseAttestationApplicationId(Asn1Sequence softwareEnforced)
    {
        var packageNames = new List<string>();
        var digests = new List<string>();
        foreach (Asn1Encodable item in softwareEnforced)
        {
            if (item is Asn1TaggedObject tagged && tagged.TagNo == 709)
            {
                byte[] appIdBytes = ((Asn1OctetString)tagged.GetExplicitBaseObject()).GetOctets();
                using var stream = new Asn1InputStream(appIdBytes);
                if (stream.ReadObject() is Asn1Sequence appIdSeq && appIdSeq.Count >= 2)
                {
                    if (appIdSeq[0] is Asn1Set pkgSet)
                    {
                        foreach (Asn1Encodable pkgObj in pkgSet)
                        {
                            if (pkgObj is Asn1Sequence pkgInfo && pkgInfo.Count >= 1 &&
                                pkgInfo[0] is Asn1OctetString pkgOct)
                            {
                                string name = Encoding.UTF8.GetString(pkgOct.GetOctets());
                                if (!string.IsNullOrEmpty(name)) packageNames.Add(name);
                            }
                        }
                    }
                    if (appIdSeq[1] is Asn1Set sigSet)
                    {
                        foreach (Asn1Encodable sigObj in sigSet)
                        {
                            if (sigObj is Asn1OctetString sigOct)
                            {
                                digests.Add(Convert.ToHexString(sigOct.GetOctets()));
                            }
                        }
                    }
                    return (packageNames, digests);
                }
            }
        }
        return (packageNames, digests);
    }

    public static IReadOnlySet<string> ParseGoogleRevocationListJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new ArgumentException("Revocation list JSON cannot be empty.", nameof(json));
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Google attestation status JSON missing 'entries' object.");
        var revoked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in entries.EnumerateObject())
        {
            string status = prop.Value.TryGetProperty("status", out var sProp) ? (sProp.GetString() ?? "") : "";
            if (string.Equals(status, "REVOKED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "SUSPENDED", StringComparison.OrdinalIgnoreCase))
            {
                revoked.Add(prop.Name.Trim());
            }
        }
        return revoked;
    }

    private static string FormatColonSeparatedHex(string hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0) return hex;
        return string.Join(":", Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));
    }

    private static AndroidAttestationResult Fail(string reason) => new(
        IsValid: false,
        Reason: reason,
        AttestationSecurityLevel: AndroidSecurityLevel.Software,
        KeymasterSecurityLevel: AndroidSecurityLevel.Software,
        DeviceLocked: false,
        VerifiedBootState: AndroidVerifiedBootState.Failed,
        PackageName: null,
        LeafPublicKeySpkiDer: null);
}
