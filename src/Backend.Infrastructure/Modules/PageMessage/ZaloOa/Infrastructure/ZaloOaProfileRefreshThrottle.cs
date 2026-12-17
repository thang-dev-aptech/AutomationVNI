using System.Collections.Concurrent;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaProfileRefreshThrottle(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _nextAllowed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);

    public bool TryAcquire(Guid channelId, string participantId, bool group)
    {
        var now = clock.GetUtcNow();
        var key = Key(channelId, participantId, group);
        if (_nextAllowed.TryGetValue(key, out var due) && due > now) return false;
        if (!_inFlight.TryAdd(key, 0)) return false;
        if (_nextAllowed.TryGetValue(key, out due) && due > now)
        {
            _inFlight.TryRemove(key, out _);
            return false;
        }
        return true;
    }

    public void Complete(Guid channelId, string participantId, bool group, bool succeeded)
    {
        var key = Key(channelId, participantId, group);
        _nextAllowed[key] = clock.GetUtcNow().Add(succeeded
            ? group ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(24)
            : TimeSpan.FromMinutes(5));
        _inFlight.TryRemove(key, out _);
        if (_nextAllowed.Count > 4096)
            foreach (var stale in _nextAllowed.Where(x => x.Value <= clock.GetUtcNow()).Select(x => x.Key).Take(512))
                _nextAllowed.TryRemove(stale, out _);
    }

    private static string Key(Guid channelId, string participantId, bool group)
        => $"{channelId:N}:{(group ? "g" : "u")}:{participantId}";
}
