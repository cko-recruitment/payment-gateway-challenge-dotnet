using System.Net.Http.Json;
using System.Text.Json;

using PaymentGateway.Api.Clients.Interfaces;
using PaymentGateway.Api.Exceptions;
using PaymentGateway.Api.Models.Bank;
using PaymentGateway.Api.Models.Enums;

namespace PaymentGateway.Api.Clients;

public class BankClient : IBankClient
{
    private readonly HttpClient _httpClient;

    public BankClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<BankPaymentResponse> ProcessPaymentAsync(
        BankPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                "payments",
                request,
                cancellationToken);

            response.EnsureSuccessStatusCode();

            var bankResponse = await response.Content
                .ReadFromJsonAsync<BankPaymentResponse>(
                    cancellationToken: cancellationToken)
                ?? throw new BankException(
                    BankFailureReason.InvalidResponse,
                    "Acquiring bank returned an empty response.");

            ValidateBankResponse(bankResponse);

            return bankResponse;
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new BankException(
                BankFailureReason.Timeout,
                "Acquiring bank request timed out.",
                exception);
        }
        catch (HttpRequestException exception)
        {
            throw new BankException(
                BankFailureReason.CommunicationFailure,
                "Failed to communicate with acquiring bank.",
                exception);
        }
        catch (JsonException exception)
        {
            throw new BankException(
                BankFailureReason.InvalidResponse,
                "Acquiring bank returned an invalid response.",
                exception);
        }
    }

    private static void ValidateBankResponse(
        BankPaymentResponse response)
    {
        if (response.Authorized &&
            string.IsNullOrWhiteSpace(response.AuthorizationCode))
        {
            throw new BankException(
                BankFailureReason.InvalidResponse,
                "Authorised bank response is missing an authorization code.");
        }
    }
}