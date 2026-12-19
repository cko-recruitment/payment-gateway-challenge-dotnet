using PaymentGateway.Api.Models;

namespace PaymentGateway.Api.Domain;

/// <summary>
/// A payment that was sent to the acquiring bank. Only the last four card digits are kept.
/// </summary>
public record Payment(
    Guid Id,
    PaymentStatus Status,
    string CardNumberLastFour,
    int ExpiryMonth,
    int ExpiryYear,
    string Currency,
    int Amount,
    string? AuthorizationCode);
