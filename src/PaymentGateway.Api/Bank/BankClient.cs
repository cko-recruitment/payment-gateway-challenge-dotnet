using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaymentGateway.Api.Bank;

public interface IBankClient
{
    /// <exception cref="BankUnavailableException">The bank could not be reached or returned an error.</exception>
    Task<BankPaymentResponse> ProcessPaymentAsync(BankPaymentRequest request, CancellationToken cancellationToken);
}

/// <param name="Reference">
/// The gateway's payment id, sent so that the bank's records can be reconciled with ours and so a real acquirer can
/// spot a retried payment. The simulator accepts and ignores it.
/// </param>
public record BankPaymentRequest(
    [property: JsonPropertyName("card_number")] string CardNumber,
    [property: JsonPropertyName("expiry_date")] string ExpiryDate,
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("amount")] int Amount,
    [property: JsonPropertyName("cvv")] string Cvv,
    [property: JsonPropertyName("reference")] string Reference);

public record BankPaymentResponse(
    [property: JsonPropertyName("authorized")] bool Authorized,
    [property: JsonPropertyName("authorization_code")] string? AuthorizationCode);

public class BankUnavailableException : Exception
{
    /// <summary>
    /// True when the request may have reached the bank and been processed (timeout, dropped connection, unreadable
    /// reply), so the payment needs reconciling. False when the bank answered with an error and nothing was charged.
    /// </summary>
    public bool OutcomeUnknown { get; }

    public BankUnavailableException(string message, bool outcomeUnknown, Exception? inner = null) : base(message, inner)
    {
        OutcomeUnknown = outcomeUnknown;
    }
}

public class BankClient : IBankClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<BankClient> _logger;

    public BankClient(HttpClient httpClient, ILogger<BankClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<BankPaymentResponse> ProcessPaymentAsync(BankPaymentRequest request, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Acquiring bank returned {StatusCode}", (int)response.StatusCode);
            throw new BankUnavailableException($"The acquiring bank returned {(int)response.StatusCode}.", outcomeUnknown: false);
        }

        try
        {
            return await response.Content.ReadFromJsonAsync<BankPaymentResponse>(cancellationToken)
                   ?? throw new BankUnavailableException("The acquiring bank returned an empty response.", outcomeUnknown: true);
        }
        catch (JsonException ex)
        {
            throw new BankUnavailableException("The acquiring bank returned an invalid response.", outcomeUnknown: true, ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(BankPaymentRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await _httpClient.PostAsJsonAsync("payments", request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException
                                   || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // TaskCanceledException without caller cancellation means the HttpClient timed out.
            throw new BankUnavailableException("The acquiring bank could not be reached or timed out.", outcomeUnknown: true, ex);
        }
    }
}
