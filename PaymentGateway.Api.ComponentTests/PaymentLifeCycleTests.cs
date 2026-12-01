
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Moq;

using PaymentGateway.Api.Clients.Interfaces;
using PaymentGateway.Api.Controllers;
using PaymentGateway.Api.Exceptions;
using PaymentGateway.Api.Models.Bank;
using PaymentGateway.Api.Models.Enums;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;

using Xunit;

namespace PaymentGateway.Api.Tests.Integration;

public class PaymentLifecycleTests : IDisposable
{
    #region Setup

    private readonly Mock<IBankClient> _bankClientMock;
    private readonly WebApplicationFactory<PaymentsController> _factory;
    private readonly HttpClient _client;

    public PaymentLifecycleTests()
    {
        _bankClientMock = new Mock<IBankClient>(
            MockBehavior.Strict);

        _factory = new WebApplicationFactory<PaymentsController>()
            .WithWebHostBuilder(builder =>
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IBankClient>();
                    services.AddSingleton(_bankClientMock.Object);
                }));

        _client = _factory.CreateClient();
    }

    #endregion

    #region Payment Lifecycle Tests

    [Theory]
    [InlineData(true, PaymentStatus.Authorized)]
    [InlineData(false, PaymentStatus.Declined)]
    public async Task CanSubmitAndRetrievePayment(
        bool authorized,
        PaymentStatus expectedStatus)
    {
        // Arrange
        var request = CreateValidPaymentRequest();

        SetupBankResponse(authorized);

        // Act - Submit payment
        var postResponse = await _client.PostAsJsonAsync(
            "/api/Payments",
            request);

        // Assert - Payment processed successfully
        Assert.Equal(
            HttpStatusCode.OK,
            postResponse.StatusCode);

        var payment = await postResponse.Content
            .ReadFromJsonAsync<PostPaymentResponse>();

        Assert.NotNull(payment);
        Assert.NotEqual(Guid.Empty, payment.Id);
        Assert.Equal(expectedStatus, payment.Status);
        Assert.Equal(request.Amount, payment.Amount);
        Assert.Equal(request.Currency, payment.Currency);
        Assert.Equal(request.ExpiryMonth, payment.ExpiryMonth);
        Assert.Equal(request.ExpiryYear, payment.ExpiryYear);
        Assert.Equal(4321, payment.CardNumberLastFour);

        // Act - Retrieve persisted payment
        var getResponse = await _client.GetAsync(
            $"/api/Payments/{payment.Id}");

        // Assert - Payment was persisted correctly
        Assert.Equal(
            HttpStatusCode.OK,
            getResponse.StatusCode);

        var retrievedPayment = await getResponse.Content
            .ReadFromJsonAsync<PostPaymentResponse>();

        Assert.NotNull(retrievedPayment);
        Assert.Equal(payment.Id, retrievedPayment.Id);
        Assert.Equal(payment.Status, retrievedPayment.Status);
        Assert.Equal(payment.Amount, retrievedPayment.Amount);
        Assert.Equal(payment.Currency, retrievedPayment.Currency);
        Assert.Equal(payment.ExpiryMonth, retrievedPayment.ExpiryMonth);
        Assert.Equal(payment.ExpiryYear, retrievedPayment.ExpiryYear);
        Assert.Equal(
            payment.CardNumberLastFour,
            retrievedPayment.CardNumberLastFour);

        // Retrieving a payment must not contact the bank again
        _bankClientMock.Verify(
            client => client.ProcessPaymentAsync(
                It.IsAny<BankPaymentRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Returns404WhenPaymentDoesNotExist()
    {
        // Act
        var response = await _client.GetAsync(
            $"/api/Payments/{Guid.NewGuid()}");

        // Assert
        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);

        _bankClientMock.VerifyNoOtherCalls();
    }

    #endregion

    #region Validation Tests

    [Fact]
    public async Task RejectsInvalidPaymentWithoutContactingBank()
    {
        // Arrange
        var request = CreateValidPaymentRequest();

        request.Amount = -100;

        // Act
        var response = await _client.PostAsJsonAsync(
            "/api/Payments",
            request);

        // Assert
        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);

        var payment = await response.Content
            .ReadFromJsonAsync<RejectedPaymentResponse>();

        Assert.NotNull(payment);
        Assert.Equal(PaymentStatus.Rejected, payment.Status);

        Assert.Contains(
            "Amount must be greater than zero.",
            payment.Errors);

        _bankClientMock.VerifyNoOtherCalls();
    }

    #endregion

    #region Bank Failure Tests

    [Theory]
    [InlineData(BankFailureReason.CommunicationFailure)]
    [InlineData(BankFailureReason.InvalidResponse)]
    public async Task Returns502WhenBankCommunicationFails(
        BankFailureReason failureReason)
    {
        // Arrange
        var request = CreateValidPaymentRequest();

        const string internalError =
            "Internal bank communication failure details.";

        _bankClientMock
            .Setup(client => client.ProcessPaymentAsync(
                It.IsAny<BankPaymentRequest>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BankException(
                failureReason,
                internalError));

        // Act
        var response = await _client.PostAsJsonAsync(
            "/api/Payments",
            request);

        // Assert
        Assert.Equal(
            HttpStatusCode.BadGateway,
            response.StatusCode);

        var problem = await response.Content
            .ReadFromJsonAsync<ProblemDetails>();

        Assert.NotNull(problem);
        Assert.Equal(502, problem.Status);

        var responseBody = await response.Content
            .ReadAsStringAsync();

        Assert.DoesNotContain(internalError, responseBody);

        _bankClientMock.Verify(
            client => client.ProcessPaymentAsync(
                It.IsAny<BankPaymentRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Returns504WhenBankTimesOut()
    {
        // Arrange
        var request = CreateValidPaymentRequest();

        const string internalError =
            "Internal bank timeout details.";

        _bankClientMock
            .Setup(client => client.ProcessPaymentAsync(
                It.IsAny<BankPaymentRequest>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BankException(
                BankFailureReason.Timeout,
                internalError));

        // Act
        var response = await _client.PostAsJsonAsync(
            "/api/Payments",
            request);

        // Assert
        Assert.Equal(
            HttpStatusCode.GatewayTimeout,
            response.StatusCode);

        var problem = await response.Content
            .ReadFromJsonAsync<ProblemDetails>();

        Assert.NotNull(problem);
        Assert.Equal(504, problem.Status);

        var responseBody = await response.Content
            .ReadAsStringAsync();

        Assert.DoesNotContain(internalError, responseBody);

        _bankClientMock.Verify(
            client => client.ProcessPaymentAsync(
                It.IsAny<BankPaymentRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Security and Sensitive Data Tests

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotExposeSensitiveCardData(
        bool authorized)
    {
        // Arrange
        var request = CreateValidPaymentRequest();

        SetupBankResponse(authorized);

        // Act - Submit payment
        var postResponse = await _client.PostAsJsonAsync(
            "/api/Payments",
            request);

        // Assert - POST response contains no sensitive card data
        Assert.Equal(
            HttpStatusCode.OK,
            postResponse.StatusCode);

        var postResponseBody = await postResponse.Content
            .ReadAsStringAsync();

        AssertNoSensitiveCardData(
            postResponseBody,
            request.CardNumber);

        var payment = await postResponse.Content
            .ReadFromJsonAsync<PostPaymentResponse>();

        Assert.NotNull(payment);

        // Act - Retrieve persisted payment
        var getResponse = await _client.GetAsync(
            $"/api/Payments/{payment.Id}");

        // Assert - GET response contains no sensitive card data
        Assert.Equal(
            HttpStatusCode.OK,
            getResponse.StatusCode);

        var getResponseBody = await getResponse.Content
            .ReadAsStringAsync();

        AssertNoSensitiveCardData(
            getResponseBody,
            request.CardNumber);
    }

    #endregion

    #region Test Helpers

    private void SetupBankResponse(bool authorized)
    {
        _bankClientMock
            .Setup(client => client.ProcessPaymentAsync(
                It.IsAny<BankPaymentRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankPaymentResponse
            {
                Authorized = authorized,
                AuthorizationCode = authorized
                    ? "123456"
                    : null
            });
    }

    private static PostPaymentRequest CreateValidPaymentRequest()
    {
        return new PostPaymentRequest
        {
            CardNumber = "1234567890124321",
            ExpiryMonth = 12,
            ExpiryYear = DateTime.UtcNow.Year + 2,
            Currency = "GBP",
            Amount = 1000,
            Cvv = "123"
        };
    }

    private static void AssertNoSensitiveCardData(
        string responseBody,
        string cardNumber)
    {
        using var document = JsonDocument.Parse(responseBody);

        var response = document.RootElement;

        Assert.False(
            response.TryGetProperty("cardNumber", out _));

        Assert.False(
            response.TryGetProperty("cvv", out _));

        Assert.DoesNotContain(cardNumber, responseBody);

        Assert.Equal(
            int.Parse(cardNumber[^4..]),
            response.GetProperty("cardNumberLastFour").GetInt32());
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    #endregion
}
