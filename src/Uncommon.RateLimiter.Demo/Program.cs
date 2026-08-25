using System;
using System.Threading;
using Uncommon.RateLimiter;

Console.WriteLine("=================================================");
Console.WriteLine("   UNCOMMON RATE LIMITER - LIVE DEMO");
Console.WriteLine("=================================================");
Console.WriteLine("Limit: Max 3 requests per 5-second window\n");

var limiter = new SlidingWindowRateLimiter(maxRequests: 3, window: TimeSpan.FromSeconds(5));
string clientA = "Client-Alpha";

Console.WriteLine($"--- Bursting 5 rapid requests for '{clientA}' ---");
for (int i = 1; i <= 5; i++)
{
    bool allowed = limiter.Allow(clientA);
    Console.ForegroundColor = allowed ? ConsoleColor.Green : ConsoleColor.Red;
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Request #{i}: {(allowed ? "ALLOWED  [200 OK]" : "THROTTLED [429 Too Many Requests]")}");
    Console.ResetColor();
    Thread.Sleep(200);
}

Console.WriteLine("\n--- Testing Key Isolation ---");
string clientB = "Client-Beta";
bool allowedB = limiter.Allow(clientB);
Console.ForegroundColor = allowedB ? ConsoleColor.Green : ConsoleColor.Red;
Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Request for '{clientB}': {(allowedB ? "ALLOWED  [200 OK] (Independent Key)" : "THROTTLED")}");
Console.ResetColor();

Console.WriteLine("\n--- Waiting 5 seconds for window to reset ---");
Thread.Sleep(5000);

bool allowedAfterWait = limiter.Allow(clientA);
Console.ForegroundColor = allowedAfterWait ? ConsoleColor.Green : ConsoleColor.Red;
Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Request for '{clientA}' after wait: {(allowedAfterWait ? "ALLOWED  [200 OK] (Quota Cleared)" : "THROTTLED")}");
Console.ResetColor();
