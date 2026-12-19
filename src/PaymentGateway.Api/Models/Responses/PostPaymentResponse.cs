namespace PaymentGateway.Api.Models.Responses;

/// <summary>
/// The single response shape of POST /api/payments, for every outcome. The HTTP status code still tells them apart
/// (200 Authorized/Declined, 400 Rejected, 409 idempotency, 502 bank unavailable).
/// Payment fields are null (and omitted from the JSON) when no payment was created.
/// </summary>
public class PostPaymentResponse
{
    public Guid? Id { get; set; }
    public PaymentStatus? Status { get; set; }
    public int? CardNumberLastFour { get; set; }
    public int? ExpiryMonth { get; set; }
    public int? ExpiryYear { get; set; }
    public string? Currency { get; set; }
    public int? Amount { get; set; }

    /// <summary>Empty when the bank processed the payment.</summary>
    public List<PaymentError> Errors { get; set; } = new();

    /// <summary>
    /// On 502: the reference sent to the bank, so a payment whose outcome is unknown can be reconciled.
    /// </summary>
    public Guid? Reference { get; set; }
}
