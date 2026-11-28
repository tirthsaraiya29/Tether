using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Tether.CommunicationService.FileTransfer;
using Tether.CommunicationService.Protocol;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_012_ReplayCapacityTests
{
    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [Fact]
    public void ReplayGuard_CapacityExhaustion_NeverRevivesAnAcceptedRequest()
    {
        var guard = new ReplayGuard(TimeSpan.FromMinutes(5));
        var now = DateTimeOffset.UtcNow;

        for (int i = 0; i < ReplayGuard.MaxTrackedRequests; i++)
        {
            Assert.True(guard.TryAccept($"req-{i}", 0, requireTimestamp: false, out _, now));
        }

        // Cache is full of unexpired entries: new requests must be refused, not evict live ones.
        Assert.False(guard.TryAccept("req-new", 0, requireTimestamp: false, out string reason, now));
        Assert.Contains("capacity", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ReplayGuard.MaxTrackedRequests, guard.TrackedCount);

        // The most important property: a previously accepted id stays rejected.
        Assert.False(guard.TryAccept("req-0", 0, requireTimestamp: false, out _, now));
        Assert.False(guard.TryAccept("req-1", 0, requireTimestamp: false, out _, now));
    }

    [Fact]
    public void ReplayGuard_ExpiredEntriesArePurgedAndCapacityRecovers()
    {
        var guard = new ReplayGuard(TimeSpan.FromSeconds(30));
        var now = DateTimeOffset.UtcNow;

        for (int i = 0; i < ReplayGuard.MaxTrackedRequests; i++)
        {
            Assert.True(guard.TryAccept($"req-{i}", 0, requireTimestamp: false, out _, now));
        }

        Assert.False(guard.TryAccept("req-new", 0, requireTimestamp: false, out _, now));
        Assert.True(guard.TryAccept("req-new", 0, requireTimestamp: false, out _, now.AddSeconds(61)));
        Assert.False(guard.TryAccept("req-new", 0, requireTimestamp: false, out _, now.AddSeconds(62)));
    }

    [Fact]
    public void ReplayGuard_RejectedDuplicateDoesNotExtendLifetime()
    {
        var guard = new ReplayGuard(TimeSpan.FromSeconds(30));
        var now = DateTimeOffset.UtcNow;
        Assert.True(guard.TryAccept("req-1", 0, requireTimestamp: false, out _, now));
        Assert.False(guard.TryAccept("req-1", 0, requireTimestamp: false, out _, now.AddSeconds(20)));
        // Original retention still applies; the request is fresh again afterwards.
        Assert.True(guard.TryAccept("req-1", 0, requireTimestamp: false, out _, now.AddSeconds(61)));
    }

    [Fact]
    public void ProofReplayCache_ConcurrentDuplicateIsRegisteredExactlyOnce()
    {
        var cache = new ProofReplayCache(64, TimeSpan.FromMinutes(5));
        var now = DateTimeOffset.UtcNow;
        int accepted = 0;

        Parallel.For(0, 32, i =>
        {
            if (cache.TryRegister("same-proof", now, out string _))
            {
                Interlocked.Increment(ref accepted);
            }
        });

        Assert.Equal(1, accepted);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void ProofReplayCache_FullOfUnexpiredEntriesFailsClosed_WithoutEviction()
    {
        var cache = new ProofReplayCache(8, TimeSpan.FromMinutes(5));
        var now = DateTimeOffset.UtcNow;

        for (int i = 0; i < 8; i++)
        {
            Assert.True(cache.TryRegister($"proof-{i}", now, out _));
        }

        Assert.False(cache.TryRegister("proof-new", now, out string reason));
        Assert.Contains("capacity", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(8, cache.Count);

        // Previously consumed proofs remain rejected: no eviction re-enabled them.
        Assert.False(cache.TryRegister("proof-0", now, out string replayReason));
        Assert.Contains("Replay", replayReason, StringComparison.OrdinalIgnoreCase);

        // Once expired, capacity is reclaimed safely.
        Assert.True(cache.TryRegister("proof-new", now.AddMinutes(6), out _));
    }

    [Fact]
    public void ProofReplayCache_ExpiredProofCanBeReusedOnlyAfterFreshnessWindow()
    {
        var cache = new ProofReplayCache(8, TimeSpan.FromSeconds(30));
        var now = DateTimeOffset.UtcNow;
        Assert.True(cache.TryRegister("proof-1", now, out _));
        Assert.False(cache.TryRegister("proof-1", now.AddSeconds(10), out _));
        Assert.True(cache.TryRegister("proof-1", now.AddSeconds(31), out _));
    }

    [Fact]
    public void ProofReplayCache_PerTokenQuotaBoundsASingleToken()
    {
        var cache = new ProofReplayCache(maxEntries: 100, ttl: TimeSpan.FromMinutes(5), maxEntriesPerToken: 3);
        var now = DateTimeOffset.UtcNow;

        for (int i = 0; i < 3; i++)
        {
            Assert.True(cache.TryRegister($"proof-{i}", now, out _, quotaKey: "token-a"));
        }

        Assert.False(cache.TryRegister("proof-over", now, out string reason, quotaKey: "token-a"));
        Assert.Contains("Per-token", reason, StringComparison.OrdinalIgnoreCase);

        // A different token still has its own quota.
        Assert.True(cache.TryRegister("proof-b", now, out _, quotaKey: "token-b"));

        // Expiry releases the quota safely.
        Assert.True(cache.TryRegister("proof-after-expiry", now.AddMinutes(6), out _, quotaKey: "token-a"));
    }

    [Fact]
    public void ProofReplayCache_EmptyKeyIsRejected()
    {
        var cache = new ProofReplayCache();
        Assert.False(cache.TryRegister("", DateTimeOffset.UtcNow, out _));
        Assert.Equal(0, cache.Count);
    }
}
