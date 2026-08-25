using System.Collections.Concurrent;

namespace Uncommon.RateLimiter;

/// <summary>
/// In-memory, thread-safe rate limiter implementing a sliding-window algorithm per client key.
/// </summary>
public sealed class SlidingWindowRateLimiter : IRateLimiter
{
    private readonly int _maxRequests;
    private readonly TimeSpan _window;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, ClientBucket> _clients = new();

    public SlidingWindowRateLimiter(int maxRequests, TimeSpan window, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxRequests, 0, nameof(maxRequests));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero, nameof(window));

        _maxRequests = maxRequests;
        _window = window;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool Allow(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(key));

        DateTimeOffset now = _timeProvider.GetUtcNow();
        ClientBucket bucket = _clients.GetOrAdd(key, static _ => new ClientBucket());

        return bucket.Allow(now, _maxRequests, _window);
    }

    /// <summary>
    /// Removes client buckets that have had no request activity for longer than the specified idle time.
    /// </summary>
    /// <param name="idleTime">The maximum duration of inactivity before a client bucket is removed.</param>
    /// <returns>The number of inactive client buckets removed.</returns>
    public int RemoveInactiveClients(TimeSpan idleTime)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idleTime, TimeSpan.Zero, nameof(idleTime));

        DateTimeOffset now = _timeProvider.GetUtcNow();
        int removedCount = 0;

        foreach (var (key, bucket) in _clients)
        {
            if (bucket.TryRemoveIfInactive(now, idleTime, key, _clients))
            {
                removedCount++;
            }
        }

        return removedCount;
    }

    private sealed class ClientBucket
    {
        private readonly Lock _lock = new();
        private readonly Queue<DateTimeOffset> _timestamps = new();
        private DateTimeOffset _lastActivity;

        public bool Allow(DateTimeOffset now, int maxRequests, TimeSpan window)
        {
            lock (_lock)
            {
                _lastActivity = now;
                DateTimeOffset cutoff = now - window;

                // Evict timestamps at or older than the sliding window cutoff
                while (_timestamps.Count > 0 && _timestamps.Peek() <= cutoff)
                {
                    _timestamps.Dequeue();
                }

                if (_timestamps.Count < maxRequests)
                {
                    _timestamps.Enqueue(now);
                    return true;
                }

                return false;
            }
        }

        public bool TryRemoveIfInactive(DateTimeOffset now, TimeSpan idleTime, string key, ConcurrentDictionary<string, ClientBucket> clients)
        {
            lock (_lock)
            {
                if (now - _lastActivity > idleTime)
                {
                    return clients.TryRemove(KeyValuePair.Create(key, this));
                }

                return false;
            }
        }
    }
}
