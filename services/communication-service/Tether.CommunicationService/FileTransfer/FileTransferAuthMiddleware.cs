using Microsoft.AspNetCore.Http;
using System;
using System.Collections.Generic;
<<<<<<< HEAD
using System.IO;
=======
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
<<<<<<< HEAD
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
=======
using System.Text;
using System.Threading.Tasks;
using Tether.CommunicationService.Capabilities;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Trust;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.FileTransfer;

public class FileTransferAuthMiddleware
{
<<<<<<< HEAD
=======
    private const int MaxProofLength = 2048;
    private const int MaxSpkiHeaderLength = 4096;
    private const int MaxTimestampLength = 32;
    private static readonly TimeSpan ProofFreshness = TimeSpan.FromMinutes(5);

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    private readonly RequestDelegate _next;
    private readonly TokenStore _tokenStore;
    private readonly TrustStore? _trustStore;
    private readonly WindowsIdentity? _identity;
<<<<<<< HEAD
    private readonly ITetherLogger? _logger;
=======
    private readonly string? _serverSpkiOverride;
    private readonly ITetherLogger? _logger;
    // Retain consumed proofs longer than the timestamp freshness window so a proof can never age
    // out of the replay cache while its timestamp is still acceptable.
    private readonly ProofReplayCache _proofCache = new(ProofReplayCache.MaxEntries, ProofFreshness + ProofFreshness);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

