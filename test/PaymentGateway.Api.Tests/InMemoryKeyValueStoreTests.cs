using Microsoft.Extensions.Time.Testing;

using PaymentGateway.Api.Infrastructure;

namespace PaymentGateway.Api.Tests;

public class InMemoryKeyValueStoreTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryKeyValueStore<string, int> _store;

    public InMemoryKeyValueStoreTests()
    {
        _store = new InMemoryKeyValueStore<string, int>(_time);
    }

    public void Dispose() => _store.Dispose();

    // ---- Add / get ----------------------------------------------------------------------------

    [Fact]
    public void TryAdd_AbsentKey_StoresValue()
    {
        Assert.True(_store.TryAdd("a", 1));

        Assert.True(_store.TryGet("a", out var value));
        Assert.Equal(1, value);
    }

    [Fact]
    public void TryAdd_ExistingKey_FailsAndKeepsOriginal()
    {
        _store.TryAdd("a", 1);

        Assert.False(_store.TryAdd("a", 2));
        _store.TryGet("a", out var value);
        Assert.Equal(1, value);
    }

    [Fact]
    public void TryGet_MissingKey_ReturnsFalse()
    {
        Assert.False(_store.TryGet("missing", out _));
    }

    // ---- Compare-and-swap ---------------------------------------------------------------------

    [Fact]
    public void TryUpdate_WhenValueMatchesExpected_Replaces()
    {
        _store.TryAdd("a", 1);

        Assert.True(_store.TryUpdate("a", 2, expectedValue: 1));
        _store.TryGet("a", out var value);
        Assert.Equal(2, value);
    }

    [Fact]
    public void TryUpdate_WhenValueChangedSinceRead_Fails()
    {
        _store.TryAdd("a", 1);

        Assert.False(_store.TryUpdate("a", 3, expectedValue: 2));
        _store.TryGet("a", out var value);
        Assert.Equal(1, value);
    }

    [Fact]
    public void TryUpdate_MissingKey_Fails()
    {
        Assert.False(_store.TryUpdate("missing", 1, expectedValue: 0));
        Assert.False(_store.TryGet("missing", out _));
    }

    // ---- Expiry -------------------------------------------------------------------------------

    [Fact]
    public void Entry_IsVisibleUntilItsTimeToLiveEnds()
    {
        _store.TryAdd("a", 1, TimeSpan.FromHours(1));

        _time.Advance(TimeSpan.FromHours(1) - TimeSpan.FromTicks(1));
        Assert.True(_store.TryGet("a", out _));

        _time.Advance(TimeSpan.FromTicks(1));
        Assert.False(_store.TryGet("a", out _));
    }

    [Fact]
    public void Entry_WithoutTimeToLive_NeverExpires()
    {
        _store.TryAdd("a", 1);

        _time.Advance(TimeSpan.FromDays(3650));

        Assert.True(_store.TryGet("a", out _));
    }

    // Expiry tests below stay inside one SweepInterval, so the entry is expired but not yet swept: they exercise
    // the store's own expiry checks rather than the sweep.

    [Fact]
    public void TryAdd_OverExpiredEntry_Succeeds()
    {
        _store.TryAdd("a", 1, TimeSpan.FromSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(1, _store.Count); // still present, not swept

        Assert.True(_store.TryAdd("a", 2, TimeSpan.FromSeconds(10)));
        _store.TryGet("a", out var value);
        Assert.Equal(2, value);
    }

    [Fact]
    public void TryUpdate_ExpiredEntry_Fails()
    {
        _store.TryAdd("a", 1, TimeSpan.FromSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(1, _store.Count); // still present, not swept

        Assert.False(_store.TryUpdate("a", 2, expectedValue: 1));
    }

    [Fact]
    public void TryUpdate_KeepsTheOriginalExpiry()
    {
        _store.TryAdd("a", 1, TimeSpan.FromHours(1));
        _time.Advance(TimeSpan.FromMinutes(30));
        _store.TryUpdate("a", 2, expectedValue: 1);

        _time.Advance(TimeSpan.FromMinutes(30));

        Assert.False(_store.TryGet("a", out _));
    }

    [Fact]
    public void Sweep_RemovesOnlyExpiredEntries()
    {
        _store.TryAdd("short", 1, TimeSpan.FromSeconds(30));
        _store.TryAdd("long", 2, TimeSpan.FromHours(1));
        _store.TryAdd("forever", 3);
        Assert.Equal(3, _store.Count);

        _time.Advance(InMemoryKeyValueStore<string, int>.SweepInterval); // fires the sweep timer

        Assert.Equal(2, _store.Count);
        Assert.True(_store.TryGet("long", out _));
        Assert.True(_store.TryGet("forever", out _));
    }

    // ---- Concurrency --------------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentTryAdd_SameKey_ExactlyOneWins()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() => _store.TryAdd("a", i))));

        Assert.Single(results, won => won);
    }

}
