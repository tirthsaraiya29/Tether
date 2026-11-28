using System;
using System.Collections.Generic;
using System.Linq;

namespace Tether.CommunicationService.Protocol;

/// <summary>
/// Per-session request replay protection. Every accepted request id is remembered for the
/// freshness window; a duplicate id (including a concurrent duplicate) is rejected. Strict
/// mode additionally requires a request id and a fresh client timestamp.
/// </summary>
public sealed class ReplayGuard
{
    public const int MaxTrackedRequests = 2048;

    private readonly TimeSpan _window;
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public ReplayGuard(TimeSpan? window = null)
    {
        _window = window ?? TimeSpan.FromMinutes(5);
    }

    public TimeSpan Window => _window;

    public bool TryAccept(string? requestId, long timestampMs, bool requireTimestamp, out string reason, DateTimeOffset? nowUtc = null)
    {
        reason = "";
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
        {
            reason = "Missing or oversized requestId";
            return false;
        }

        // Restrict ids to the transport's canonical identifier alphabet. This prevents
        // ambiguous ids that differ only by case or Unicode normalization.
        foreach (char c in requestId)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            if (!ok)
            {
                reason = "Invalid requestId format";
                return false;
            }
        }

        if (requireTimestamp)
        {
            if (timestampMs <= 0)
            {
                reason = "Missing request timestamp";
                return false;
            }

            var clientTime = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
            if (Math.Abs((now - clientTime).TotalSeconds) > _window.TotalSeconds)
            {
                reason = "Request timestamp outside freshness window";
                return false;
            }
        }

        lock (_lock)
        {
            if (_seen.TryGetValue(requestId, out var expiry) && expiry > now)
            {
                reason = "Duplicate requestId";
                return false;
            }

            if (_seen.Count >= MaxTrackedRequests)
            {
                var stale = _seen.Where(kvp => kvp.Value <= now).Select(kvp => kvp.Key).ToList();
                foreach (var key in stale) _seen.Remove(key);

                if (_seen.Count >= MaxTrackedRequests)
                {
                    // Bound memory under flooding: drop the entries closest to expiry.
                    foreach (var key in _seen.OrderBy(kvp => kvp.Value).Take(_seen.Count / 2).Select(kvp => kvp.Key).ToList())
                    {
                        _seen.Remove(key);
                    }
                }
            }

            _seen[requestId] = now.Add(_window);
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock) _seen.Clear();
    }
}
