using PaymentGateway.Api.Bank;
using PaymentGateway.Api.Domain;
using PaymentGateway.Api.Infrastructure;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Services;

public abstract record PaymentOutcome
{
    public sealed record Processed(Payment Payment) : PaymentOutcome;

    /// <summary>The bank failed or timed out. <paramref name="Reference"/> was sent to it, for reconciliation.</summary>
    public sealed record BankUnavailable(Guid Reference) : PaymentOutcome;

    /// <summary>The Idempotency-Key was already used; the bank was not called.</summary>
    public sealed record IdempotencyKeyAlreadyUsed : PaymentOutcome;
}

public class PaymentService
{
    private readonly IBankClient _bankClient;
    private readonly IPaymentsRepository _repository;
    private readonly IdempotencyStore _idempotency;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(
        IBankClient bankClient,
        IPaymentsRepository repository,
        IdempotencyStore idempotency,
        ILogger<PaymentService> logger)
    {
        _bankClient = bankClient;
        _repository = repository;
        _idempotency = idempotency;
        _logger = logger;
    }

    /// <summary>
    /// Sends an already-validated request to the acquiring bank and stores the outcome.
    /// The payment id is created first and sent to the bank as its reference.
    /// </summary>
    public async Task<PaymentOutcome> ProcessAsync(
        PostPaymentRequest request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var paymentId = Guid.NewGuid();
        // A key is claimed once, before the bank call: the bank is called at most once per key.
        if (idempotencyKey is not null && !_idempotency.TryClaim(idempotencyKey, paymentId))
        {
            return new PaymentOutcome.IdempotencyKeyAlreadyUsed();
        }

        try
        {
            var payment = await SendToBankAsync(paymentId, request, cancellationToken);
            _repository.Add(payment);
            return new PaymentOutcome.Processed(payment);
        }
        catch (BankUnavailableException ex)
        {
            if (ex.OutcomeUnknown)
            {
                // The bank may still have processed it: log the reference so the payment can be reconciled.
                _logger.LogError(ex, "Outcome unknown for payment reference {PaymentReference}; reconcile with the bank", paymentId);
            }
            else
            {
                _logger.LogWarning(ex, "Bank refused payment reference {PaymentReference}; nothing was charged", paymentId);
            }
            return new PaymentOutcome.BankUnavailable(paymentId);
        }
    }

    private async Task<Payment> SendToBankAsync(Guid paymentId, PostPaymentRequest request, CancellationToken cancellationToken)
    {
        var bankRequest = new BankPaymentRequest(
            CardNumber: request.CardNumber!,
            ExpiryDate: $"{request.ExpiryMonth!.Value:D2}/{request.ExpiryYear!.Value}",
            Currency: request.Currency!,
            Amount: request.Amount!.Value,
            Cvv: request.Cvv!,
            Reference: paymentId.ToString());

        var bankResponse = await _bankClient.ProcessPaymentAsync(bankRequest, cancellationToken);

        return new Payment(
            Id: paymentId,
            Status: bankResponse.Authorized ? PaymentStatus.Authorized : PaymentStatus.Declined,
            CardNumberLastFour: request.CardNumber![^4..],
            ExpiryMonth: request.ExpiryMonth.Value,
            ExpiryYear: request.ExpiryYear.Value,
            Currency: request.Currency!,
            Amount: request.Amount.Value,
            AuthorizationCode: bankResponse.Authorized ? bankResponse.AuthorizationCode : null);
    }

    public Payment? Get(Guid id) => _repository.Get(id);
}
