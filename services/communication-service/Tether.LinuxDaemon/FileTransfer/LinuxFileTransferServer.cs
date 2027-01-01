using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Desktop;
using Tether.LinuxDaemon.Trust;
using Tether.LinuxDaemon.Sessions;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.FileTransfer;

public sealed class LinuxFileTransferServer : IHostedService, IDisposable
{

    private static bool IsSha512Hex(string value) =>
        value.Length == 128 && value.All(Uri.IsHexDigit);

    private static bool FixedTimeHexEquals(string left, string right)
    {
        if (!IsSha512Hex(left) || !IsSha512Hex(right)) return false;
        byte[] leftBytes = Encoding.ASCII.GetBytes(left.ToLowerInvariant());
        byte[] rightBytes = Encoding.ASCII.GetBytes(right.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static async Task<(string? hash, bool tooLarge)> ComputeBufferedContentSha512Async(HttpContext context)
    {
        if (context.Request.ContentLength is > MaxSignedControlBodyBytes) return (null, true);
        if (!context.Request.Body.CanSeek) context.Request.EnableBuffering();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        byte[] buffer = new byte[8192];
        long total = 0;
        try
        {
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer.AsMemory(), context.RequestAborted)) > 0)
            {
                total += read;
                if (total > MaxSignedControlBodyBytes) return (null, true);
                hash.AppendData(buffer.AsSpan(0, read));
            }
            return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), false);
        }
        finally
        {
            if (context.Request.Body.CanSeek) context.Request.Body.Position = 0;
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    /// <summary>
    /// Maps every API route to the exact capability it requires. Unknown /api routes return null
    /// (fail closed). Matches the Windows FileTransferAuthMiddleware route table.
    /// </summary>
    internal static string? RequiredCapabilityForPath(string normalizedPath)
    {
        if (!normalizedPath.StartsWith("/api/", StringComparison.Ordinal)) return "";

        if (normalizedPath == "/api/fs" || normalizedPath.StartsWith("/api/fs/", StringComparison.Ordinal))
            return TetherCapabilities.Files;

        if (normalizedPath.StartsWith("/api/desktop/stream", StringComparison.Ordinal) ||
            normalizedPath.StartsWith("/api/desktop/video", StringComparison.Ordinal) ||
            normalizedPath.StartsWith("/api/desktop/screenshot", StringComparison.Ordinal))
            return TetherCapabilities.Input;

        if (normalizedPath.StartsWith("/api/desktop/windows", StringComparison.Ordinal) ||
            normalizedPath.StartsWith("/api/apps/catalog", StringComparison.Ordinal))
            return TetherCapabilities.AppManagement;

        return null;
    }

    internal static bool IsLoopbackLocalUiRequest(IPAddress? remoteIp) =>
        remoteIp != null && IPAddress.IsLoopback(remoteIp);

    private const long MaxUploadSizeBytes = 4L * 1024L * 1024L * 1024L; // 4 GB limit
    private const int MaxSignedControlBodyBytes = 64 * 1024;

    private readonly ITetherLogger _logger;
    private readonly IHostIdentity _identity;
    private readonly LinuxDaemonConfig _config;
    private readonly LinuxTokenStore _tokenStore;
    private readonly LinuxTrustStore? _trustStore;
    private readonly LinuxDesktopManager _desktopManager;
    private readonly LinuxSessionManager? _sessionManager;
    private const int MaxSeenProofs = 4096;
    private const int MaxSeenProofsPerDevice = 256;
    private readonly Dictionary<string, (DateTimeOffset expiry, string quotaKey)> _seenProofs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _seenProofsPerDevice = new(StringComparer.Ordinal);
    private readonly object _proofCacheLock = new();
    private readonly ConcurrentDictionary<string, (string hash, long length, long lastWriteTicks)> _downloadHashCache = new();
    private readonly SlidingWindowIpRateLimiter _rateLimiter = new();
    private readonly SemaphoreSlim _uploadSlots = new(4, 4);
    private WebApplication? _app;
    internal int BoundPort { get; private set; }

    [DllImport("libc", SetLastError = true, EntryPoint = "realpath")]
    private static extern IntPtr realpath(string path, IntPtr resolvedPath);

    [DllImport("libc", SetLastError = true, EntryPoint = "free")]
    private static extern void libc_free(IntPtr ptr);

    [DllImport("libc", SetLastError = true, EntryPoint = "chown")]
    private static extern int chown(string pathname, uint owner, uint group);

    /// <summary>
    /// Files/directories created by the root daemon must belong to the active desktop user
    /// so they are usable from the user's own desktop applications.
    /// </summary>
    private static void ApplyDesktopUserOwnership(string path, bool isDirectory, bool setMode = true)
    {
        if (!OperatingSystem.IsLinux() || !PlatformDetection.IsRoot) return;
        var session = PlatformDetection.GetActiveSessionInfo();
        if (session.Uid == 0 || string.IsNullOrWhiteSpace(session.UserName) ||
            string.Equals(session.UserName, "root", StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            if (setMode)
            {
                UnixFileMode mode = isDirectory
                    ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                      UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                      UnixFileMode.OtherRead | UnixFileMode.OtherExecute
                    : UnixFileMode.UserRead | UnixFileMode.UserWrite |
                      UnixFileMode.GroupRead | UnixFileMode.OtherRead;
                File.SetUnixFileMode(path, mode);
            }
        }
        catch { }

        uint gid = session.Gid != 0 ? session.Gid : session.Uid;
        try { chown(path, session.Uid, gid); } catch { }
    }

    public LinuxFileTransferServer(
        ITetherLogger logger,
        IHostIdentity identity,
        LinuxDaemonConfig config,
        LinuxTokenStore tokenStore,
        LinuxTrustStore? trustStore = null,
        LinuxDesktopManager? desktopManager = null,
        LinuxSessionManager? sessionManager = null)
    {
        _logger = logger;
        _identity = identity;
        _config = config;
        _tokenStore = tokenStore;
        _trustStore = trustStore;
        _desktopManager = desktopManager ?? new LinuxDesktopManager(logger, config.DataDir);
        _sessionManager = sessionManager;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateBuilder();

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(_config.FileTransferPort, listenOptions =>
            {
                listenOptions.UseHttps(new HttpsConnectionAdapterOptions
                {
                    ServerCertificate = _identity.Certificate,
                    ClientCertificateMode = ClientCertificateMode.NoCertificate,
                    SslProtocols = SslProtocols.Tls13
                });
            });
            options.Limits.MaxRequestBodySize = MaxUploadSizeBytes;
        });

        builder.Services.AddRouting();

        _app = builder.Build();

        _app.Use(async (context, next) =>
        {
            if (!_rateLimiter.IsAllowed(context.Connection.RemoteIpAddress))
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await context.Response.WriteAsync("Too Many Requests");
                return;
            }
            await next();
        });

        // Middleware: Token Validation and Cryptographic Client Proof Verification
        _app.Use(async (context, next) =>
        {
            // Allow health check without token
            if (context.Request.Path == "/health")
            {
                context.Response.StatusCode = 200;
                await context.Response.WriteAsync("OK");
                return;
            }

            string? token = null;
            string? authHeader = context.Request.Headers["Authorization"].FirstOrDefault();
            if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                token = authHeader.Substring(7).Trim();
            }
            else
            {
                token = context.Request.Headers["X-Tether-Token"].FirstOrDefault();
            }

            // Transfer tokens are only accepted from headers; query-string tokens leak through logs and proxies.

            if (string.IsNullOrEmpty(token) || !_tokenStore.TryGetToken(token, out var tokenInfo) || tokenInfo == null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Invalid or expired transfer token" });
                return;
            }

            string requestPath = context.Request.Path.Value ?? "";
            string? requiredCapability = RequiredCapabilityForPath(requestPath);
            if (requiredCapability == null)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "Forbidden: Unknown API endpoint" });
                return;
            }

            bool isLoopback = IsLoopbackLocalUiRequest(context.Connection.RemoteIpAddress);
            if (isLoopback && tokenInfo.DeviceFingerprint == "LOCAL_UI")
            {
                // LOCAL_UI is strictly denied direct filesystem endpoints and unknown routes.
                if (requiredCapability.Length > 0 || requestPath.StartsWith("/api/fs", StringComparison.Ordinal))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { error = "Forbidden: Local UI token is not authorized for this endpoint" });
                    return;
                }
                context.Items["TokenInfo"] = tokenInfo;
                context.Items["DeviceFingerprint"] = tokenInfo.DeviceFingerprint;
                await next();
                return;
            }

            // Per-route capability check (token must hold the exact endpoint capability).
            if (requiredCapability.Length > 0 &&
                !TetherCapabilities.HasExactCapability(tokenInfo.Capabilities, requiredCapability))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "Forbidden: Token lacks required capability" });
                return;
            }

            // Client device fingerprint check
            string? clientDeviceFp = context.Request.Headers["X-Tether-Device"].FirstOrDefault();
            if (!string.IsNullOrEmpty(clientDeviceFp) && !string.IsNullOrEmpty(tokenInfo.DeviceFingerprint) &&
                !string.Equals(clientDeviceFp, tokenInfo.DeviceFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "Forbidden: Device mismatch for transfer token" });
                return;
            }

            // TETH-SEC-LNX-003: Mandatory Cryptographic Client Proof & Timestamp Validation (Strict Fail-Closed)

            if (!context.Request.Headers.TryGetValue("X-Tether-Client-Proof", out var proofHeader) ||
                !context.Request.Headers.TryGetValue("X-Tether-Client-Timestamp", out var tsHeader))
            {
                _logger.Warning($"LinuxFileTransferServer: Missing mandatory client proof headers from {context.Connection.RemoteIpAddress}");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Missing mandatory client proof headers (X-Tether-Client-Proof, X-Tether-Client-Timestamp)" });
                return;
            }

            string proofBase64 = proofHeader.ToString().Trim();
            string tsStr = tsHeader.ToString().Trim();
            string clientWinSpki = context.Request.Headers.TryGetValue("X-Tether-Client-WinSpki", out var spkiH)
                ? spkiH.ToString().Trim()
                : "";

            if (string.IsNullOrEmpty(proofBase64))
            {
                _logger.Warning($"LinuxFileTransferServer: Empty client proof header from {context.Connection.RemoteIpAddress}");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Empty client proof" });
                return;
            }

            // Canonical base64 only: reject internal whitespace and non-canonical encodings that
            // would otherwise allow the same signature bytes to bypass the replay cache.
            if (proofBase64.Any(char.IsWhiteSpace))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Non-canonical client proof encoding" });
                return;
            }
            byte[] proofBytes;
            try
            {
                proofBytes = Convert.FromBase64String(proofBase64);
            }
            catch (FormatException)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Non-canonical client proof encoding" });
                return;
            }
            if (proofBytes.Length == 0 || !string.Equals(Convert.ToBase64String(proofBytes), proofBase64, StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Non-canonical client proof encoding" });
                return;
            }

            if (!long.TryParse(tsStr, out long tsMs))
            {
                _logger.Warning($"LinuxFileTransferServer: Malformed timestamp header '{tsStr}' from {context.Connection.RemoteIpAddress}");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Malformed timestamp header" });
                return;
            }

            DateTimeOffset clientTime;
            try
            {
                clientTime = DateTimeOffset.FromUnixTimeMilliseconds(tsMs);
            }
            catch (ArgumentOutOfRangeException)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Timestamp is outside the supported range" });
                return;
            }

            var timeDelta = Math.Abs((DateTimeOffset.UtcNow - clientTime).TotalMinutes);
            if (timeDelta > 5)
            {
                _logger.Warning($"LinuxFileTransferServer: Client timestamp out of bounds ({timeDelta:F1} mins delta) from {context.Connection.RemoteIpAddress}");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Request timestamp expired or clock skew out of bounds (> 5 minutes)" });
                return;
            }

            if (proofBase64.Length == 0 || proofBase64.Length > 8192)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Client proof is too large" });
                return;
            }

            // Trust store & device binding verification
            if (_trustStore == null)
            {
                _logger.Warning($"LinuxFileTransferServer: Trust store unavailable while verifying {tokenInfo.DeviceFingerprint}");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Trust store unavailable" });
                return;
            }

            if (string.IsNullOrEmpty(tokenInfo.DeviceFingerprint))
            {
                _logger.Warning("LinuxFileTransferServer: Token lacks device fingerprint binding.");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Token not bound to any device" });
                return;
            }

            var pairedPhone = _trustStore.FindByFingerprint(tokenInfo.DeviceFingerprint);
            if (pairedPhone == null || string.IsNullOrEmpty(pairedPhone.PublicKeySpkiBase64))
            {
                _logger.Warning($"LinuxFileTransferServer: Device '{tokenInfo.DeviceFingerprint}' not found in trust store.");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Device not paired or untrusted" });
                return;
            }
            if (requiredCapability.Length > 0 &&
                !TetherCapabilities.HasExactCapability(pairedPhone.Capabilities, requiredCapability))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "Forbidden: Device lacks required capability" });
                return;
            }

            string hostSpki = _identity.GetPublicKeySpkiBase64();
            // The mobile client signs the exact pinned host identity. Require that identity
            // binding and never accept the legacy empty-SPKI proof candidate.
            if (string.IsNullOrEmpty(clientWinSpki) ||
                !string.Equals(clientWinSpki, hostSpki, StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Missing or mismatched server identity binding" });
                return;
            }

            string rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
            if (rawTarget.Length == 0 || rawTarget.Length > 8192 ||
                !rawTarget.StartsWith("/", StringComparison.Ordinal) || rawTarget.Contains('#'))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { error = "Bad Request: Invalid raw request target" });
                return;
            }

            string contentSha512 = context.Request.Headers["X-Tether-Content-SHA512"].ToString().Trim().ToLowerInvariant();
            if (!IsSha512Hex(contentSha512))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { error = "Bad Request: Missing or malformed content digest" });
                return;
            }

            if (HttpMethods.IsPost(context.Request.Method) &&
                string.Equals(requestPath, "/api/fs/upload", StringComparison.OrdinalIgnoreCase))
            {
                string fileDigest = context.Request.Headers["X-Tether-File-SHA512"].ToString().Trim().ToLowerInvariant();
                if (!IsSha512Hex(fileDigest))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "Bad Request: Missing or malformed file digest" });
                    return;
                }
                if (!FixedTimeHexEquals(contentSha512, fileDigest))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "Bad Request: Request content digest mismatch" });
                    return;
                }
            }
            else
            {
                var (actualContentSha512, tooLarge) = await ComputeBufferedContentSha512Async(context);
                if (tooLarge)
                {
                    context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                    await context.Response.WriteAsJsonAsync(new { error = "Payload Too Large: Signed control body exceeds limit" });
                    return;
                }
                if (actualContentSha512 == null || !FixedTimeHexEquals(contentSha512, actualContentSha512))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "Bad Request: Request content digest mismatch" });
                    return;
                }
            }

            byte[] proofData = FileTransferRequestProof.Build(
                token, tsStr, hostSpki, context.Request.Method, rawTarget, contentSha512);
            bool signatureVerified;
            try
            {
                signatureVerified = VerifyClientProofSignature(
                    pairedPhone.PqcPublicKeyBase64,
                    proofData,
                    proofBase64);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(proofData);
            }

            if (!signatureVerified)
            {
                _logger.Warning($"LinuxFileTransferServer: Client cryptographic proof verification failed for {tokenInfo.DeviceFingerprint}");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Invalid client proof signature" });
                return;
            }

            // Only authenticated proofs enter the replay cache. Key on SHA-256 of decoded
            // signature bytes with per-device quotas and atomic duplicate detection.
            string replayKey = Convert.ToHexString(SHA256.HashData(proofBytes));
            bool replayed;
            bool cacheFull;
            bool quotaExceeded;
            lock (_proofCacheLock)
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                DateTimeOffset cutoff = now.AddMinutes(-6);
                var expired = _seenProofs.Where(kv => kv.Value.expiry < cutoff).Select(kv => kv.Key).ToList();
                foreach (string stale in expired)
                {
                    if (_seenProofs.Remove(stale, out var entry) && entry.quotaKey.Length > 0 &&
                        _seenProofsPerDevice.TryGetValue(entry.quotaKey, out int count))
                    {
                        if (count <= 1) _seenProofsPerDevice.Remove(entry.quotaKey);
                        else _seenProofsPerDevice[entry.quotaKey] = count - 1;
                    }
                }

                string quotaKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tokenInfo.DeviceFingerprint ?? "")));
                _seenProofsPerDevice.TryGetValue(quotaKey, out int quotaCount);
                quotaExceeded = quotaCount >= MaxSeenProofsPerDevice;
                cacheFull = _seenProofs.Count >= MaxSeenProofs;
                if (!quotaExceeded && !cacheFull)
                {
                    if (_seenProofs.ContainsKey(replayKey))
                    {
                        replayed = true;
                    }
                    else
                    {
                        _seenProofs[replayKey] = (now.AddMinutes(6), quotaKey);
                        _seenProofsPerDevice[quotaKey] = quotaCount + 1;
                        replayed = false;
                    }
                }
                else
                {
                    replayed = false;
                }
            }

            if (cacheFull || quotaExceeded)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { error = "Authentication replay cache is temporarily full; retry shortly." });
                return;
            }

            if (replayed)
            {
                _logger.Warning($"LinuxFileTransferServer: Replayed client proof detected from {context.Connection.RemoteIpAddress}");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Replayed client proof" });
                return;
            }

            // Consume one token use atomically only after all proof checks succeed.
            if (!_tokenStore.ValidateAndConsumeToken(token, null, tokenInfo.DeviceFingerprint, out var consumedToken) ||
                consumedToken == null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized: Transfer token exhausted or expired" });
                return;
            }

            if (string.Equals(requiredCapability, TetherCapabilities.Files, StringComparison.OrdinalIgnoreCase) &&
                GetUserAllowedBaseDirectory() == "/nonexistent-tether-home")
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { error = "Service Unavailable: no active user home directory" });
                return;
            }

            context.Items["TokenInfo"] = consumedToken;
            context.Items["DeviceFingerprint"] = consumedToken.DeviceFingerprint;

            await next();
        });

        // File transfer routes follow the same contract as the Windows service (/api/fs/*),
        // because the Android client speaks exactly one contract to both hosts.

        // 1. Directory listing. An empty path returns the browsable roots.
        _app.MapGet("/api/fs/list", (HttpContext ctx, string? path) =>
        {
            string baseDir = GetUserAllowedBaseDirectory();

            if (string.IsNullOrWhiteSpace(path))
            {
                return Results.Ok(new[]
                {
                    new { name = "Home", path = baseDir, isDirectory = true, size = 0L, lastModified = (DateTimeOffset?)null }
                });
            }

            if (!TryResolveClientPath(path, baseDir, out string targetDir) || !ValidateFsTarget(targetDir, baseDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!Directory.Exists(targetDir))
            {
                return Results.NotFound(new { error = "Directory not found." });
            }

            try
            {
                var visible = new List<FileSystemInfo>();
                foreach (var f in new DirectoryInfo(targetDir).EnumerateFileSystemInfos())
                {
                    if (f.Name.StartsWith('.')) continue;
                    try
                    {
                        // Hide symlinks that escape the allowed root.
                        if (!IsPathSafe(f.FullName, baseDir)) continue;
                        visible.Add(f);
                    }
                    catch { }
                }

                var entries = visible
                    .OrderByDescending(f => (f.Attributes & FileAttributes.Directory) != 0)
                    .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(f =>
                    {
                        bool isDir = (f.Attributes & FileAttributes.Directory) != 0;
                        return new
                        {
                            name = f.Name,
                            path = f.FullName,
                            isDirectory = isDir,
                            size = isDir ? 0L : ((FileInfo)f).Length,
                            lastModified = (DateTimeOffset)f.LastWriteTimeUtc
                        };
                    })
                    .ToList();

                return Results.Ok(entries);
            }
            catch (Exception ex)
            {
                _logger.Warning($"LinuxFileTransferServer: listing '{targetDir}' failed: {ex.Message}");
                return Results.Problem("Directory listing failed or access denied");
            }
        });

        // 2. File download.
        _app.MapGet("/api/fs/download", async (HttpContext ctx, string path) =>
        {
            if (string.IsNullOrWhiteSpace(path)) return Results.BadRequest(new { error = "Missing file path" });

            string baseDir = GetUserAllowedBaseDirectory();
            if (!TryResolveClientPath(path, baseDir, out string targetFile) || !ValidateFsTarget(targetFile, baseDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            if (!File.Exists(targetFile))
            {
                return Results.NotFound(new { error = "File not found or access restricted" });
            }

            // Keep the Linux daemon's download contract identical to Windows:
            // Android verifies both the exact byte count and this SHA-512 header before
            // it writes anything to the user-selected destination.
            FileStream? stream = null;
            try
            {
                var fileInfo = new FileInfo(targetFile);
                long length = fileInfo.Length;
                long ticks = fileInfo.LastWriteTimeUtc.Ticks;
                string? hashHex = null;
                if (_downloadHashCache.TryGetValue(targetFile, out var cached) &&
                    cached.length == length && cached.lastWriteTicks == ticks)
                {
                    hashHex = cached.hash;
                }
                else
                {
                    stream = new FileStream(targetFile, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                    byte[] digest = await SHA512.HashDataAsync(stream, ctx.RequestAborted);
                    hashHex = Convert.ToHexString(digest).ToLowerInvariant();
                    stream.Position = 0;
                    if (_downloadHashCache.Count > 256) _downloadHashCache.Clear();
                    _downloadHashCache[targetFile] = (hashHex, length, ticks);
                }

                if (stream == null)
                {
                    stream = new FileStream(targetFile, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                }

                ctx.Response.Headers["X-Tether-File-SHA512"] = hashHex;
                ctx.Response.ContentLength = stream.Length;
                var toStream = stream;
                stream = null;
                return Results.Stream(
                    toStream,
                    "application/octet-stream",
                    fileDownloadName: Path.GetFileName(targetFile),
                    enableRangeProcessing: true);
            }
            catch (OperationCanceledException)
            {
                stream?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                stream?.Dispose();
                _logger.Warning($"LinuxFileTransferServer: download failed for '{targetFile}': {ex.Message}");
                return Results.Problem("File download failed");
            }
        });

        // 3. Raw-body file upload (headers X-Tether-File-Name / X-Tether-File-SHA512).
        _app.MapPost("/api/fs/upload", async (HttpContext ctx, string? path) =>
        {
            string baseDir = GetUserAllowedBaseDirectory();
            string fileNameHeader = ctx.Request.Headers["X-Tether-File-Name"].ToString().Trim();
            string encodedFileName = ctx.Request.Headers["X-Tether-File-Name-UTF8"].ToString().Trim();
            if (!string.IsNullOrEmpty(encodedFileName))
            {
                try { fileNameHeader = Uri.UnescapeDataString(encodedFileName.Replace('+', ' ')); }
                catch { /* fall back to the ASCII-safe header */ }
            }
            string expectedHash = ctx.Request.Headers["X-Tether-File-SHA512"].ToString().Trim().ToLowerInvariant();

            if (string.IsNullOrEmpty(expectedHash) || expectedHash.Length != 128 || !expectedHash.All(Uri.IsHexDigit))
            {
                return Results.BadRequest(new { error = "Missing or malformed required header: X-Tether-File-SHA512" });
            }

            string safeName = Path.GetFileName(fileNameHeader.Replace('\\', '/'));
            if (string.IsNullOrEmpty(safeName) || safeName.Contains('\0') || safeName.StartsWith('.') || safeName.Length > 255)
            {
                return Results.BadRequest(new { error = "Invalid or prohibited file name" });
            }

            string rawPath = (path ?? "").Replace('\\', '/');
            string destPath;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                destPath = Path.Combine(baseDir, "Downloads", safeName);
            }
            else if (!TryResolveClientPath(rawPath, baseDir, out string resolved))
            {
                return Results.BadRequest(new { error = "Access denied: destination is outside the allowed directory" });
            }
            else
            {
                // The client may send a directory or a full file path.
                destPath = Directory.Exists(resolved) || rawPath.EndsWith('/')
                    ? Path.Combine(resolved, safeName)
                    : resolved;
            }

            string? destDir = Path.GetDirectoryName(destPath);
            if (string.IsNullOrEmpty(destDir))
            {
                return Results.BadRequest(new { error = "Invalid destination path" });
            }

            // Lexical containment before creating any directory, then canonical verification.
            // The deepest existing ancestor is checked first so a symlinked parent cannot
            // redirect the root daemon's directory creation outside the home.
            if (!IsLexicallyInside(destPath, baseDir) || !TryEnsureSafeDirectory(destDir, baseDir) ||
                !ValidateFsTarget(destPath, baseDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            // Match Windows' 4 GiB per-transfer ceiling and fail closed on
            // collisions; never silently replace an existing user file.
            if (File.Exists(destPath))
            {
                return Results.StatusCode(StatusCodes.Status409Conflict);
            }
            if (ctx.Request.ContentLength is > 4L * 1024L * 1024L * 1024L)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            if (!_uploadSlots.Wait(0))
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
            try
            {
                if (ctx.Request.ContentLength is long requestedLength)
                {
                    try
                    {
                        var drive = new DriveInfo(Path.GetPathRoot(destDir) ?? "/");
                        if (drive.AvailableFreeSpace < requestedLength + 64L * 1024L * 1024L)
                        {
                            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                        }
                    }
                    catch { }
                }

                string tempPath = Path.Combine(destDir, $".tether_upload_{Guid.NewGuid():N}.tmp");
                try
                {
                    using var hasher = SHA512.Create();
                await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    int read;
                    long totalBytes = 0;
                    while ((read = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
                    {
                        totalBytes += read;
                        if (totalBytes > 4L * 1024L * 1024L * 1024L)
                        {
                            try { File.Delete(tempPath); } catch { }
                            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                        }
                        hasher.TransformBlock(buffer, 0, read, null, 0);
                        await stream.WriteAsync(buffer.AsMemory(0, read), ctx.RequestAborted);
                    }
                    if (ctx.Request.ContentLength.HasValue && totalBytes != ctx.Request.ContentLength.Value)
                    {
                        try { File.Delete(tempPath); } catch { }
                        return Results.BadRequest(new { error = "Uploaded content length does not match Content-Length" });
                    }
                    hasher.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    await stream.FlushAsync(ctx.RequestAborted);
                }

                string actualHash = Convert.ToHexString(hasher.Hash!).ToLowerInvariant();
                if (!FixedTimeHexEquals(actualHash, expectedHash))
                {
                    _logger.Warning($"LinuxFileTransferServer: upload hash mismatch for '{safeName}'.");
                    try { File.Delete(tempPath); } catch { }
                    return Results.BadRequest(new { error = "Uploaded content does not match X-Tether-File-SHA512" });
                }

                if (OperatingSystem.IsLinux())
                {
                    try { File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
                }
                ApplyDesktopUserOwnership(tempPath, isDirectory: false);

                    // A concurrent local process may have created the destination
                    // after the preflight check. overwrite:false preserves its contents.
                    File.Move(tempPath, destPath, overwrite: false);
                    return Results.Ok(new { success = true, fileName = safeName, path = destPath });
                }
                catch (OperationCanceledException)
                {
                    try { File.Delete(tempPath); } catch { }
                    throw;
                }
                catch (IOException) when (File.Exists(destPath))
                {
                    try { File.Delete(tempPath); } catch { }
                    return Results.StatusCode(StatusCodes.Status409Conflict);
                }
                catch (Exception ex)
                {
                    try { File.Delete(tempPath); } catch { }
                    _logger.Warning($"LinuxFileTransferServer: upload failed: {ex.Message}");
                    return Results.Problem("Upload failed");
                }
            }
            finally
            {
                _uploadSlots.Release();
            }
        });

        // 4. Search.
        _app.MapGet("/api/fs/search", (HttpContext ctx, string? path, string? query, bool? recursive, int? maxResults) =>
        {
            if (string.IsNullOrWhiteSpace(query)) return Results.Ok(Array.Empty<object>());

            string baseDir = GetUserAllowedBaseDirectory();
            if (!TryResolveClientPath(string.IsNullOrWhiteSpace(path) ? baseDir : path, baseDir, out string searchRoot) ||
                !ValidateFsTarget(searchRoot, baseDir) || !Directory.Exists(searchRoot))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            int limit = Math.Clamp(maxResults ?? 200, 1, 2000);
            bool deep = recursive ?? true;
            var results = new List<object>();

            void Walk(string dir, int depth)
            {
                if (results.Count >= limit || depth > 32) return;
                try
                {
                    foreach (var f in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        if (results.Count >= limit) return;
                        if (f.Name.StartsWith('.')) continue;
                        if (!IsPathSafe(f.FullName, baseDir)) continue;
                        bool isDir = (f.Attributes & FileAttributes.Directory) != 0;
                        if (f.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            results.Add(new
                            {
                                name = f.Name,
                                path = f.FullName,
                                isDirectory = isDir,
                                size = isDir ? 0L : ((FileInfo)f).Length,
                                lastModified = (DateTimeOffset)f.LastWriteTimeUtc
                            });
                        }
                        if (isDir && deep) Walk(f.FullName, depth + 1);
                    }
                }
                catch { }
            }

            Walk(searchRoot, 0);
            return Results.Ok(results);
        });

        // 5. Create directory.
        _app.MapPost("/api/fs/mkdir", async (HttpContext ctx) =>
        {
            var (req, error) = await ReadJsonBodyAsync(ctx);
            if (error != null) return error;
            string parent = req!.Value.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            string name = req.Value.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (!IsValidEntryName(name)) return Results.BadRequest(new { error = "Invalid directory name" });

            string baseDir = GetUserAllowedBaseDirectory();
            if (!TryResolveClientPath(parent, baseDir, out string parentDir) ||
                !ValidateFsTarget(parentDir, baseDir) || !Directory.Exists(parentDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            string newDir = Path.Combine(parentDir, name);
            if (!IsLexicallyInside(newDir, baseDir) || !ValidateFsTarget(newDir, baseDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                Directory.CreateDirectory(newDir);
                ApplyDesktopUserOwnership(newDir, isDirectory: true);
                return Results.Ok(new { success = true, path = newDir });
            }
            catch (Exception ex) { _logger.Warning($"mkdir '{newDir}' failed: {ex.Message}"); return Results.Problem("Failed to create directory"); }
        });

        // 6. Rename (same directory).
        _app.MapPost("/api/fs/rename", async (HttpContext ctx) =>
        {
            var (req, error) = await ReadJsonBodyAsync(ctx);
            if (error != null) return error;
            string path = req!.Value.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            string newName = req.Value.TryGetProperty("newName", out var n) ? n.GetString() ?? "" : "";
            if (!IsValidEntryName(newName)) return Results.BadRequest(new { error = "Invalid new file name" });

            string baseDir = GetUserAllowedBaseDirectory();
            if (!TryResolveClientPath(path, baseDir, out string fullPath) ||
                !ValidateFsTarget(fullPath, baseDir) || (!File.Exists(fullPath) && !Directory.Exists(fullPath)))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            string? dir = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(dir)) return Results.BadRequest(new { error = "Invalid path" });
            string newPath = Path.Combine(dir, newName);
            if (!ValidateFsTarget(newPath, baseDir)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (File.Exists(newPath) || Directory.Exists(newPath))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            try
            {
                if (File.Exists(fullPath)) File.Move(fullPath, newPath, overwrite: false);
                else Directory.Move(fullPath, newPath);
                return Results.Ok(new { success = true, newPath });
            }
            catch (Exception ex) { _logger.Warning($"rename failed: {ex.Message}"); return Results.Problem("Rename failed"); }
        });

        // 7. Move.
        _app.MapPost("/api/fs/move", async (HttpContext ctx) =>
        {
            var (req, error) = await ReadJsonBodyAsync(ctx);
            if (error != null) return error;
            string source = req!.Value.TryGetProperty("sourcePath", out var s) ? s.GetString() ?? "" : "";
            string destination = req.Value.TryGetProperty("destinationPath", out var d) ? d.GetString() ?? "" : "";

            string baseDir = GetUserAllowedBaseDirectory();
            if (!TryResolveClientPath(source, baseDir, out string srcPath) || !ValidateFsTarget(srcPath, baseDir) ||
                (!File.Exists(srcPath) && !Directory.Exists(srcPath)) ||
                !TryResolveClientPath(destination, baseDir, out string dstPath) || !ValidateFsTarget(dstPath, baseDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            string finalDst = Directory.Exists(dstPath) ? Path.Combine(dstPath, Path.GetFileName(srcPath)) : dstPath;
            if (!IsLexicallyInside(finalDst, baseDir) || !ValidateFsTarget(finalDst, baseDir))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            if (File.Exists(finalDst) || Directory.Exists(finalDst))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            try
            {
                if (!TryEnsureSafeDirectory(Path.GetDirectoryName(finalDst)!, baseDir))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }
                if (File.Exists(srcPath)) File.Move(srcPath, finalDst, overwrite: false);
                else Directory.Move(srcPath, finalDst);
                return Results.Ok(new { success = true, destination = finalDst });
            }
            catch (Exception ex) { _logger.Warning($"move failed: {ex.Message}"); return Results.Problem("Move failed"); }
        });

        // 8. Delete (permanent, or to the XDG trash).
        _app.MapPost("/api/fs/delete", async (HttpContext ctx) =>
        {
            var (req, error) = await ReadJsonBodyAsync(ctx);
            if (error != null) return error;
            string path = req!.Value.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            bool permanent = req.Value.TryGetProperty("permanent", out var perm) && perm.ValueKind == JsonValueKind.True;

            string baseDir = GetUserAllowedBaseDirectory();
            if (!TryResolveClientPath(path, baseDir, out string fullPath) || !ValidateFsTarget(fullPath, baseDir) ||
                (!File.Exists(fullPath) && !Directory.Exists(fullPath)))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            if (string.Equals(fullPath.TrimEnd('/'), baseDir.TrimEnd('/'), StringComparison.Ordinal))
            {
                return Results.BadRequest(new { error = "Refusing to delete the home directory" });
            }

            try
            {
                if (permanent)
                {
                    if (File.Exists(fullPath)) File.Delete(fullPath);
                    else Directory.Delete(fullPath, recursive: true);
                }
                else
                {
                    TrashPath(fullPath, baseDir);
                }
                return Results.Ok(new { success = true });
            }
            catch (Exception ex) { _logger.Warning($"delete failed: {ex.Message}"); return Results.Problem("Delete failed"); }
        });

        // 9. Empty the XDG trash.
        _app.MapPost("/api/fs/recycle-bin/empty", (HttpContext ctx) =>
        {
            string baseDir = GetUserAllowedBaseDirectory();
            try
            {
                // Reject symlinked Trash path components so root can never delete outside the home.
                foreach (string[] relativeChain in new[]
                         {
                             new[] { ".local", "share", "Trash", "files" },
                             new[] { ".local", "share", "Trash", "info" }
                         })
                {
                    string chain = baseDir;
                    foreach (string segment in relativeChain)
                    {
                        chain = Path.Combine(chain, segment);
                        if (!File.Exists(chain) && !Directory.Exists(chain)) continue;
                        if (new FileInfo(chain).LinkTarget != null || new DirectoryInfo(chain).LinkTarget != null ||
                            (File.GetAttributes(chain) & FileAttributes.ReparsePoint) != 0)
                        {
                            return Results.StatusCode(StatusCodes.Status403Forbidden);
                        }
                    }
                }

                foreach (var sub in new[] { ".local/share/Trash/files", ".local/share/Trash/info" })
                {
                    string dir = Path.Combine(baseDir, sub);
                    if (!Directory.Exists(dir)) continue;
                    foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                    {
                        if (new FileInfo(entry).LinkTarget != null || new DirectoryInfo(entry).LinkTarget != null ||
                            (File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                        {
                            return Results.StatusCode(StatusCodes.Status403Forbidden);
                        }
                        if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                        else File.Delete(entry);
                    }
                }
                return Results.Ok(new { success = true });
            }
            catch (Exception ex) { _logger.Warning($"trash empty failed: {ex.Message}"); return Results.Problem("Failed to empty trash"); }
        });

        // 10. Application catalog (same shape as the Windows endpoint).
        _app.MapGet("/api/apps/catalog", (HttpContext ctx) =>
        {
            var apps = Tether.LinuxDaemon.Capabilities.LinuxApplicationManager.GetInstalledApps(_logger);
            return Results.Ok(apps);
        });

        // 11. Remote Desktop Stream (MJPEG multipart/x-mixed-replace)
        _app.MapGet("/api/desktop/stream", async (HttpContext ctx, int? fps, int? quality, long? windowId) =>
        {
            int targetFps = Math.Clamp(fps ?? 15, 1, 60);
            int targetQual = Math.Clamp(quality ?? 50, 10, 95);
            long targetWindow = windowId ?? 0L;

            try
            {
                await _desktopManager.StreamMjpegAsync(
                    targetFps,
                    targetQual,
                    targetWindow,
                    () =>
                    {
                        // RFC multipart boundary parameters omit the delimiter prefix; each part starts with --frame.
                        ctx.Response.StatusCode = StatusCodes.Status200OK;
                        ctx.Response.Headers["Content-Type"] = "multipart/x-mixed-replace; boundary=frame";
                        ctx.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
                        ctx.Response.Headers["Connection"] = "close";
                        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                        return Task.CompletedTask;
                    },
                    ctx.Response.Body,
                    ctx.RequestAborted);
                return Results.Empty;
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (Exception ex) when (!ctx.Response.HasStarted)
            {
                _logger.Warning($"LinuxFileTransferServer: MJPEG stream unavailable: {ex.Message}");
                ctx.Response.StatusCode = ex is PlatformNotSupportedException or FileNotFoundException
                    ? StatusCodes.Status501NotImplemented
                    : StatusCodes.Status503ServiceUnavailable;
                await ctx.Response.WriteAsJsonAsync(new { error = ex.Message }, ctx.RequestAborted);
                return Results.Empty;
            }
        });

        // 12. Persistent H.264 media response. This route passes through the same TLS 1.3,
        // token, device binding, replay-proof, trust-store, and INPUT-capability middleware.
        // It is deliberately separate from file transfer and keeps input on the existing
        // authenticated control channel.
        _app.MapGet("/api/desktop/video", async (HttpContext ctx, int? fps, int? bitrateKbps, long? windowId) =>
        {
            int requestedFps = fps ?? 60;
            if (requestedFps is not (30 or 60 or 90 or 120 or 144 or 165 or 240))
                return Results.BadRequest(new { error = "Unsupported FPS operating point. Use 30, 60, 90, 120, 144, 165, or 240." });

            var authorizedToken = ctx.Items["TokenInfo"] as LinuxTokenInfo;
            if (authorizedToken == null || string.IsNullOrWhiteSpace(authorizedToken.DeviceFingerprint))
                return Results.Unauthorized();

            using var mediaSessionCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            async Task MonitorMediaAuthorizationAsync()
            {
                try
                {
                    while (!mediaSessionCts.IsCancellationRequested)
                    {
                        if (!_tokenStore.TryGetToken(authorizedToken.Token, out var liveToken) ||
                            liveToken == null ||
                            liveToken.Expiry <= DateTimeOffset.UtcNow ||
                            !string.Equals(liveToken.DeviceFingerprint, authorizedToken.DeviceFingerprint, StringComparison.OrdinalIgnoreCase) ||
                            !TetherCapabilities.HasExactCapability(liveToken.Capabilities, TetherCapabilities.Input))
                        {
                            _logger.Warning("LinuxFileTransferServer: Terminating H.264 media session after token expiry or revocation.");
                            mediaSessionCts.Cancel();
                            return;
                        }

                        var trustedDevice = _trustStore?.FindByFingerprint(authorizedToken.DeviceFingerprint);
                        if (trustedDevice == null ||
                            !TetherCapabilities.HasExactCapability(trustedDevice.Capabilities, TetherCapabilities.Input))
                        {
                            _logger.Warning("LinuxFileTransferServer: Terminating H.264 media session after device trust/capability revocation.");
                            mediaSessionCts.Cancel();
                            return;
                        }

                        // The transfer token is device-bound; additionally require the originating
                        // authenticated Tether session to remain live for the entire media stream.
                        if (_sessionManager != null &&
                            !_sessionManager.GetAllSessions().Any(session =>
                                !session.HasPendingPairingCommit &&
                                session.Device != null &&
                                string.Equals(session.Device.Fingerprint, authorizedToken.DeviceFingerprint, StringComparison.OrdinalIgnoreCase)))
                        {
                            _logger.Warning("LinuxFileTransferServer: Terminating H.264 media session after the authenticated Tether session ended.");
                            mediaSessionCts.Cancel();
                            return;
                        }

                        await Task.Delay(TimeSpan.FromSeconds(1), mediaSessionCts.Token);
                    }
                }
                catch (OperationCanceledException) when (mediaSessionCts.IsCancellationRequested) { }
            }

            Task authorizationMonitor = MonitorMediaAuthorizationAsync();
            try
            {
                await _desktopManager.StreamVideoAsync(
                    requestedFps,
                    bitrateKbps ?? 12000,
                    windowId ?? 0L,
                    (videoWidth, videoHeight, backend) =>
                    {
                        ctx.Response.StatusCode = StatusCodes.Status200OK;
                        ctx.Response.ContentType = "video/h264";
                        ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                        ctx.Response.Headers["X-Tether-Video-Codec"] = "h264";
                        ctx.Response.Headers["X-Tether-Requested-Fps"] = requestedFps.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        ctx.Response.Headers["X-Tether-Capture-Backend"] = backend;
                        ctx.Response.Headers["X-Tether-Video-Width"] = Math.Max(0, videoWidth & ~1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        ctx.Response.Headers["X-Tether-Video-Height"] = Math.Max(0, videoHeight & ~1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                        return Task.CompletedTask;
                    },
                    ctx.Response.Body,
                    mediaSessionCts.Token);
                return Results.Empty;
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or FileNotFoundException)
            {
                _logger.Warning($"LinuxFileTransferServer: H.264 media unavailable: {ex.Message}");
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status501NotImplemented;
                    await ctx.Response.WriteAsJsonAsync(new { error = ex.Message }, ctx.RequestAborted);
                }
            }
            catch (Exception ex) when (!ctx.RequestAborted.IsCancellationRequested)
            {
                _logger.Warning($"LinuxFileTransferServer: H.264 media session failed: {ex.Message}");
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    await ctx.Response.WriteAsJsonAsync(new { error = ex.Message }, ctx.RequestAborted);
                }
            }
            finally
            {
                mediaSessionCts.Cancel();
                try { await authorizationMonitor; } catch { }
            }
            return Results.Empty;
        });

        // 13. Remote Desktop Screenshot Endpoint
        _app.MapGet("/api/desktop/screenshot", async (HttpContext ctx, long? windowId, int? quality) =>
        {
            int q = Math.Clamp(quality ?? 75, 10, 100);
            long targetWindow = windowId ?? 0L;

            byte[] bytes = await _desktopManager.CaptureScreenshotAsync(q, targetWindow, ctx.RequestAborted);
            if (bytes.Length > 0)
            {
                return Results.File(bytes, "image/jpeg");
            }
            return Results.Problem("Desktop capture unavailable: no accessible X11 display server or Wayland compositor stream.", statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        // 13. Active Windows List Endpoint
        _app.MapGet("/api/desktop/windows", (HttpContext ctx) =>
        {
            var windows = _desktopManager.GetDesktopWindows();
            return Results.Ok(windows);
        });

        await _app.StartAsync(cancellationToken);
        var serverAddresses = _app.Services
            .GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?
            .Addresses;
        if (serverAddresses != null)
        {
            foreach (string address in serverAddresses)
            {
                if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
                {
                    BoundPort = uri.Port;
                    break;
                }
            }
        }
        _logger.Info($"Linux File Transfer & Desktop Streaming HTTPS server active on port {(BoundPort > 0 ? BoundPort : _config.FileTransferPort)} (TLS 1.3).");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app != null)
        {
            await _app.StopAsync(cancellationToken);
            await _app.DisposeAsync();
            _app = null;
        }
    }

    public void Dispose()
    {
        try { _app?.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
        _app = null;
        _uploadSlots.Dispose();
    }

    public static bool VerifyClientProofSignature(string? phonePqcPublicKeyBase64, byte[] data, string signatureBase64)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(phonePqcPublicKeyBase64)) return false;
            byte[] publicKey = Convert.FromBase64String(phonePqcPublicKeyBase64);
            byte[] signature = Convert.FromBase64String(signatureBase64);
            return MlDsa87Signature.Verify(publicKey, data, signature);
        }
        catch
        {
            return false;
        }
    }


    private static string GetUserAllowedBaseDirectory()
    {
        var session = PlatformDetection.GetActiveSessionInfo();
        if (!string.IsNullOrEmpty(session.UserName) && session.UserName != "root")
        {
            string? home = PlatformDetection.GetUserHomeDirectory(session.UserName);
            if (!string.IsNullOrEmpty(home) && Directory.Exists(home)) return home;

            foreach (var candidate in new[] { $"/home/{session.UserName}", $"/var/home/{session.UserName}" })
            {
                if (Directory.Exists(candidate)) return candidate;
            }
        }

        // Fail closed rather than exposing root's home.
        return "/nonexistent-tether-home";
    }

    /// <summary>
    /// Normalises a client path (the Android client builds Windows-style separators) and
    /// confines it to the user's allowed root.
    /// </summary>
    private static bool TryResolveClientPath(string? rawPath, string baseDir, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(rawPath)) return false;

        string normalized = rawPath.Replace('\\', '/').Trim();
        if (normalized.Contains('\0')) return false;
        foreach (var seg in normalized.Split('/'))
        {
            if (seg == "..") return false;
        }

        string combined = Path.IsPathRooted(normalized) ? normalized : Path.Combine(baseDir, normalized);
        try { fullPath = Path.GetFullPath(combined); }
        catch { return false; }

        return IsLexicallyInside(fullPath, baseDir) && IsPathSafe(fullPath, baseDir);
    }

    /// <summary>
    /// Creates a directory only after the nearest existing ancestor is proven to resolve
    /// inside the allowed root. Prevents a symlinked parent from redirecting root's mkdir.
    /// </summary>
    private static bool TryEnsureSafeDirectory(string dir, string baseDir)
    {
        try
        {
            string? existing = dir;
            while (!string.IsNullOrEmpty(existing) && !Directory.Exists(existing))
            {
                existing = Path.GetDirectoryName(existing);
            }
            if (string.IsNullOrEmpty(existing) || !IsPathSafe(existing, baseDir)) return false;
            Directory.CreateDirectory(dir);
            return IsPathSafe(dir, baseDir);
        }
        catch { return false; }
    }

    private static bool IsLexicallyInside(string fullPath, string baseDir)
    {
        try
        {
            string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string target = Path.GetFullPath(fullPath);
            return string.Equals(target, root, StringComparison.Ordinal) ||
                   target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static bool IsValidEntryName(string name)
    {
        return !string.IsNullOrWhiteSpace(name) && name.Length <= 255 &&
               name != "." && name != ".." && !name.StartsWith('.') &&
               name.IndexOfAny(new[] { '/', '\\', '\0' }) < 0;
    }

    /// <summary>
    /// Centralized filesystem target policy: confined to the user's home, symlink-safe, and
    /// rejecting any hidden dotfile/dot-directory segment (both lexically and canonically).
    /// </summary>
    internal static bool ValidateFsTarget(string fullPath, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(baseDir)) return false;
        if (!IsPathSafe(fullPath, baseDir)) return false;
        try
        {
            string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string target = Path.GetFullPath(fullPath);
            if (target != root)
            {
                string rel = Path.GetRelativePath(root, target);
                if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return false;
                foreach (string seg in rel.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (seg.StartsWith('.')) return false;
                }
            }

            string? canonicalBase = ResolveCanonicalPath(root);
            string? canonicalTarget = ResolveCanonicalPath(target);
            if (string.IsNullOrEmpty(canonicalBase)) return false;
            if (!string.IsNullOrEmpty(canonicalTarget) && canonicalTarget != canonicalBase)
            {
                string relCanon = Path.GetRelativePath(canonicalBase, canonicalTarget);
                if (relCanon.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relCanon)) return false;
                foreach (string seg in relCanon.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (seg.StartsWith('.')) return false;
                }
            }
            return true;
        }
        catch { return false; }
    }

    private static async Task<(JsonElement? Body, IResult? Error)> ReadJsonBodyAsync(HttpContext ctx)
    {
        if (!ctx.Request.HasJsonContentType())
        {
            return (null, Results.BadRequest(new { error = "Expected application/json body" }));
        }

        try
        {
            using var buffered = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                if (buffered.Length + read > 64 * 1024)
                {
                    return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));
                }
                buffered.Write(buffer, 0, read);
            }
            buffered.Position = 0;
            using var doc = await JsonDocument.ParseAsync(buffered, cancellationToken: ctx.RequestAborted);
            return (doc.RootElement.Clone(), null);
        }
        catch
        {
            return (null, Results.BadRequest(new { error = "Invalid JSON payload" }));
        }
    }

    /// <summary>Moves a path into the user's XDG trash instead of deleting it.</summary>
    private static void TrashPath(string fullPath, string baseDir)
    {
        string trashRoot = Path.Combine(baseDir, ".local", "share", "Trash");
        string filesDir = Path.Combine(trashRoot, "files");
        string infoDir = Path.Combine(trashRoot, "info");
        var existedBefore = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            [Path.Combine(baseDir, ".local")] = Directory.Exists(Path.Combine(baseDir, ".local")),
            [Path.Combine(baseDir, ".local", "share")] = Directory.Exists(Path.Combine(baseDir, ".local", "share")),
            [trashRoot] = Directory.Exists(trashRoot),
            [filesDir] = Directory.Exists(filesDir),
            [infoDir] = Directory.Exists(infoDir)
        };
        if (!TryEnsureSafeDirectory(filesDir, baseDir) || !TryEnsureSafeDirectory(infoDir, baseDir))
        {
            throw new IOException("Trash directory is outside the allowed root.");
        }
        foreach (var kv in existedBefore)
        {
            if (!kv.Value && Directory.Exists(kv.Key))
                ApplyDesktopUserOwnership(kv.Key, isDirectory: true, setMode: true);
        }

        string name = Path.GetFileName(fullPath);
        string candidate = name;
        int suffix = 1;
        while (File.Exists(Path.Combine(filesDir, candidate)) || Directory.Exists(Path.Combine(filesDir, candidate)))
        {
            candidate = $"{name}.{suffix++}";
        }

        string trashPath = Path.Combine(filesDir, candidate);
        if (File.Exists(fullPath)) File.Move(fullPath, trashPath);
        else Directory.Move(fullPath, trashPath);

        try
        {
            string encoded = string.Join("/", fullPath.Split('/').Select(Uri.EscapeDataString));
            string infoFile = Path.Combine(infoDir, candidate + ".trashinfo");
            File.WriteAllText(
                infoFile,
                $"[Trash Info]\nPath={encoded}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n");
            ApplyDesktopUserOwnership(infoFile, isDirectory: false);
        }
        catch
        {
            // Do not leave a file in the trash without its restore metadata.
            try
            {
                if (Directory.Exists(trashPath)) Directory.Move(trashPath, fullPath);
                else File.Move(trashPath, fullPath);
            }
            catch { }
            throw;
        }
    }

    public static string? ResolveCanonicalPath(string path) => ResolveCanonicalPath(path, 0);

    private static string? ResolveCanonicalPath(string path, int symlinkDepth)
    {
        if (symlinkDepth > 40) return null;
        if (string.IsNullOrWhiteSpace(path)) return null;

        // Parent traversal is never needed for client paths. Reject it before normalization so
        // symlink/.. ordering cannot be erased by Path.GetFullPath.
        char[] separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        if (path.Split(separators, StringSplitOptions.RemoveEmptyEntries).Any(part => part == ".."))
            return null;

        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch { return null; }

        if (OperatingSystem.IsLinux())
        {
            // realpath(fullPath) fails for a not-yet-created upload target. Resolve the nearest
            // existing ancestor instead, then append the missing suffix. This is essential for
            // paths such as /allowed/link/new-file where link points outside /allowed.
            var suffix = new Stack<string>();
            string candidate = fullPath;
            while (!string.IsNullOrEmpty(candidate))
            {
                try
                {
                    IntPtr resolved = realpath(candidate, IntPtr.Zero);
                    if (resolved != IntPtr.Zero)
                    {
                        string? canonical;
                        try { canonical = Marshal.PtrToStringUTF8(resolved); }
                        finally { libc_free(resolved); }

                        if (string.IsNullOrEmpty(canonical)) return null;
                        return AppendMissingSegmentsSafely(canonical, suffix, symlinkDepth);
                    }
                }
                catch { }

                string? parent = Path.GetDirectoryName(candidate);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, candidate, StringComparison.Ordinal))
                    break;

                string leaf = Path.GetFileName(candidate);
                if (string.IsNullOrEmpty(leaf)) break;
                suffix.Push(leaf);
                candidate = parent;
            }
            return null;
        }

        // Cross-platform fallback: resolve the deepest existing file-system ancestor and
        // preserve the remaining suffix. This also handles a symlinked parent of a new file.
        try
        {
            var suffix = new Stack<string>();
            string candidate = fullPath;
            while (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                string? parent = Path.GetDirectoryName(candidate);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, candidate, StringComparison.Ordinal))
                    return null;
                string leaf = Path.GetFileName(candidate);
                if (string.IsNullOrEmpty(leaf)) return null;
                suffix.Push(leaf);
                candidate = parent;
            }

            FileSystemInfo existing = Directory.Exists(candidate)
                ? new DirectoryInfo(candidate)
                : new FileInfo(candidate);
            string canonical = existing.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? candidate;
            return AppendMissingSegmentsSafely(canonical, suffix, symlinkDepth);
        }
        catch
        {
            return null;
        }
    }


    private static string? AppendMissingSegmentsSafely(string canonicalBase, Stack<string> suffix, int symlinkDepth)
    {
        while (suffix.Count > 0)
        {
            string segment = suffix.Pop();
            if (string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                segment.Contains(Path.DirectorySeparatorChar) || segment.Contains(Path.AltDirectorySeparatorChar))
                return null;

            string next = Path.Combine(canonicalBase, segment);
            string? linkTarget = null;
            try
            {
                linkTarget = new FileInfo(next).LinkTarget ?? new DirectoryInfo(next).LinkTarget;
            }
            catch { }

            if (!string.IsNullOrEmpty(linkTarget))
            {
                // Resolve symlinks strictly and fail closed on dangling links.
                char[] separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
                if (linkTarget.Split(separators, StringSplitOptions.RemoveEmptyEntries).Any(part => part == ".."))
                    return null;

                string targetPath = Path.IsPathRooted(linkTarget)
                    ? linkTarget
                    : Path.Combine(canonicalBase, linkTarget);
                if (!File.Exists(targetPath) && !Directory.Exists(targetPath))
                    return null;
                string? resolvedTarget = ResolveCanonicalPath(targetPath, symlinkDepth + 1);
                if (string.IsNullOrEmpty(resolvedTarget)) return null;
                canonicalBase = resolvedTarget;
            }
            else
            {
                canonicalBase = next;
            }
        }

        try { return Path.GetFullPath(canonicalBase); }
        catch { return null; }
    }

    public static bool IsPathSafe(string fullPath, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(baseDir)) return false;
        StringComparison cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        string? canonicalBase = ResolveCanonicalPath(baseDir);
        if (string.IsNullOrEmpty(canonicalBase)) return false;
        string basePrefix = canonicalBase.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        string? canonicalTarget = ResolveCanonicalPath(fullPath);
        if (string.IsNullOrEmpty(canonicalTarget))
        {
            // Explicit fail-closed handling: if the path or any existing component cannot be
            // resolved, reject. Only a genuinely non-existent, symlink-free tail below a
            // canonical safe ancestor is accepted.
            try
            {
                string full = Path.GetFullPath(fullPath);
                if (full == canonicalBase) return true;
                if (!full.StartsWith(basePrefix, cmp)) return false;

                var missing = new Stack<string>();
                string? existing = full;
                while (!string.IsNullOrEmpty(existing) && !File.Exists(existing) && !Directory.Exists(existing))
                {
                    // A dangling symlink is not "missing": refuse it outright.
                    if (new FileInfo(existing).LinkTarget != null || new DirectoryInfo(existing).LinkTarget != null)
                        return false;
                    string? parent = Path.GetDirectoryName(existing);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, existing, StringComparison.Ordinal)) return false;
                    string leaf = Path.GetFileName(existing);
                    if (string.IsNullOrEmpty(leaf)) return false;
                    missing.Push(leaf);
                    existing = parent;
                }
                if (string.IsNullOrEmpty(existing)) return false;

                string? canonicalAncestor = ResolveCanonicalPath(existing);
                if (string.IsNullOrEmpty(canonicalAncestor)) return false;
                bool ancestorSafe = string.Equals(canonicalAncestor, canonicalBase, cmp) ||
                                    string.Equals(canonicalAncestor.TrimEnd('/') + "/", basePrefix, cmp);
                if (!ancestorSafe) return false;

                string resolved = canonicalAncestor;
                while (missing.Count > 0)
                {
                    string segment = missing.Pop();
                    if (string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                        segment.Contains('\0') || segment.Contains('/') || segment.Contains('\\'))
                        return false;
                    // Check any intermediate path that exists (including dangling symlink).
                    resolved = Path.Combine(resolved, segment);
                    if (!File.Exists(resolved) && !Directory.Exists(resolved) &&
                        (new FileInfo(resolved).LinkTarget != null || new DirectoryInfo(resolved).LinkTarget != null))
                        return false;
                }
                canonicalTarget = resolved;
            }
            catch { return false; }
        }

        // Disallow system directories
        string norm = canonicalTarget.Replace('\\', '/');
        if (norm.StartsWith("/etc") || norm.StartsWith("/proc") ||
            norm.StartsWith("/sys") || norm.StartsWith("/dev") ||
            norm.StartsWith("/root") || norm.StartsWith("/bin") ||
            norm.StartsWith("/sbin") || norm.StartsWith("/usr") ||
            norm.StartsWith("/boot") || norm.StartsWith("/run") ||
            norm.StartsWith("/var/run") || norm.StartsWith("/var/lib"))
        {
            return false;
        }

        string targetWithSep = canonicalTarget.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return targetWithSep.StartsWith(basePrefix, cmp) || string.Equals(canonicalTarget, canonicalBase, cmp);
    }
}
