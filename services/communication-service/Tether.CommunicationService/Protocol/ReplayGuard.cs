using System;
using System.Collections.Generic;
namespace Tether.CommunicationService.Protocol;
public sealed class ReplayGuard
{
    public const int MaxTrackedRequests = 2048;
    private static readonly TimeSpan RetentionPadding = TimeSpan.FromSeconds(30);
    private readonly TimeSpan _window;
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    public ReplayGuard(TimeSpan? window = null)
    {
        _window = window ?? TimeSpan.FromMinutes(5);
    }
    public TimeSpan Window => _window;
    public int TrackedCount
    {
        get { lock (_lock) return _seen.Count; }
    }
    public bool TryAccept(string? requestId, long timestampMs, bool requireTimestamp, out string reason, DateTimeOffset? nowUtc = null)
    {
        reason = "";
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
        {
            reason = "Missing or oversized requestId";
            return false;
        }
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
            DateTimeOffset clientTime;
            try
            {
                clientTime = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
            }
            catch (ArgumentOutOfRangeException)
            {
                reason = "Request timestamp is outside the supported range";
                return false;
            }
            if (Math.Abs((now - clientTime).TotalSeconds) > _window.TotalSeconds)
            {
                reason = "Request timestamp outside freshness window";
                return false;
            }
        }
        lock (_lock)
        {
            PurgeExpiredLocked(now);
            if (_seen.TryGetValue(requestId, out var expiry) && expiry > now)
            {
                reason = "Duplicate requestId";
                return false;
            }
            if (_seen.Count >= MaxTrackedRequests)
            {
                reason = "Replay cache capacity exhausted";
                return false;
            }
            _seen[requestId] = now.Add(_window).Add(RetentionPadding);
            return true;
        }
    }
    public void Clear()
    {
        lock (_lock) _seen.Clear();
    }
    private void PurgeExpiredLocked(DateTimeOffset now)
    {
        if (_seen.Count == 0) return;
        List<string>? expired = null;
        foreach (var kvp in _seen)
        {
            if (kvp.Value <= now)
            {
                (expired ??= new List<string>()).Add(kvp.Key);
            }
        }
        if (expired == null) return;
        foreach (var key in expired) _seen.Remove(key);
    }
}
