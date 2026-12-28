namespace Chat.Core;

/// <summary>
/// Token bucket: every action takes one token and tokens come back at a steady rate, up to the capacity.
/// Short bursts pass, a constant flood does not. Not thread-safe: each connection has its own.
/// </summary>
public sealed class TokenBucket(int capacity, double tokensPerSecond, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private double _tokens = capacity;
    private long _lastRefill = (clock ?? TimeProvider.System).GetTimestamp();

    public bool TryTake()
    {
        long now = _clock.GetTimestamp();
        _tokens = Math.Min(capacity, _tokens + _clock.GetElapsedTime(_lastRefill, now).TotalSeconds * tokensPerSecond);
        _lastRefill = now;
        if (_tokens < 1)
        {
            return false;
        }

        _tokens--;
        return true;
    }
}
