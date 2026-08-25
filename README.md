# Uncommon Rate Limiter & Notification Service

## Approach
This solution implements a thread-safe sliding-window rate limiter in C# .NET 10 using `System.TimeProvider` for deterministic, time-injected testing. Client request timestamps are maintained per key in sliding queues protected by concurrency locks to ensure exact quota enforcement under high load. An explicit `RemoveInactiveClients` method is provided to purge expired client buckets and prevent memory leaks.

## Key Tradeoffs
Using in-memory per-key timestamp queues delivers sub-millisecond evaluation speed and simplicity without external infrastructure dependencies, though memory scales with the number of active clients during peak traffic. Additionally, state is local to a single process instance and does not natively sync across distributed service nodes.

## Next Steps
With more time, I would abstract storage behind an `IRateLimiterStore` interface to support distributed Redis implementations (using Sorted Sets and Lua scripts) and add a Token Bucket implementation as an interchangeable strategy behind `IRateLimiter`.
