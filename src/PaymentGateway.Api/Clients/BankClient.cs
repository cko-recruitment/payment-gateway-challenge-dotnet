using System.Diagnostics;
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
    private readonly ILogger<BankClient> _logger;

    public BankClient(
        HttpClient httpClient,
        ILogger<BankClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<BankPaymentResponse> ProcessPaymentAsync(
        BankPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var startTime = Stopwatch.GetTimestamp();

        try
        {
            _logger.LogDebug("Sending payment request to acquiring bank");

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
            _logger.LogWarning(
                "Acquiring bank request failed with reason {FailureReason}",
                BankFailureReason.Timeout);

            throw new BankException(
                BankFailureReason.Timeout,
                "Acquiring bank request timed out.",
                exception);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(
                "Acquiring bank request failed with reason {FailureReason} " +
                "and HTTP status {BankStatusCode}",
                BankFailureReason.CommunicationFailure,
                exception.StatusCode);

            throw new BankException(
                BankFailureReason.CommunicationFailure,
                "Failed to communicate with acquiring bank.",
                exception);
        }
        catch (JsonException exception)
        {
            _logger.LogError(
                "Acquiring bank request failed with reason {FailureReason}",
                BankFailureReason.InvalidResponse);

            throw new BankException(
                BankFailureReason.InvalidResponse,
                "Acquiring bank returned an invalid response.",
                exception);
        }
        catch (BankException exception)
        {
            _logger.LogError(
                "Acquiring bank request failed with reason {FailureReason}",
                exception.Reason);

            throw;
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(startTime);

            _logger.LogDebug(
                "Acquiring bank operation finished in {ElapsedMilliseconds} ms",
                elapsed.TotalMilliseconds);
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