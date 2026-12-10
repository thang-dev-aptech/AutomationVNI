using System.Collections.Concurrent;
using Backend.Modules.PageMessage.ZaloOa.Application;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

/// <summary>Short lived recovery for a provider-rotated pair that could not be persisted immediately.</summary>
public sealed class ZaloOaRotationCache
{
    private const int MaxEntries = 512;
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(3);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public ZaloOaTokenPair? Find(ZaloOaTokenSnapshot row, DateTime now)
    {
        if (!_entries.TryGetValue(row.SocialChannelId, out var entry)) return null;
        if (entry.TokenRowId != row.TokenRowId || entry.Version != row.Version
            || entry.RetainUntil <= now || entry.Pair.ExpiresAt <= now)
        {
            _entries.TryRemove(new KeyValuePair<Guid, Entry>(row.SocialChannelId, entry));
            return null;
        }
        return entry.Pair;
    }

    public void Keep(ZaloOaTokenSnapshot row, ZaloOaTokenPair pair, DateTime now)
    {
        foreach (var item in _entries)
            if (item.Value.RetainUntil <= now || item.Value.Pair.ExpiresAt <= now)
                _entries.TryRemove(new KeyValuePair<Guid, Entry>(item.Key, item.Value));

        if (_entries.Count >= MaxEntries && !_entries.ContainsKey(row.SocialChannelId))
        {
            var oldest = _entries.OrderBy(item => item.Value.StoredAt).FirstOrDefault();
            if (!oldest.Equals(default(KeyValuePair<Guid, Entry>)))
                _entries.TryRemove(new KeyValuePair<Guid, Entry>(oldest.Key, oldest.Value));
        }

        _entries[row.SocialChannelId] = new Entry(row.TokenRowId, row.Version, pair, now,
            now.Add(Retention));
    }

    public void Remove(Guid channelId) => _entries.TryRemove(channelId, out _);

    private sealed record Entry(Guid TokenRowId, long Version, ZaloOaTokenPair Pair,
        DateTime StoredAt, DateTime RetainUntil);
}
