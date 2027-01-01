using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;

namespace Tether.Shared.Security;

public sealed class SlidingWindowIpRateLimiter
{
    private readonly int _maxPerIp;
    private readonly int _maxLoopback;
    private readonly int _maxTrackedIps;
    private readonly long _windowTicks;
    private readonly ConcurrentDictionary<string, Queue<long>> _buckets = new(StringComparer.Ordinal);

    public SlidingWindowIpRateLimiter(
        int maxPerIp = 120,
        int maxLoopback = 600,
        int maxTrackedIps = 512,
        TimeSpan? window = null)
    {
        _maxPerIp = maxPerIp;
        _maxLoopback = maxLoopback;
        _maxTrackedIps = maxTrackedIps;
        _windowTicks = (window ?? TimeSpan.FromMinutes(1)).Ticks;
    }

    public bool IsAllowed(IPAddress? remoteIp, long nowTicks = 0)
    {
        if (remoteIp == null) return false;
        if (remoteIp.IsIPv4MappedToIPv6) remoteIp = remoteIp.MapToIPv4();
        if (nowTicks <= 0) nowTicks = DateTimeOffset.UtcNow.Ticks;

        bool isLoopback = IPAddress.IsLoopback(remoteIp);
        int limit = isLoopback ? _maxLoopback : _maxPerIp;
        string key = remoteIp.ToString();

        if (!_buckets.TryGetValue(key, out var queue))
        {
            if (_buckets.Count >= _maxTrackedIps)
            {
                PruneExpired(nowTicks);
                if (_buckets.Count >= _maxTrackedIps && !isLoopback)
                {
                    return false;
                }
            }
            queue = _buckets.GetOrAdd(key, _ => new Queue<long>());
        }

        long cutoff = nowTicks - _windowTicks;
        lock (queue)
        {
            while (queue.Count > 0 && queue.Peek() < cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= limit)
            {
                return false;
            }

            queue.Enqueue(nowTicks);
            return true;
        }
    }

    private void PruneExpired(long nowTicks)
    {
        long cutoff = nowTicks - _windowTicks;
        foreach (var kvp in _buckets)
        {
            bool empty;
            lock (kvp.Value)
            {
                while (kvp.Value.Count > 0 && kvp.Value.Peek() < cutoff)
                {
                    kvp.Value.Dequeue();
                }
                empty = kvp.Value.Count == 0;
            }
            if (empty)
            {
                _buckets.TryRemove(kvp.Key, out _);
            }
        }
    }
}
