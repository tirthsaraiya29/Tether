using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Tether.LinuxDaemon.Discovery;

public sealed class DiscoveryRateLimiter
{
    private const int MaxPerIpPerSec = 5;
    private const int MaxGlobalPerSec = 30;
    private const int MaxTrackedSources = 256;
    private static readonly long TicksPerSecond = Stopwatch.Frequency;

    private readonly ConcurrentDictionary<string, Queue<long>> _perIp = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<long> _global = new();
    private readonly object _lock = new();

    public bool CheckAllowed(string sourceIp)
    {
        lock (_lock)
        {
            long now = Stopwatch.GetTimestamp();

            while (_global.Count > 0 && now - _global.Peek() >= TicksPerSecond)
                _global.Dequeue();

            if (_global.Count >= MaxGlobalPerSec)
                return false;

            if (_perIp.Count >= MaxTrackedSources)
            {
                var stale = new List<string>();
                foreach (var kvp in _perIp)
                {
                    while (kvp.Value.Count > 0 && now - kvp.Value.Peek() >= TicksPerSecond)
                        kvp.Value.Dequeue();
                    if (kvp.Value.Count == 0)
                        stale.Add(kvp.Key);
                }
                foreach (var k in stale) _perIp.TryRemove(k, out _);

                if (_perIp.Count >= MaxTrackedSources)
                {
                    // Deterministically evict the oldest source(s), never an arbitrary subset.
                    foreach (var oldest in _perIp
                                 .OrderBy(kvp => kvp.Value.Count > 0 ? kvp.Value.Peek() : 0L)
                                 .Take(Math.Max(1, _perIp.Count / 2))
                                 .Select(kvp => kvp.Key)
                                 .ToList())
                    {
                        _perIp.TryRemove(oldest, out _);
                    }
                }
            }

            var q = _perIp.GetOrAdd(sourceIp, _ => new Queue<long>());
            while (q.Count > 0 && now - q.Peek() >= TicksPerSecond)
                q.Dequeue();

            if (q.Count >= MaxPerIpPerSec)
                return false;

            q.Enqueue(now);
            _global.Enqueue(now);
            return true;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _perIp.Clear();
            _global.Clear();
        }
    }
}
