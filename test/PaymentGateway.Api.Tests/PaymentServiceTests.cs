using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

using PaymentGateway.Api.Bank;
using PaymentGateway.Api.Domain;
using PaymentGateway.Api.Infrastructure;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Services;

namespace PaymentGateway.Api.Tests;

public class PaymentServiceTests
{
    private readonly RecordingRepository _repository = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
    private readonly IdempotencyStore _idempotency;

    public PaymentServiceTests()
    {
        _idempotency = new IdempotencyStore(new InMemoryKeyValueStore<string, Guid>(_time));
    }
    private readonly List<BankPaymentRequest> _bankRequests = new();
    private readonly FakeLogger<PaymentService> _logger = new();

    private static PostPaymentRequest Request(string cardNumber = "2222405343248877") => new()
    {
        CardNumber = cardNumber,
        ExpiryMonth = 4,
        ExpiryYear = 2027,
        Currency = "GBP",
        Amount = 1050,
        Cvv = "123"
    };

    private PaymentService ServiceWithAsyncBank(Func<BankPaymentRequest, Task<BankPaymentResponse>> bank) =>
        new(new LambdaBankClient(r => { lock (_bankRequests) _bankRequests.Add(r); return bank(r); }),
            _repository, _idempotency, _logger);

    private PaymentService Service(Func<BankPaymentRequest, BankPaymentResponse> bank) =>
        ServiceWithAsyncBank(r => Task.FromResult(bank(r)));

    private static readonly Func<BankPaymentRequest, BankPaymentResponse> Authorizes = _ => new(true, "auth-123");

    // ---- Processing ---------------------------------------------------------------------------

    [Fact]
    public async Task Authorized_StoresPaymentWithAuthorizationCode()
    {
        var outcome = await Service(Authorizes).ProcessAsync(Request(), null, CancellationToken.None);

        var processed = Assert.IsType<PaymentOutcome.Processed>(outcome);
        var id = processed.Payment.Id;
        Assert.Equal(
            new Payment(id, PaymentStatus.Authorized, "8877", 4, 2027, "GBP", 1050, "auth-123"),
            Assert.Single(_repository.Added));
    }

    [Fact]
    public async Task Declined_StoresPaymentWithoutAuthorizationCode()
    {
        await Service(_ => new BankPaymentResponse(false, "ignored")).ProcessAsync(Request(), null, CancellationToken.None);

        var stored = Assert.Single(_repository.Added);
        Assert.Equal(PaymentStatus.Declined, stored.Status);
        Assert.Null(stored.AuthorizationCode);
    }

    [Fact]
    public async Task FormatsExpiryDateAsTwoDigitMonthAndFourDigitYear()
    {
        var request = Request();
        request.ExpiryMonth = 1;

        await Service(Authorizes).ProcessAsync(request, null, CancellationToken.None);

        Assert.Equal("01/2027", Assert.Single(_bankRequests).ExpiryDate);
    }

    // ---- Bank reference for reconciliation ----------------------------------------------------


    [Fact]
    public async Task WithoutIdempotencyKey_EachCallGetsANewReference()
    {
        var service = Service(Authorizes);

        await service.ProcessAsync(Request(), null, CancellationToken.None);
        await service.ProcessAsync(Request(), null, CancellationToken.None);

        Assert.Equal(2, _bankRequests.Select(r => r.Reference).Distinct().Count());
        Assert.Equal(2, _repository.Added.Count);
    }


    [Fact]
    public async Task UnknownOutcome_LogsErrorWithReferenceForReconciliation()
    {
        var outcome = await Service(_ => throw new BankUnavailableException("timeout", outcomeUnknown: true))
            .ProcessAsync(Request(), null, CancellationToken.None);

        var reference = Assert.IsType<PaymentOutcome.BankUnavailable>(outcome).Reference;
        var log = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Contains(reference.ToString(), log.Message);
        Assert.Contains("reconcile", log.Message);
    }

