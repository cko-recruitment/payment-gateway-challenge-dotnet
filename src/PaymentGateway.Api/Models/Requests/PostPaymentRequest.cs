namespace PaymentGateway.Api.Models.Requests;

/// <summary>
/// Payment request submitted by a merchant.
/// Every property is nullable so that "required" is enforced by <see cref="Validation.PaymentRequestValidator"/>
/// and reported as a Rejected payment, instead of by model binding.
/// Card number and CVV are strings so leading zeros are preserved.
/// </summary>
public class PostPaymentRequest
{
    public string? CardNumber { get; set; }
    public int? ExpiryMonth { get; set; }
    public int? ExpiryYear { get; set; }
    public string? Currency { get; set; }
    public int? Amount { get; set; }
    public string? Cvv { get; set; }
}
