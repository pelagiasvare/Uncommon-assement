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
}
