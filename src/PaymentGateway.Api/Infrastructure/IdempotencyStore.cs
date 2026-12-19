namespace PaymentGateway.Api.Infrastructure;

/// <summary>
/// Tracks Idempotency-Key usage on top of an <see cref="IKeyValueStore{TKey,TValue}"/>. A key can be claimed once:
/// the bank is called at most once per key, and any later request with it is refused (409), whether the first one is
/// still running, succeeded or failed, and whatever its body. Even a failed attempt keeps its key, because the bank
/// may still have charged it (a timeout, or a 503 from a proxy after the bank approved) and the bank does not
/// de-duplicate by reference.
/// Claiming is a single atomic add-if-absent, so it needs no locks and works the same with a shared store (Redis
/// <c>SET NX PX</c>) across several gateway instances. Only the payment id is stored per key, no request data.
/// </summary>
public class IdempotencyStore
{
    /// <summary>How long a key is remembered after first use (Stripe: 24 h, Checkout.com: 72 h).</summary>
    public static readonly TimeSpan KeyTimeToLive = TimeSpan.FromHours(24);

    private readonly IKeyValueStore<string, Guid> _store;

    public IdempotencyStore(IKeyValueStore<string, Guid> store)
    {
        _store = store;
    }

    /// <summary>Claims <paramref name="key"/> for the payment <paramref name="paymentId"/>.</summary>
    /// <returns>False if the key was already used.</returns>
    public bool TryClaim(string key, Guid paymentId) => _store.TryAdd(key, paymentId, KeyTimeToLive);
}
