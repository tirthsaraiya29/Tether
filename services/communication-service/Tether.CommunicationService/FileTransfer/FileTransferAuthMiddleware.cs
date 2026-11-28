using Microsoft.AspNetCore.Http;
using System;
using System.Collections.Concurrent;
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

namespace Tether.CommunicationService.FileTransfer;

public class FileTransferAuthMiddleware
{
    private const int MaxProofReplayEntries = 4096;
    private static readonly TimeSpan ProofFreshness = TimeSpan.FromMinutes(5);

    private readonly RequestDelegate _next;
    private readonly TokenStore _tokenStore;
    private readonly TrustStore? _trustStore;
    private readonly WindowsIdentity? _identity;
    private readonly string? _serverSpkiOverride;
    private readonly ITetherLogger? _logger;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenProofs = new(StringComparer.Ordinal);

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

            if (long.TryParse(tsStr, out long tsMs))
            {
                var clientTime = DateTimeOffset.FromUnixTimeMilliseconds(tsMs);
                var timeDelta = Math.Abs((DateTimeOffset.UtcNow - clientTime).TotalMinutes);

                if (timeDelta <= ProofFreshness.TotalMinutes)
                {
                    string winSpki = _serverSpkiOverride ?? _identity?.GetPublicKeySpkiBase64() ?? "";
                    if (string.IsNullOrEmpty(winSpki) || string.IsNullOrEmpty(proofBase64))
                    {
                        _logger?.Warning("FileTransferAuthMiddleware: Server SPKI or client proof is unavailable. Failing closed.");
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

                    string proofKey = $"{token}\n{tsStr}\n{proofBase64}";
                    if (!TryAcceptProofOnce(proofKey))
                    {
                        _logger?.Warning($"FileTransferAuthMiddleware: Replayed client proof rejected from {remoteIp}");
                        await DenyAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized: Replayed request proof");
                        return;
                    }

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
                            byte[] proofData = Encoding.UTF8.GetBytes($"{token}:{tsStr}:{winSpki}");
                            if (!VerifyEcdsaSignature(pairedPhone.PublicKeySpkiBase64, proofData, proofBase64))
                            {
                                continue;
                            }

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
                        _logger?.Warning($"FileTransferAuthMiddleware: Token not found in TokenStore");
                    }
                }
                else
                {
                    _logger?.Warning($"FileTransferAuthMiddleware: Client timestamp delta ({timeDelta:F1}m) exceeds {ProofFreshness.TotalMinutes} min limit from {remoteIp}");
                }
            }
            else
            {
                _logger?.Warning($"FileTransferAuthMiddleware: Malformed timestamp header '{tsStr}' from {remoteIp}");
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

    private static Task DenyAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsync(message);
    }

    private bool TryAcceptProofOnce(string proofKey)
    {
        var now = DateTimeOffset.UtcNow;
        if (_seenProofs.Count >= MaxProofReplayEntries)
        {
            foreach (var kvp in _seenProofs)
            {
                if (kvp.Value <= now) _seenProofs.TryRemove(kvp.Key, out _);
            }
        }

        return _seenProofs.TryAdd(proofKey, now.Add(ProofFreshness));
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

    public static bool VerifyEcdsaSignature(string spkiBase64, byte[] data, string signatureBase64)
    {
        try
        {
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

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spkiDer, out _);

            if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            {
                return true;
            }

            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }
}
