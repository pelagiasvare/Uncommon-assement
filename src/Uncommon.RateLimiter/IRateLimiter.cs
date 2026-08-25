namespace Uncommon.RateLimiter;

/// <summary>
/// Defines a rate limiter that checks if a request is allowed for a given client key.
/// </summary>
public interface IRateLimiter
{
    /// <summary>
    /// Checks whether a request for the specified client key is permitted.
    /// </summary>
    bool Allow(string key);
}
