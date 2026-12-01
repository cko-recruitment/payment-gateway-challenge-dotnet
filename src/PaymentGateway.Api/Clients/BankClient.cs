using System.Diagnostics;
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

    public async Task<BankPaymentResponse> ProcessPaymentAsync(BankPaymentRequest request, CancellationToken cancellationToken = default)
    {
        var startTime = Stopwatch.GetTimestamp();

        try
        {
            _logger.LogDebug("Sending payment request to acquiring bank");

            return await SendPaymentAsync(request, cancellationToken);
        }
        catch (BankException exception)
        {
            LogBankFailure(exception);
            throw;
        }
        finally
        {
            _logger.LogDebug("Acquiring bank operation finished in {ElapsedMilliseconds} ms", Stopwatch.GetElapsedTime(startTime).TotalMilliseconds);
        }
    }

    private async Task<BankPaymentResponse> SendPaymentAsync(BankPaymentRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                "payments",
                request,
                cancellationToken);

            response.EnsureSuccessStatusCode();

            var bankResponse = await response.Content.ReadFromJsonAsync<BankPaymentResponse>(cancellationToken: cancellationToken) 
                ?? throw new BankException(BankFailureReason.InvalidResponse, "Acquiring bank returned an empty response.");

            ValidateBankResponse(bankResponse);

            return bankResponse;
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new BankException(
                BankFailureReason.Timeout, "Acquiring bank request timed out.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new BankException(
                BankFailureReason.CommunicationFailure, "Failed to communicate with acquiring bank.", exception);
        }
        catch (JsonException exception)
        {
            throw new BankException(
                BankFailureReason.InvalidResponse, "Acquiring bank returned an invalid response.", exception);
        }
    }

    private static void ValidateBankResponse(
        BankPaymentResponse response)
    {
        if (response.Authorized &&
            string.IsNullOrWhiteSpace(response.AuthorizationCode))
        {
            throw new BankException(BankFailureReason.InvalidResponse, "Authorised bank response is missing an authorization code.");
        }
    }

    private void LogBankFailure(BankException exception)
    {
        var logLevel = exception.Reason == BankFailureReason.Timeout
            ? LogLevel.Warning
            : LogLevel.Error;

        var statusCode =(exception.InnerException as HttpRequestException)?.StatusCode;

        _logger.Log(logLevel, "Acquiring bank request failed with reason {FailureReason} and HTTP status {BankStatusCode}", exception.Reason, statusCode);
    }
}
