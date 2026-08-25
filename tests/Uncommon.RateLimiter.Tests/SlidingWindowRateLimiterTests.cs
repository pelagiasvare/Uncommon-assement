namespace Uncommon.RateLimiter.Tests;

public class SlidingWindowRateLimiterTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_InvalidMaxRequests_ThrowsArgumentOutOfRangeException(int invalidMaxRequests)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SlidingWindowRateLimiter(invalidMaxRequests, TimeSpan.FromSeconds(10)));

        Assert.Equal("maxRequests", ex.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_InvalidWindow_ThrowsArgumentOutOfRangeException(long ticks)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SlidingWindowRateLimiter(5, TimeSpan.FromTicks(ticks)));

        Assert.Equal("window", ex.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Allow_NullOrWhiteSpaceKey_ThrowsArgumentException(string? invalidKey)
    {
        var limiter = new SlidingWindowRateLimiter(5, TimeSpan.FromMinutes(1));

        Assert.ThrowsAny<ArgumentException>(() => limiter.Allow(invalidKey!));
    }

    [Fact]
    public void Allow_WithinLimit_ReturnsTrue()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 3, window: TimeSpan.FromSeconds(10), timeProvider);

        Assert.True(limiter.Allow("client-1"));
        Assert.True(limiter.Allow("client-1"));
        Assert.True(limiter.Allow("client-1"));
    }

    [Fact]
    public void Allow_ExceedingLimit_ReturnsFalse()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 2, window: TimeSpan.FromSeconds(10), timeProvider);

        Assert.True(limiter.Allow("client-1"));
        Assert.True(limiter.Allow("client-1"));
        Assert.False(limiter.Allow("client-1"));
    }

    [Fact]
    public void Allow_AfterWindowExpires_AllowsNewRequests()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 2, window: TimeSpan.FromSeconds(10), timeProvider);

        Assert.True(limiter.Allow("client-1"));
        Assert.True(limiter.Allow("client-1"));
        Assert.False(limiter.Allow("client-1"));

        // Advance time past the entire window
        timeProvider.Advance(TimeSpan.FromSeconds(10));

        Assert.True(limiter.Allow("client-1"));
        Assert.True(limiter.Allow("client-1"));
        Assert.False(limiter.Allow("client-1"));
    }

    [Fact]
    public void Allow_SlidingWindowRollsGradually_AllowsRequestsAsOldTimestampsExpire()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 2, window: TimeSpan.FromSeconds(10), timeProvider);

        // t = 0s: Request 1
        Assert.True(limiter.Allow("client-1"));

        // t = 4s: Request 2
        timeProvider.Advance(TimeSpan.FromSeconds(4));
        Assert.True(limiter.Allow("client-1"));

        // t = 6s: Request 3 rejected (limit 2 reached: active timestamps at 0s, 4s)
        timeProvider.Advance(TimeSpan.FromSeconds(2));
        Assert.False(limiter.Allow("client-1"));

        // t = 10s: Request 1 at t=0s is now 10s old (cutoff = 10 - 10 = 0s, timestamp <= cutoff => expired)
        // Request 2 at t=4s is still active (6s old)
        timeProvider.Advance(TimeSpan.FromSeconds(4));
        Assert.True(limiter.Allow("client-1")); // Request 4 allowed (active timestamps now at 4s, 10s)

        // Request 5 rejected (4s and 10s fill the limit)
        Assert.False(limiter.Allow("client-1"));

        // t = 14s: Request 2 at t=4s is now 10s old (expired)
        timeProvider.Advance(TimeSpan.FromSeconds(4));
        Assert.True(limiter.Allow("client-1")); // Request 6 allowed (active timestamps now at 10s, 14s)
    }

    [Fact]
    public void Allow_MultipleClients_MaintainsIndependentLimits()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 2, window: TimeSpan.FromSeconds(10), timeProvider);

        Assert.True(limiter.Allow("client-A"));
        Assert.True(limiter.Allow("client-A"));
        Assert.False(limiter.Allow("client-A"));

        // Client B is unaffected by Client A
        Assert.True(limiter.Allow("client-B"));
        Assert.True(limiter.Allow("client-B"));
        Assert.False(limiter.Allow("client-B"));

        Assert.False(limiter.Allow("client-A"));
    }

    [Fact]
    public void Constructor_WithoutTimeProvider_UsesSystemTime()
    {
        var limiter = new SlidingWindowRateLimiter(maxRequests: 1, window: TimeSpan.FromSeconds(60));

        Assert.True(limiter.Allow("client-system-time"));
        Assert.False(limiter.Allow("client-system-time"));
    }

    [Fact]
    public async Task Allow_ConcurrentRequestsForSameClient_EnforcesExactLimit()
    {
        var timeProvider = new TestTimeProvider();
        const int maxRequests = 10;
        const int totalCallers = 100;
        var limiter = new SlidingWindowRateLimiter(maxRequests, TimeSpan.FromMinutes(1), timeProvider);

        using var startSignal = new ManualResetEventSlim(false);

        var tasks = Enumerable.Range(0, totalCallers).Select(_ => Task.Run(() =>
        {
            startSignal.Wait();
            return limiter.Allow("concurrent-client");
        })).ToArray();

        startSignal.Set();

        var results = await Task.WhenAll(tasks);

        int allowedCount = results.Count(r => r);
        int rejectedCount = results.Count(r => !r);

        Assert.Equal(maxRequests, allowedCount);
        Assert.Equal(totalCallers - maxRequests, rejectedCount);
    }

    [Fact]
    public async Task Allow_ConcurrentRequestsAcrossClients_EnforcesIndependentLimits()
    {
        var timeProvider = new TestTimeProvider();
        const int maxRequestsPerClient = 5;
        const int totalClients = 10;
        const int requestsPerClient = 20;
        var limiter = new SlidingWindowRateLimiter(maxRequestsPerClient, TimeSpan.FromMinutes(1), timeProvider);

        using var startSignal = new ManualResetEventSlim(false);

        var tasks = new List<Task<(string ClientKey, bool Allowed)>>();

        for (int c = 0; c < totalClients; c++)
        {
            string clientKey = $"client-{c}";
            for (int r = 0; r < requestsPerClient; r++)
            {
                tasks.Add(Task.Run(() =>
                {
                    startSignal.Wait();
                    bool allowed = limiter.Allow(clientKey);
                    return (clientKey, allowed);
                }));
            }
        }

        startSignal.Set();

        var results = await Task.WhenAll(tasks);

        foreach (var group in results.GroupBy(r => r.ClientKey))
        {
            Assert.Equal(maxRequestsPerClient, group.Count(r => r.Allowed));
            Assert.Equal(requestsPerClient - maxRequestsPerClient, group.Count(r => !r.Allowed));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RemoveInactiveClients_InvalidIdleTime_ThrowsArgumentOutOfRangeException(long ticks)
    {
        var limiter = new SlidingWindowRateLimiter(5, TimeSpan.FromMinutes(1));

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            limiter.RemoveInactiveClients(TimeSpan.FromTicks(ticks)));

        Assert.Equal("idleTime", ex.ParamName);
    }

    [Fact]
    public void RemoveInactiveClients_InactiveClient_RemovesBucket()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 2, window: TimeSpan.FromSeconds(10), timeProvider);

        limiter.Allow("client-1");

        // Advance time past idle threshold
        timeProvider.Advance(TimeSpan.FromMinutes(5));

        int removed = limiter.RemoveInactiveClients(TimeSpan.FromMinutes(2));
        Assert.Equal(1, removed);

        // Next cleanup finds 0 inactive clients
        int secondCleanup = limiter.RemoveInactiveClients(TimeSpan.FromMinutes(2));
        Assert.Equal(0, secondCleanup);
    }

    [Fact]
    public void RemoveInactiveClients_ActiveClient_RetainsBucket()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 2, window: TimeSpan.FromSeconds(10), timeProvider);

        limiter.Allow("client-1");

        // Advance time within the idle threshold
        timeProvider.Advance(TimeSpan.FromMinutes(1));

        int removed = limiter.RemoveInactiveClients(TimeSpan.FromMinutes(5));
        Assert.Equal(0, removed);
    }

    [Fact]
    public void RemoveInactiveClients_MultipleClients_RemovesOnlyInactiveOnes()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 5, window: TimeSpan.FromSeconds(10), timeProvider);

        // t = 0m: Requests for c1 and c2
        limiter.Allow("client-1");
        limiter.Allow("client-2");

        // t = 4m: Request for c3
        timeProvider.Advance(TimeSpan.FromMinutes(4));
        limiter.Allow("client-3");

        // t = 5m: Cleanup with 3-minute idle threshold
        // client-1 (5m idle) and client-2 (5m idle) are removed; client-3 (1m idle) is retained
        timeProvider.Advance(TimeSpan.FromMinutes(1));
        int removed = limiter.RemoveInactiveClients(TimeSpan.FromMinutes(3));

        Assert.Equal(2, removed);
    }

    [Fact]
    public void RemoveInactiveClients_DoesNotAffectRateLimitingBehavior()
    {
        var timeProvider = new TestTimeProvider();
        var limiter = new SlidingWindowRateLimiter(maxRequests: 2, window: TimeSpan.FromSeconds(10), timeProvider);

        // Use up quota
        Assert.True(limiter.Allow("client-1"));
        Assert.True(limiter.Allow("client-1"));
        Assert.False(limiter.Allow("client-1"));

        // Advance time and remove inactive client
        timeProvider.Advance(TimeSpan.FromMinutes(5));
        int removed = limiter.RemoveInactiveClients(TimeSpan.FromMinutes(1));
        Assert.Equal(1, removed);

        // Client makes requests again; should behave normally with full quota
        Assert.True(limiter.Allow("client-1"));
        Assert.True(limiter.Allow("client-1"));
        Assert.False(limiter.Allow("client-1"));
    }
}
