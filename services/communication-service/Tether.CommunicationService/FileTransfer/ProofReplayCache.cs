using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Tether.CommunicationService.FileTransfer;

/// <summary>
/// Bounded, atomic registry of successfully verified client proofs. Only a proof that has already
/// passed token validation and signature verification is ever registered, so unauthenticated
/// requests cannot allocate entries. Expired entries are purged; unexpired entries are never
/// evicted. A full cache fails closed, which can only deny requests, never re-enable a replay.
/// A per-token quota stops a single valid token from consuming the whole global budget.
/// </summary>
internal sealed class ProofReplayCache
{
    public const int MaxEntries = 4096;
    public const int MaxEntriesPerToken = 256;

    private sealed record Entry(DateTimeOffset Expiry, string QuotaKey);

    private readonly int _maxEntries;
    private readonly int _maxEntriesPerToken;
    private readonly TimeSpan _ttl;
    private readonly Dictionary<string, Entry> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _perQuota = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public ProofReplayCache(int maxEntries = MaxEntries, TimeSpan? ttl = null, int maxEntriesPerToken = MaxEntriesPerToken)
    {
        _maxEntries = maxEntries;
        _ttl = ttl ?? TimeSpan.FromMinutes(5);
        _maxEntriesPerToken = maxEntriesPerToken;
    }

    public int Count
    {
        get { lock (_lock) return _seen.Count; }
    }

    /// <summary>
    /// Registers a verified proof as consumed exactly once. Concurrent duplicates resolve through
    /// the lock, so at most one call for a given proof can succeed.
    /// </summary>
    public bool TryRegister(string proofKey, DateTimeOffset now, out string reason, string? quotaKey = null)
    {
        reason = "";
        if (string.IsNullOrEmpty(proofKey))
        {
            reason = "Empty request proof";
            return false;
        }

        // Store digests rather than raw token/proof material in long-lived process memory.
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(proofKey)));
        string quota = string.IsNullOrEmpty(quotaKey)
            ? ""
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(quotaKey)));

        lock (_lock)
        {
            PurgeExpiredLocked(now);

            if (_seen.TryGetValue(digest, out var existing) && existing.Expiry > now)
            {
                reason = "Replayed request proof";
                return false;
            }

            if (_seen.Count >= _maxEntries)
            {
                reason = "Replay cache capacity exhausted";
                return false;
            }

            if (quota.Length > 0)
            {
                _perQuota.TryGetValue(quota, out int quotaCount);
                if (quotaCount >= _maxEntriesPerToken)
                {
                    reason = "Per-token replay quota exhausted";
                    return false;
                }
            }

            _seen[digest] = new Entry(now.Add(_ttl), quota);
            if (quota.Length > 0)
            {
                _perQuota[quota] = _perQuota.TryGetValue(quota, out int current) ? current + 1 : 1;
            }
            return true;
        }
    }

    private void PurgeExpiredLocked(DateTimeOffset now)
    {
        if (_seen.Count == 0) return;

        List<string>? expired = null;
        foreach (var kvp in _seen)
        {
            if (kvp.Value.Expiry <= now)
            {
                (expired ??= new List<string>()).Add(kvp.Key);
            }
        }

        if (expired == null) return;

        foreach (var key in expired)
        {
            Entry entry = _seen[key];
            _seen.Remove(key);

            if (entry.QuotaKey.Length > 0 &&
                _perQuota.TryGetValue(entry.QuotaKey, out int count))
            {
                if (count <= 1) _perQuota.Remove(entry.QuotaKey);
                else _perQuota[entry.QuotaKey] = count - 1;
            }
        }
    }
}
