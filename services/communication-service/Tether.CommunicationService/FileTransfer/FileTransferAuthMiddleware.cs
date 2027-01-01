using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Tether.CommunicationService.Capabilities;
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.CommunicationService.FileTransfer;

public class FileTransferAuthMiddleware
{
    private const int MaxProofLength = 8192;
    private const int MaxSpkiHeaderLength = 4096;
    private const int MaxTimestampLength = 32;
    private const int MaxSignedControlBodyBytes = 64 * 1024;
    private static readonly TimeSpan ProofFreshness = TimeSpan.FromMinutes(5);

    private readonly RequestDelegate _next;
    private readonly TokenStore _tokenStore;
    private readonly TrustStore? _trustStore;
    private readonly WindowsIdentity? _identity;
    private readonly string? _serverSpkiOverride;
    private readonly ITetherLogger? _logger;
    // Retain consumed proofs longer than the timestamp freshness window so a proof can never age
    // out of the replay cache while its timestamp is still acceptable.
    private readonly ProofReplayCache _proofCache = new(ProofReplayCache.MaxEntries, ProofFreshness + ProofFreshness + TimeSpan.FromMinutes(1));

    public FileTransferAuthMiddleware(
        RequestDelegate next,
        TokenStore tokenStore,
        TrustStore? trustStore = null,
        WindowsIdentity? identity = null,
        ITetherLogger? logger = null,
        string? serverSpkiBase64 = null)
    {
        _next = next;
        _tokenStore = tokenStore;
        _trustStore = trustStore;
        _identity = identity;
        _logger = logger;
        _serverSpkiOverride = serverSpkiBase64;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        _logger?.Info($"FileTransferAuthMiddleware: Incoming {context.Request.Method} request for {context.Request.Path} from {remoteIp}");

        string? normalizedPath = NormalizeRequestPath(context.Request.Path.Value);
        if (normalizedPath == null)
        {
            await DenyAsync(context, StatusCodes.Status400BadRequest, "Bad Request: malformed request path");
            return;
        }

        if (!context.Request.Headers.TryGetValue("Authorization", out var authValues))
        {
            await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Missing Authorization header");
            return;
        }

        var authHeader = authValues.ToString();
        if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Invalid Authorization scheme");
            return;
        }

        var token = authHeader.Substring("Bearer ".Length).Trim();
        if (!IsValidTokenFormat(token))
        {
            await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Empty or malformed Bearer token");
            return;
        }

        bool isLoopback = remoteIp != null && IPAddress.IsLoopback(remoteIp);

        if (isLoopback &&
            _tokenStore.ValidateToken(token, "LOCAL_UI") &&
            _tokenStore.TryGetTokenMetadata(token, out var localMeta) &&
            string.Equals(localMeta.DeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal))
        {
            if (normalizedPath.StartsWith("/api/fs") && !normalizedPath.StartsWith("/api/fs/remote"))
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Rejected privileged direct filesystem access via LOCAL_UI token from {remoteIp} for {context.Request.Path}");
                await DenyAsync(context, StatusCodes.Status403Forbidden, "Forbidden: Local UI tokens are not authorized for direct server filesystem endpoints");
                return;
            }

