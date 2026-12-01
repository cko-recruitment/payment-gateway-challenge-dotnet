using System.Text.Json.Serialization;

namespace PaymentGateway.Api.Models.Bank;

public class BankPaymentResponse
{
    [JsonRequired]
    [JsonPropertyName("authorized")]
    public bool Authorized { get; set; }

    [JsonPropertyName("authorization_code")]
    public string? AuthorizationCode { get; set; }
}