using System.Net;
using System.Text;
using System.Text.Json;

using Moq;
using Moq.Protected;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Exceptions;
using PaymentGateway.Api.Models.Bank;
using PaymentGateway.Api.Models.Enums;

using Microsoft.Extensions.Logging.Abstractions;

namespace PaymentGateway.Api.UnitTests.Clients;

public class BankClientTests : IDisposable
{
    private readonly Mock<HttpMessageHandler> _handlerMock;
    private readonly HttpClient _httpClient;
    private readonly BankClient _bankClient;

    public BankClientTests()
    {
        _handlerMock = new Mock<HttpMessageHandler>(
            MockBehavior.Strict);

        // Allow HttpClient to dispose of the mocked handler
        _handlerMock.Protected()
            .Setup("Dispose", ItExpr.IsAny<bool>());

        _httpClient = new HttpClient(_handlerMock.Object)
        {
            BaseAddress = new Uri("http://localhost:8080/")
        };

        _bankClient = new BankClient(
            _httpClient,
            NullLogger<BankClient>.Instance);
    }

    [Fact]
    public async Task ReturnsAuthorizedWhenBankAuthorizesPayment()
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(
            HttpStatusCode.OK,
            """
            {
                "authorized": true,
                "authorization_code": "123456"
            }
            """);

        // Act
        var response = await _bankClient
            .ProcessPaymentAsync(request);