            string? localDenial = AuthorizeEndpointForLocalUi(normalizedPath);
            if (localDenial != null)
            {
                await DenyAsync(context, StatusCodes.Status403Forbidden, localDenial);
                return;
            }

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.Name, "TetherLocalUI"),
                new Claim("DeviceFingerprint", "LOCAL_UI")
            };

            var consoleUserSid = TokenStore.GetActiveConsoleUserSid();
            if (consoleUserSid != null)
            {
                claims.Add(new Claim(ClaimTypes.PrimarySid, consoleUserSid.Value));
            }

            var identity = new ClaimsIdentity(claims, "Bearer");
            context.User = new ClaimsPrincipal(identity);
            await _next(context);
            return;
        }

        if (context.Request.Headers.TryGetValue("X-Tether-Client-Proof", out var proofHeader) &&
            context.Request.Headers.TryGetValue("X-Tether-Client-Timestamp", out var tsHeader))
        {
            string proofBase64 = proofHeader.ToString().Trim();
            string tsStr = tsHeader.ToString().Trim();
            string clientWinSpki = context.Request.Headers.TryGetValue("X-Tether-Client-WinSpki", out var spkiH)
                ? spkiH.ToString().Trim()
                : "";

            // Bound all attacker-controlled authorization material before touching the token store
            // or the replay cache.
            if (proofBase64.Length == 0 || proofBase64.Length > MaxProofLength ||
                tsStr.Length == 0 || tsStr.Length > MaxTimestampLength ||
                clientWinSpki.Length > MaxSpkiHeaderLength)
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Oversized or empty proof material from {remoteIp}");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Malformed proof material");
                return;
            }

            // Canonical base64 only: reject whitespace/alternate encodings that would
            // otherwise let the same signature bytes bypass the replay cache.
            if (proofBase64.Any(char.IsWhiteSpace))
            {
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Non-canonical proof encoding");
                return;
            }
            byte[] proofBytes;
            try
            {
                proofBytes = Convert.FromBase64String(proofBase64);
            }
            catch (FormatException)
            {
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Non-canonical proof encoding");
                return;
            }
            if (proofBytes.Length == 0 || !string.Equals(Convert.ToBase64String(proofBytes), proofBase64, StringComparison.Ordinal))
            {
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Non-canonical proof encoding");
                return;
            }
            string canonicalProofBase64 = Convert.ToBase64String(proofBytes);
            string proofDigest = Convert.ToHexString(SHA256.HashData(proofBytes));

            DateTimeOffset clientTime;
            try
            {
                if (!long.TryParse(tsStr, out long tsMs) || tsMs <= 0)
                {
                    _logger?.Warning($"FileTransferAuthMiddleware: Malformed timestamp header '{tsStr}' from {remoteIp}");
                    await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Malformed request timestamp");
                    return;
                }
                clientTime = DateTimeOffset.FromUnixTimeMilliseconds(tsMs);
            }
            catch (ArgumentOutOfRangeException)
            {
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Malformed request timestamp");
                return;
            }

            var now = DateTimeOffset.UtcNow;
            var timeDelta = Math.Abs((now - clientTime).TotalMinutes);
            if (timeDelta > ProofFreshness.TotalMinutes)
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Client timestamp delta ({timeDelta:F1}m) exceeds {ProofFreshness.TotalMinutes} min limit from {remoteIp}");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Stale request timestamp");
                return;
            }

            string winSpki = _serverSpkiOverride ?? _identity?.GetPublicKeySpkiBase64() ?? "";
            if (string.IsNullOrEmpty(winSpki))
            {
                _logger?.Warning("FileTransferAuthMiddleware: Server SPKI is unavailable. Failing closed.");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Server identity unavailable");
                return;
            }

            if (string.IsNullOrEmpty(clientWinSpki) ||
                !string.Equals(clientWinSpki, winSpki, StringComparison.Ordinal))
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Missing or mismatched server SPKI binding from {remoteIp}");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Missing or mismatched server identity");
                return;
            }

            string rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
            if (rawTarget.Length == 0 || rawTarget.Length > 8192 ||
                !rawTarget.StartsWith("/", StringComparison.Ordinal) || rawTarget.Contains('#'))
            {
                await DenyAsync(context, StatusCodes.Status400BadRequest, "Bad Request: invalid raw request target");
                return;
            }

            string contentSha512 = context.Request.Headers.TryGetValue("X-Tether-Content-SHA512", out var contentDigestHeader)
                ? contentDigestHeader.ToString().Trim().ToLowerInvariant()
                : "";
            if (!IsSha512Hex(contentSha512))
            {
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Missing or malformed content digest");
                return;
            }

            if (HttpMethods.IsPost(context.Request.Method) &&
                string.Equals(normalizedPath, "/api/fs/upload", StringComparison.Ordinal))
            {
                // Upload bodies (up to multi-GB) are streamed directly to an exclusive temporary handle
                // by the /api/fs/upload endpoint, which computes SHA-512 over the streamed bytes and
                // rejects any mismatch against X-Tether-File-SHA512 before atomic commit.
                // Bind the signed X-Tether-Content-SHA512 to X-Tether-File-SHA512 here so the endpoint
                // enforces the exact client-signed file digest.
                string fileDigest = context.Request.Headers["X-Tether-File-SHA512"].ToString().Trim().ToLowerInvariant();
                if (!FixedTimeHexEquals(contentSha512, fileDigest))
                {
                    await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Request content digest mismatch");
                    return;
                }
            }
            else
            {
                string? actualContentSha512 = await ComputeBufferedContentSha512Async(context);
                if (actualContentSha512 == null || !FixedTimeHexEquals(contentSha512, actualContentSha512))
                {
                    await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Request content digest mismatch");
                    return;
                }
            }

            if (!_tokenStore.TryGetTokenMetadata(token, out var meta))
            {
                _logger?.Warning("FileTransferAuthMiddleware: Token not found in TokenStore");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Token validation failed or invalid device binding");
                return;
            }

            // Remote transfer tokens must be bound to one exact paired-device fingerprint.
            // Never fall back to trying every trusted phone when the token is unbound or stale:
            // that turns a bearer token issued for an unknown peer into a cross-device credential.
            string? targetFingerprint = meta.DeviceFingerprint;
            if (string.IsNullOrWhiteSpace(targetFingerprint) || _trustStore == null)
            {
                _logger?.Warning("FileTransferAuthMiddleware: Refusing an unbound transfer token or unavailable trust store.");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Transfer token is not bound to a trusted device");
                return;
            }

            var candidatePhones = _trustStore.All()
                .Where(p => string.Equals(p.Fingerprint, targetFingerprint, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToList();
            if (candidatePhones.Count != 1)
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Token fingerprint '{targetFingerprint}' does not resolve to exactly one trusted device.");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Transfer token device binding is invalid");
                return;
            }

            byte[] proofData = FileTransferRequestProof.Build(
                token, tsStr, winSpki, context.Request.Method, rawTarget, contentSha512);

            foreach (var pairedPhone in candidatePhones)
            {
                // Token validity, device binding and endpoint capability are cheap checks; do them
                // before the (more expensive) signature verification. None of them allocates
                // persistent replay state.
                if (!_tokenStore.ValidateToken(token, pairedPhone.Fingerprint))
                {
                    continue;
                }

                string? remoteDenial = AuthorizeEndpointForRemoteDevice(normalizedPath, meta.Capabilities, pairedPhone.Capabilities);
                if (remoteDenial != null)
                {
                    await DenyAsync(context, StatusCodes.Status403Forbidden, remoteDenial);
                    return;
                }

                bool proofValid;
                try { proofValid = VerifyPqcSignature(pairedPhone.PqcPublicKeyBase64, proofData, canonicalProofBase64); }
                finally { CryptographicOperations.ZeroMemory(proofData); }
                if (!proofValid)
                {
                    continue;
                }

                // Registration happens only after cryptographic verification succeeds. The cache
                // performs the duplicate check and insertion atomically, so concurrent identical
                // proofs cannot both proceed, and invalid signatures never consume capacity.
                string proofKey = $"{token}\n{tsStr}\n{proofDigest}";
                if (!_proofCache.TryRegister(proofKey, now, out string replayReason, quotaKey: token))
                {
                    _logger?.Warning($"FileTransferAuthMiddleware: {replayReason} from {remoteIp}");
                    await DenyAsync(context, StatusCodes.Status401Unauthorized, $"Unauthorized: {replayReason}");
                    return;
                }

                _logger?.Info($"FileTransferAuthMiddleware: Authorized client '{pairedPhone.DisplayName}' ({pairedPhone.Fingerprint}) for {context.Request.Path}");
                var identity = new ClaimsIdentity(new[] {
                    new Claim(ClaimTypes.Name, "TetherRemoteClient"),
                    new Claim("DeviceFingerprint", pairedPhone.Fingerprint)
                }, "Bearer");
                context.User = new ClaimsPrincipal(identity);
                await _next(context);
                return;
            }
        }
        else
        {
            _logger?.Warning($"FileTransferAuthMiddleware: Missing client proof headers from {remoteIp}");
        }

        _logger?.Warning($"FileTransferAuthMiddleware: Authorization failed for request {context.Request.Path} from {remoteIp}");
        await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Token validation failed or invalid device binding");
    }

    /// <summary>
    /// Maps every sensitive API route to the exact capability it requires. Unknown /api routes
    /// return null and are denied (fail closed). Non-API routes return an empty string.
    /// </summary>
    internal static string? RequiredCapabilityForPath(string normalizedPath)
    {
        if (!normalizedPath.StartsWith("/api/", StringComparison.Ordinal)) return "";

        if (normalizedPath == "/api/fs" || normalizedPath.StartsWith("/api/fs/", StringComparison.Ordinal))
            return "FILES";

        if (normalizedPath.StartsWith("/api/desktop/stream", StringComparison.Ordinal) ||
            normalizedPath.StartsWith("/api/desktop/screenshot", StringComparison.Ordinal))
            return "INPUT";

        if (normalizedPath.StartsWith("/api/desktop/windows", StringComparison.Ordinal))
            return "APP_MANAGEMENT";

        if (normalizedPath.StartsWith("/api/apps/catalog", StringComparison.Ordinal))
            return "APP_MANAGEMENT";

        return null;
    }

    private static string? AuthorizeEndpointForLocalUi(string normalizedPath)
    {
        string? required = RequiredCapabilityForPath(normalizedPath);
        return required == null ? "Forbidden: Unknown API endpoint" : null;
    }

    private static string? AuthorizeEndpointForRemoteDevice(
        string normalizedPath,
        IReadOnlySet<string> tokenCapabilities,
        IEnumerable<string> deviceCapabilities)
    {
        string? required = RequiredCapabilityForPath(normalizedPath);
        if (required == null)
        {
            return "Forbidden: Unknown API endpoint";
        }

        if (required.Length == 0)
        {
            return null;
        }

        if (!tokenCapabilities.Contains(required))
        {
            return $"Forbidden: Token lacks {required} capability";
        }

        if (!CapabilityManager.HasCapability(deviceCapabilities, required))
        {
            return $"Forbidden: Device lacks {required} capability";
        }

        return null;
    }


    private static bool IsSha512Hex(string value) =>
        value.Length == 128 && value.All(Uri.IsHexDigit);

    private static bool FixedTimeHexEquals(string left, string right)
    {
        if (!IsSha512Hex(left) || !IsSha512Hex(right)) return false;
        byte[] leftBytes = Encoding.ASCII.GetBytes(left.ToLowerInvariant());
        byte[] rightBytes = Encoding.ASCII.GetBytes(right.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static async Task<string?> ComputeBufferedContentSha512Async(HttpContext context)
    {
        if (context.Request.ContentLength > MaxSignedControlBodyBytes) return null;

        context.Request.EnableBuffering();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        byte[] buffer = new byte[8192];
        long total = 0;
        try
        {
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer.AsMemory(), context.RequestAborted)) > 0)
            {
                total += read;
                if (total > MaxSignedControlBodyBytes) return null;
                hash.AppendData(buffer.AsSpan(0, read));
            }
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        finally
        {
            if (context.Request.Body.CanSeek) context.Request.Body.Position = 0;
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static Task DenyAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsync(message);
    }

    internal static string? NormalizeRequestPath(string? rawPath)
    {
        if (string.IsNullOrEmpty(rawPath)) return null;
        if (rawPath.Contains('\\') || rawPath.Contains('\0')) return null;

        string decoded = rawPath;
        try
        {
            for (int i = 0; i < 3; i++)
            {
                string next = Uri.UnescapeDataString(decoded);
                if (next == decoded) break;
                decoded = next;
            }
        }
        catch (UriFormatException)
        {
            return null;
        }

        if (decoded.Contains('\\') || decoded.Contains('\0')) return null;

        string lower = decoded.ToLowerInvariant();
        if (!lower.StartsWith('/')) lower = "/" + lower;

        foreach (var segment in lower.Split('/'))
        {
            if (segment == "." || segment == "..") return null;
        }

        return lower;
    }

    private static bool IsValidTokenFormat(string token) =>
        !string.IsNullOrWhiteSpace(token) &&
        token.Length >= 32 && token.Length <= 128 &&
        token.All(Uri.IsHexDigit);

    internal static bool VerifyPqcSignature(string? publicKeyBase64, byte[] data, string signatureBase64)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(publicKeyBase64)) return false;
            byte[] publicKey = Convert.FromBase64String(publicKeyBase64);
            byte[] signature = Convert.FromBase64String(signatureBase64);
            return MlDsa87Signature.Verify(publicKey, data, signature);
        }
        catch
        {
            return false;
        }
    }
}
