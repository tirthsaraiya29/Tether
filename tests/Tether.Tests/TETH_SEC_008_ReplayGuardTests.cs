using System;
using System.Threading.Tasks;
using Tether.CommunicationService.Protocol;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_008_ReplayGuardTests
{
    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [Fact]
    public void FreshRequest_IsAccepted()
    {
        var guard = new ReplayGuard();
        Assert.True(guard.TryAccept("req-1", NowMs(), requireTimestamp: true, out _));
    }

    [Fact]
    public void DuplicateRequest_IsRejected()
    {
        var guard = new ReplayGuard();
        long ts = NowMs();
        Assert.True(guard.TryAccept("req-1", ts, requireTimestamp: true, out _));
        Assert.False(guard.TryAccept("req-1", ts, requireTimestamp: true, out string reason));
        Assert.Contains("Duplicate", reason);
    }

    [Fact]
    public void MissingRequestId_IsRejected()
    {
        var guard = new ReplayGuard();
        Assert.False(guard.TryAccept("", NowMs(), requireTimestamp: true, out _));
        Assert.False(guard.TryAccept(null, NowMs(), requireTimestamp: true, out _));
    }

    [Fact]
    public void OversizedOrUnusualRequestId_IsRejected()
    {
        var guard = new ReplayGuard();
        Assert.False(guard.TryAccept(new string('a', 65), NowMs(), requireTimestamp: true, out _));
        Assert.False(guard.TryAccept("req with spaces", NowMs(), requireTimestamp: true, out _));
        Assert.False(guard.TryAccept("req\0null", NowMs(), requireTimestamp: true, out _));
    }

    [Fact]
    public void StaleTimestamp_IsRejected()
    {
        var guard = new ReplayGuard();
        long stale = DateTimeOffset.UtcNow.Subtract(TimeSpan.FromMinutes(10)).ToUnixTimeMilliseconds();
        Assert.False(guard.TryAccept("req-1", stale, requireTimestamp: true, out string reason));
        Assert.Contains("freshness", reason);
    }

    [Fact]
    public void MissingTimestamp_IsRejectedWhenRequired()
    {
        var guard = new ReplayGuard();
        Assert.False(guard.TryAccept("req-1", 0, requireTimestamp: true, out _));
    }

    [Fact]
    public void CrossSessionSameRequestId_BothAccepted()
    {
        var sessionA = new ReplayGuard();
        var sessionB = new ReplayGuard();
        long ts = NowMs();
        Assert.True(sessionA.TryAccept("req-1", ts, requireTimestamp: true, out _));
        Assert.True(sessionB.TryAccept("req-1", ts, requireTimestamp: true, out _));
    }

    [Fact]
    public void RequestIdExpiresAfterWindow()
    {
        var guard = new ReplayGuard(TimeSpan.FromSeconds(30));
        var now = DateTimeOffset.UtcNow;
        long ts = now.ToUnixTimeMilliseconds();
        Assert.True(guard.TryAccept("req-1", ts, requireTimestamp: false, out _, now));
        Assert.False(guard.TryAccept("req-1", ts, requireTimestamp: false, out _, now.AddSeconds(10)));
        // Retention deliberately outlives the freshness window to close the boundary replay gap.
        Assert.False(guard.TryAccept("req-1", ts, requireTimestamp: false, out _, now.AddSeconds(31)));
        Assert.True(guard.TryAccept("req-1", ts, requireTimestamp: false, out _, now.AddSeconds(61)));
    }

    [Fact]
    public void ConcurrentDuplicate_IsAcceptedExactlyOnce()
    {
        var guard = new ReplayGuard();
        long ts = NowMs();
        int accepted = 0;

        Parallel.For(0, 32, i =>
        {
            if (guard.TryAccept("req-1", ts, requireTimestamp: true, out _))
            {
                System.Threading.Interlocked.Increment(ref accepted);
            }
        });

        Assert.Equal(1, accepted);
    }

    [Fact]
    public void RequestIdCaseVariant_IsRejectedAsDuplicate()
    {
        var guard = new ReplayGuard();
        long ts = NowMs();
        Assert.True(guard.TryAccept("Request-ABC", ts, requireTimestamp: true, out _));
        Assert.False(guard.TryAccept("request-abc", ts, requireTimestamp: true, out string reason));
        Assert.Contains("Duplicate", reason);
    }

    [Fact]
    public void OutOfRangeTimestamp_IsRejectedWithoutThrowing()
    {
        var guard = new ReplayGuard();
        Assert.False(guard.TryAccept("req-range", long.MaxValue, requireTimestamp: true, out string reason));
        Assert.Contains("supported range", reason);
    }

    [Fact]
    public void LenientMode_AllowsMissingTimestampButStillDeduplicates()
    {
        var guard = new ReplayGuard();
        Assert.True(guard.TryAccept("req-1", 0, requireTimestamp: false, out _));
        Assert.False(guard.TryAccept("req-1", 0, requireTimestamp: false, out _));
    }
}