        // Assert
        Assert.True(response.Authorized);
        Assert.Equal("123456", response.AuthorizationCode);
    }

    [Fact]
    public async Task ReturnsDeclinedWhenBankDeclinesPayment()
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(
            HttpStatusCode.OK,
            """
            {
                "authorized": false,
                "authorization_code": ""
            }
            """);

        // Act
        var response = await _bankClient
            .ProcessPaymentAsync(request);

        // Assert
        Assert.False(response.Authorized);
        Assert.Equal(string.Empty, response.AuthorizationCode);
    }

    [Fact]
    public async Task SendsPostRequestToPaymentsEndpoint()
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(
            HttpStatusCode.OK,
            """{"authorized": true, "authorization_code": "123456"}""");

        // Act
        await _bankClient.ProcessPaymentAsync(request);

        // Assert
        _handlerMock.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(message =>
                message.Method == HttpMethod.Post &&
                message.RequestUri ==
                    new Uri("http://localhost:8080/payments")),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SerializesRequestUsingCorrectPropertyNames()
    {
        // Arrange
        var request = CreateValidBankRequest();

        string? requestBody = null;

        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async (
                HttpRequestMessage message,
                CancellationToken cancellationToken) =>
            {
                requestBody = await message.Content!
                    .ReadAsStringAsync(cancellationToken);

                return CreateHttpResponse(
                    HttpStatusCode.OK,
                    """{"authorized": true, "authorization_code": "123456"}""");
            });

        // Act
        await _bankClient.ProcessPaymentAsync(request);

        // Assert
        Assert.NotNull(requestBody);

        using var json = JsonDocument.Parse(requestBody!);

        var root = json.RootElement;

        Assert.Equal(
            request.CardNumber,
            root.GetProperty("card_number").GetString());

        Assert.Equal(
            request.ExpiryDate,
            root.GetProperty("expiry_date").GetString());

        Assert.Equal(
            request.Currency,
            root.GetProperty("currency").GetString());

        Assert.Equal(
            request.Amount,
            root.GetProperty("amount").GetInt32());

        Assert.Equal(
            request.Cvv,
            root.GetProperty("cvv").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ThrowsCommunicationFailureWhenBankReturnsError(
        HttpStatusCode statusCode)
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(statusCode, "{}");

        // Act
        var exception = await Assert.ThrowsAsync<BankException>(
            () => _bankClient.ProcessPaymentAsync(request));

        // Assert
        Assert.Equal(
            BankFailureReason.CommunicationFailure,
            exception.Reason);

        var innerException = Assert.IsType<HttpRequestException>(
            exception.InnerException);

        Assert.Equal<HttpStatusCode?>(
            statusCode,
            innerException.StatusCode);
    }

    [Fact]
    public async Task ThrowsInvalidResponseWhenBankReturnsNull()
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(HttpStatusCode.OK, "null");

        // Act
        var exception = await Assert.ThrowsAsync<BankException>(
            () => _bankClient.ProcessPaymentAsync(request));

        // Assert
        Assert.Equal(
            BankFailureReason.InvalidResponse,
            exception.Reason);

        Assert.Null(exception.InnerException);
    }

    [Fact]
    public async Task ThrowsInvalidResponseWhenBankReturnsMalformedJson()
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(
            HttpStatusCode.OK,
            "Invalid JSON");

        // Act
        var exception = await Assert.ThrowsAsync<BankException>(
            () => _bankClient.ProcessPaymentAsync(request));

        // Assert
        Assert.Equal(
            BankFailureReason.InvalidResponse,
            exception.Reason);

        Assert.IsAssignableFrom<JsonException>(
            exception.InnerException);
    }

    [Fact]
    public async Task ThrowsCommunicationFailureWhenBankIsUnreachable()
    {
        // Arrange
        var request = CreateValidBankRequest();

        var originalException = new HttpRequestException(
            "Unable to connect to acquiring bank.");

        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(originalException);

        // Act
        var exception = await Assert.ThrowsAsync<BankException>(
            () => _bankClient.ProcessPaymentAsync(request));

        // Assert
        Assert.Equal(
            BankFailureReason.CommunicationFailure,
            exception.Reason);

        Assert.Same(
            originalException,
            exception.InnerException);
    }

    [Fact]
    public async Task ThrowsTimeoutWhenBankRequestTimesOut()
    {
        // Arrange
        var request = CreateValidBankRequest();

        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException(
                "Bank request timed out.",
                new TimeoutException()));

        // Act
        var exception = await Assert.ThrowsAsync<BankException>(
            () => _bankClient.ProcessPaymentAsync(request));

        // Assert
        Assert.Equal(
            BankFailureReason.Timeout,
            exception.Reason);

        Assert.IsAssignableFrom<OperationCanceledException>(
            exception.InnerException);
    }

    [Fact]
    public async Task DoesNotTranslateCallerCancellationToBankTimeout()
    {
        // Arrange
        var request = CreateValidBankRequest();

        using var cancellationSource = new CancellationTokenSource();

        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns((
                HttpRequestMessage message,
                CancellationToken cancellationToken) =>
            {
                cancellationSource.Cancel();

                return Task.FromCanceled<HttpResponseMessage>(
                    cancellationToken);
            });

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _bankClient.ProcessPaymentAsync(
                request,
                cancellationSource.Token));
    }

    // Helper methods

    private void SetupBankResponse(
        HttpStatusCode statusCode,
        string responseBody)
    {
        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(
                CreateHttpResponse(statusCode, responseBody));
    }

    private static HttpResponseMessage CreateHttpResponse(
        HttpStatusCode statusCode,
        string responseBody)
    {
        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(
                responseBody,
                Encoding.UTF8,
                "application/json")
        };
    }

    private static BankPaymentRequest CreateValidBankRequest()
    {
        return new BankPaymentRequest
        {
            CardNumber = "1234567890124321",
            ExpiryDate = $"12/{DateTime.UtcNow.Year + 2}",
            Currency = "GBP",
            Amount = 1000,
            Cvv = "123"
        };
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"authorization_code": "123456"}""")]
    [InlineData("""{"authorized": null}""")]
    [InlineData("""{"authorized": "true"}""")]
    [InlineData("""{"authorized": 1}""")]
    public async Task ThrowsInvalidResponseWhenAuthorizedIsInvalid(
    string responseBody)
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(
            HttpStatusCode.OK,
            responseBody);

        // Act
        var exception = await Assert.ThrowsAsync<BankException>(
            () => _bankClient.ProcessPaymentAsync(request));

        // Assert
        Assert.Equal(
            BankFailureReason.InvalidResponse,
            exception.Reason);

        Assert.IsAssignableFrom<JsonException>(
            exception.InnerException);
    }

    [Theory]
    [InlineData("""{"authorized": true}""")]
    [InlineData("""{"authorized": true, "authorization_code": null}""")]
    [InlineData("""{"authorized": true, "authorization_code": ""}""")]
    [InlineData("""{"authorized": true, "authorization_code": " "}""")]
    public async Task ThrowsInvalidResponseWhenAuthorizationCodeIsMissing(
    string responseBody)
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(
            HttpStatusCode.OK,
            responseBody);

        // Act
        var exception = await Assert.ThrowsAsync<BankException>(
            () => _bankClient.ProcessPaymentAsync(request));

        // Assert
        Assert.Equal(
            BankFailureReason.InvalidResponse,
            exception.Reason);
    }

    [Fact]
    public async Task AcceptsAdditionalBankResponseProperties()
    {
        // Arrange
        var request = CreateValidBankRequest();

        SetupBankResponse(
            HttpStatusCode.OK,
            """
        {
            "authorized": true,
            "authorization_code": "123456",
            "additional_property": "example"
        }
        """);

        // Act
        var response = await _bankClient.ProcessPaymentAsync(request);

        // Assert
        Assert.True(response.Authorized);
        Assert.Equal("123456", response.AuthorizationCode);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}