    [Fact]
    public async Task DefiniteBankRefusal_LogsWarningThatNothingWasCharged()
    {
        var outcome = await Service(_ => throw new BankUnavailableException("503", outcomeUnknown: false))
            .ProcessAsync(Request(), null, CancellationToken.None);

        var reference = Assert.IsType<PaymentOutcome.BankUnavailable>(outcome).Reference;
        var log = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains(reference.ToString(), log.Message);
        Assert.Contains("nothing was charged", log.Message);
    }

    // ---- Idempotency --------------------------------------------------------------------------

    [Fact]
    public async Task SameKeySameRequest_IsRefused_BankCalledOnce()
    {
        var service = Service(Authorizes);

        Assert.IsType<PaymentOutcome.Processed>(await service.ProcessAsync(Request(), "key-1", CancellationToken.None));
        var second = await service.ProcessAsync(Request(), "key-1", CancellationToken.None);

        Assert.IsType<PaymentOutcome.IdempotencyKeyAlreadyUsed>(second);
        Assert.Single(_bankRequests);
        Assert.Single(_repository.Added);
    }


    [Fact]
    public async Task Key_IsRememberedFor24Hours_ThenTreatedAsNew()
    {
        var service = Service(Authorizes);
        var first = Assert.IsType<PaymentOutcome.Processed>(await service.ProcessAsync(Request(), "key-1", CancellationToken.None));

        _time.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        Assert.IsType<PaymentOutcome.IdempotencyKeyAlreadyUsed>(await service.ProcessAsync(Request(), "key-1", CancellationToken.None));

        _time.Advance(TimeSpan.FromSeconds(1));
        var afterExpiry = Assert.IsType<PaymentOutcome.Processed>(await service.ProcessAsync(Request(), "key-1", CancellationToken.None));
        Assert.NotEqual(first.Payment.Id, afterExpiry.Payment.Id);
        Assert.Equal(2, _bankRequests.Count);
    }

    [Fact]
    public async Task DifferentKeys_AreIndependentPayments()
    {
        var service = Service(Authorizes);

        await service.ProcessAsync(Request(), "key-1", CancellationToken.None);
        await service.ProcessAsync(Request(), "key-2", CancellationToken.None);

        Assert.Equal(2, _repository.Added.Count);
    }

    [Fact]
    public async Task RetryAfterBankFailure_IsRefusedWithoutCallingTheBankAgain()
    {
        // The bank may still have charged it, so the key must stay used.
        var service = Service(_ => throw new BankUnavailableException("timeout", outcomeUnknown: true));

        Assert.IsType<PaymentOutcome.BankUnavailable>(await service.ProcessAsync(Request(), "key-1", CancellationToken.None));
        var retry = await service.ProcessAsync(Request(), "key-1", CancellationToken.None);

        Assert.IsType<PaymentOutcome.IdempotencyKeyAlreadyUsed>(retry);
        Assert.Single(_bankRequests);
        Assert.Empty(_repository.Added);
    }



    [Fact]
    public async Task CancelledRequest_LocksTheKey()
    {
        // The merchant gave up mid-call, but the bank may still charge it: a retry must not call the bank again.
        var service = Service(_ => throw new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ProcessAsync(Request(), "key-1", CancellationToken.None));
        Assert.IsType<PaymentOutcome.IdempotencyKeyAlreadyUsed>(
            await service.ProcessAsync(Request(), "key-1", CancellationToken.None));

        Assert.Single(_bankRequests);
    }

    private class LambdaBankClient(Func<BankPaymentRequest, Task<BankPaymentResponse>> respond) : IBankClient
    {
        public Task<BankPaymentResponse> ProcessPaymentAsync(BankPaymentRequest request, CancellationToken cancellationToken) =>
            respond(request);
    }

    private class RecordingRepository : IPaymentsRepository
    {
        public List<Payment> Added { get; } = new();
        public void Add(Payment payment) => Added.Add(payment);
        public Payment? Get(Guid id) => Added.FirstOrDefault(p => p.Id == id);
    }
}