    public FileTransferAuthMiddleware(
        RequestDelegate next,
        TokenStore tokenStore,
        TrustStore? trustStore = null,
        WindowsIdentity? identity = null,
<<<<<<< HEAD
        ITetherLogger? logger = null)
=======
        ITetherLogger? logger = null,
        string? serverSpkiBase64 = null)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    {
        _next = next;
        _tokenStore = tokenStore;
        _trustStore = trustStore;
        _identity = identity;
        _logger = logger;
<<<<<<< HEAD
=======
        _serverSpkiOverride = serverSpkiBase64;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        _logger?.Info($"FileTransferAuthMiddleware: Incoming {context.Request.Method} request for {context.Request.Path} from {remoteIp}");

<<<<<<< HEAD
        if (!context.Request.Headers.TryGetValue("Authorization", out var authValues))
        {
            _logger?.Warning($"FileTransferAuthMiddleware: Missing Authorization header from {remoteIp}");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Unauthorized: Missing Authorization header");
=======
        string? normalizedPath = NormalizeRequestPath(context.Request.Path.Value);
        if (normalizedPath == null)
        {
            await DenyAsync(context, StatusCodes.Status400BadRequest, "Bad Request: malformed request path");
            return;
        }

        if (!context.Request.Headers.TryGetValue("Authorization", out var authValues))
        {
            await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Missing Authorization header");
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            return;
        }

        var authHeader = authValues.ToString();
        if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
<<<<<<< HEAD
            _logger?.Warning($"FileTransferAuthMiddleware: Invalid Authorization scheme from {remoteIp}");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Unauthorized: Invalid Authorization scheme");
=======
            await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Invalid Authorization scheme");
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            return;
        }

        var token = authHeader.Substring("Bearer ".Length).Trim();
<<<<<<< HEAD
        if (string.IsNullOrEmpty(token))
        {
            _logger?.Warning($"FileTransferAuthMiddleware: Empty Bearer token from {remoteIp}");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Unauthorized: Empty Bearer token");
            return;
        }

        bool isLoopback = remoteIp == null || IPAddress.IsLoopback(remoteIp);

        if (isLoopback)
        {
            if (_tokenStore.ValidateToken(token, "LOCAL_UI"))
            {
                var path = context.Request.Path.Value ?? "";
                if (path.StartsWith("/api/fs/download", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/api/fs/upload", StringComparison.OrdinalIgnoreCase))
                {
                    _logger?.Warning($"FileTransferAuthMiddleware: Rejected privileged direct filesystem access via LOCAL_UI token from {remoteIp} for {path}");
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsync("Forbidden: Local UI tokens are not authorized for direct file read/write endpoints");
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
        }

        var clientCert = context.Connection.ClientCertificate;
        if (clientCert == null)
        {
            try { clientCert = await context.Connection.GetClientCertificateAsync(); } catch { }
        }

        if (clientCert != null)
        {
            var now = DateTime.UtcNow;
            if (clientCert.NotBefore.ToUniversalTime() <= now && clientCert.NotAfter.ToUniversalTime() >= now)
            {
                string spkiBase64 = Convert.ToBase64String(ExportSpki(clientCert));
                string clientFingerprint = TrustStore.ComputeFingerprintOrNull(spkiBase64) ?? "";

                if (_trustStore == null || _trustStore.FindBySpkiBase64(spkiBase64) != null)
                {
                    if (_tokenStore.ValidateToken(token, clientFingerprint))
                    {
                        var identity = new ClaimsIdentity(new[] {
                            new Claim(ClaimTypes.Name, "TetherRemoteClient"),
                            new Claim("DeviceFingerprint", clientFingerprint)
                        }, "Bearer");
                        context.User = new ClaimsPrincipal(identity);
                        await _next(context);
                        return;
                    }
                }
            }
=======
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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        }

        if (context.Request.Headers.TryGetValue("X-Tether-Client-Proof", out var proofHeader) &&
            context.Request.Headers.TryGetValue("X-Tether-Client-Timestamp", out var tsHeader))
        {
            string proofBase64 = proofHeader.ToString().Trim();
            string tsStr = tsHeader.ToString().Trim();
            string clientWinSpki = context.Request.Headers.TryGetValue("X-Tether-Client-WinSpki", out var spkiH)
                ? spkiH.ToString().Trim()
                : "";

<<<<<<< HEAD
            if (long.TryParse(tsStr, out long tsMs))
            {
                var clientTime = DateTimeOffset.FromUnixTimeMilliseconds(tsMs);
                var timeDelta = Math.Abs((DateTimeOffset.UtcNow - clientTime).TotalMinutes);

                if (timeDelta <= 5)
                {
                    if (_tokenStore.TryGetTokenMetadata(token, out var meta))
                    {
                        string? targetFingerprint = meta.DeviceFingerprint;
                        var allPaired = _trustStore?.All() ?? Array.Empty<TrustedPhone>();
                        var candidatePhones = !string.IsNullOrEmpty(targetFingerprint)
                            ? allPaired.Where(p => string.Equals(p.Fingerprint, targetFingerprint, StringComparison.OrdinalIgnoreCase) ||
                                                   string.Equals(p.DeviceId, targetFingerprint, StringComparison.OrdinalIgnoreCase)).ToList()
                            : allPaired.ToList();

                        foreach (var pairedPhone in candidatePhones)
                        {
                            string winSpki = _identity?.GetPublicKeySpkiBase64() ?? "";
                            var proofCandidates = new List<string> { $"{token}:{tsStr}:{winSpki}" };
                            if (!string.IsNullOrEmpty(clientWinSpki) && !string.Equals(clientWinSpki, winSpki, StringComparison.Ordinal))
                            {
                                proofCandidates.Add($"{token}:{tsStr}:{clientWinSpki}");
                            }
                            proofCandidates.Add($"{token}:{tsStr}:");

                            bool validProof = false;
                            foreach (var pData in proofCandidates.Distinct())
                            {
                                if (VerifyEcdsaSignature(pairedPhone.PublicKeySpkiBase64, Encoding.UTF8.GetBytes(pData), proofBase64))
                                {
                                    validProof = true;
                                    break;
                                }
                            }

                            if (validProof)
                            {
                                if (_tokenStore.ValidateToken(token, pairedPhone.Fingerprint) || _tokenStore.ValidateToken(token))
                                {
                                    _logger?.Info($"FileTransferAuthMiddleware: Authorized client '{pairedPhone.DisplayName}' ({pairedPhone.Fingerprint}) for {context.Request.Path}");
                                    var identity = new ClaimsIdentity(new[] {
                                        new Claim(ClaimTypes.Name, "TetherRemoteClient"),
                                        new Claim("DeviceFingerprint", pairedPhone.Fingerprint)
                                    }, "Bearer");
                                    context.User = new ClaimsPrincipal(identity);
                                    await _next(context);
                                    return;
                                }
                                else
                                {
                                    _logger?.Warning($"FileTransferAuthMiddleware: Token validation failed for client '{pairedPhone.DisplayName}' ({pairedPhone.Fingerprint})");
                                }
                            }
                            else
                            {
                                _logger?.Warning($"FileTransferAuthMiddleware: Signature verification failed for client candidate '{pairedPhone.DisplayName}' ({pairedPhone.Fingerprint})");
                            }
                        }
                    }
                    else
                    {
                        _logger?.Warning($"FileTransferAuthMiddleware: Token not found in TokenStore: '{token}'");
                    }
                }
                else
                {
                    _logger?.Warning($"FileTransferAuthMiddleware: Client timestamp delta ({timeDelta:F1}m) exceeds 5 min limit from {remoteIp}");
                }
            }
            else
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Malformed timestamp header '{tsStr}' from {remoteIp}");
=======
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

            if (!string.IsNullOrEmpty(clientWinSpki) &&
                !string.Equals(clientWinSpki, winSpki, StringComparison.Ordinal))
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Client asserted server SPKI does not match this service from {remoteIp}");
                await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Server identity mismatch");
                return;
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

            byte[] proofData = Encoding.UTF8.GetBytes($"{token}:{tsStr}:{winSpki}");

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

                if (!VerifyEcdsaSignature(pairedPhone.PublicKeySpkiBase64, proofData, proofBase64))
                {
                    continue;
                }

                // Registration happens only after cryptographic verification succeeds. The cache
                // performs the duplicate check and insertion atomically, so concurrent identical
                // proofs cannot both proceed, and invalid signatures never consume capacity.
                string proofKey = $"{token}\n{tsStr}\n{proofBase64}";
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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            }
        }
        else
        {
            _logger?.Warning($"FileTransferAuthMiddleware: Missing client proof headers from {remoteIp}");
        }

        _logger?.Warning($"FileTransferAuthMiddleware: Authorization failed for request {context.Request.Path} from {remoteIp}");
<<<<<<< HEAD
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsync("Unauthorized: Token validation failed or invalid device binding");
    }

=======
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

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    public static bool VerifyEcdsaSignature(string spkiBase64, byte[] data, string signatureBase64)
    {
        try
        {
<<<<<<< HEAD
            byte[] spkiDer = Convert.FromBase64String(spkiBase64);
            byte[] signature = Convert.FromBase64String(signatureBase64);
=======
            byte[] signature = Convert.FromBase64String(signatureBase64);
            return VerifyEcdsaSignature(spkiBase64, data, signature);
        }
        catch
        {
            return false;
        }
    }

    internal static bool VerifyEcdsaSignature(string spkiBase64, byte[] data, byte[] signature)
    {
        try
        {
            byte[] spkiDer = Convert.FromBase64String(spkiBase64);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spkiDer, out _);

            if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            {
                return true;
            }

<<<<<<< HEAD
            if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256))
            {
                return true;
            }

            return false;
=======
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        }
        catch
        {
            return false;
        }
    }
<<<<<<< HEAD

    private static byte[] ExportSpki(X509Certificate2 cert)
    {
        using var ec = cert.GetECDsaPublicKey();
        if (ec != null) return ec.ExportSubjectPublicKeyInfo();

        using var rsa = cert.GetRSAPublicKey();
        if (rsa != null) return rsa.ExportSubjectPublicKeyInfo();

        return Array.Empty<byte>();
    }
}
=======
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
