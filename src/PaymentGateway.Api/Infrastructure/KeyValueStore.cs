using System.Collections.Concurrent;

namespace PaymentGateway.Api.Infrastructure;

/// <summary>
/// A key-value store with the two atomic operations concurrent code needs: add-if-absent and compare-and-swap.
/// They map directly onto distributed stores (Redis <c>SET NX</c> / transactions, a SQL unique insert /
/// <c>UPDATE … WHERE</c>), so callers need no locks and work the same with an in-memory or shared implementation.
/// <para>
/// Intended Redis mapping, for a future implementation (values serialised, e.g. as JSON):
/// <list type="bullet">
/// <item><see cref="TryAdd"/>: <c>SET key value NX PX ttl</c></item>
/// <item><see cref="TryGet"/>: <c>GET key</c> (Redis expires keys itself)</item>
/// <item><see cref="TryUpdate"/>: Lua script, atomically: if <c>GET key</c> == expected then <c>SET key new KEEPTTL</c></item>
/// </list>
/// For the compare to work on serialised values, serialisation must be deterministic (same value, same bytes).
/// </para>
/// </summary>
public interface IKeyValueStore<TKey, TValue> where TKey : notnull
{
    /// <summary>Adds the value if the key is absent (or expired). Returns false if the key is already taken.</summary>
    /// <param name="timeToLive">How long the entry lives from now; null for no expiry.</param>
    bool TryAdd(TKey key, TValue value, TimeSpan? timeToLive = null);

    /// <summary>Gets the value if the key is present and not expired.</summary>
    bool TryGet(TKey key, out TValue value);

    /// <summary>
    /// Compare-and-swap: replaces the value only if it still equals <paramref name="expectedValue"/> and has not
    /// expired. The entry keeps its original expiry. Returns false if another writer got there first.
    /// </summary>
    bool TryUpdate(TKey key, TValue newValue, TValue expectedValue);
}

/// <summary>
/// In-memory <see cref="IKeyValueStore{TKey,TValue}"/> on a <see cref="ConcurrentDictionary{TKey,TValue}"/>:
/// lock-free reads, fine-grained locking on writes. Expired entries are invisible immediately and removed by a
/// periodic sweep. Like the payments repository, it is a stand-in for real storage: it is lost on restart and not
/// shared between instances.
/// </summary>
public sealed class InMemoryKeyValueStore<TKey, TValue> : IKeyValueStore<TKey, TValue>, IDisposable where TKey : notnull
{
    public static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    private sealed record Entry(TValue Value, DateTimeOffset? ExpiresAt);

    private readonly ConcurrentDictionary<TKey, Entry> _entries = new();
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _sweepTimer;

    public InMemoryKeyValueStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _sweepTimer = timeProvider.CreateTimer(_ => RemoveExpired(), null, SweepInterval, SweepInterval);
    }

    /// <summary>Number of stored entries, including expired ones not yet swept.</summary>
    public int Count => _entries.Count;

    public bool TryAdd(TKey key, TValue value, TimeSpan? timeToLive = null)
    {
        var entry = new Entry(value, timeToLive is null ? null : _timeProvider.GetUtcNow() + timeToLive.Value);
        while (true)
        {
            if (_entries.TryAdd(key, entry))
                return true;
            if (!_entries.TryGetValue(key, out var existing))
                continue; // removed in the meantime: try again
            if (!IsExpired(existing))
                return false;
            // Replace the expired entry, unless another writer replaced it first.
            if (_entries.TryUpdate(key, entry, existing))
                return true;
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        if (_entries.TryGetValue(key, out var entry) && !IsExpired(entry))
        {
            value = entry.Value;
            return true;
        }
        value = default!;
        return false;
    }

    public bool TryUpdate(TKey key, TValue newValue, TValue expectedValue)
    {
        return _entries.TryGetValue(key, out var existing)
               && !IsExpired(existing)
               && EqualityComparer<TValue>.Default.Equals(existing.Value, expectedValue)
               && _entries.TryUpdate(key, existing with { Value = newValue }, existing);
    }

    /// <summary>Removes expired entries. Runs every <see cref="SweepInterval"/>.</summary>
    public void RemoveExpired()
    {
        foreach (var pair in _entries)
        {
            if (IsExpired(pair.Value))
                _entries.TryRemove(pair); // removes only if the entry wasn't replaced meanwhile
        }
    }

    private bool IsExpired(Entry entry) => entry.ExpiresAt <= _timeProvider.GetUtcNow();

    public void Dispose() => _sweepTimer.Dispose();
}
