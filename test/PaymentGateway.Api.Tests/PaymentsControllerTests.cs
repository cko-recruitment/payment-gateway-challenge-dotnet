using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

using PaymentGateway.Api.Bank;
using PaymentGateway.Api.Domain;
using PaymentGateway.Api.Infrastructure;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Tests;

/// <summary>
/// In-process API tests. The acquiring bank is replaced by <see cref="FakeBankClient"/>,
/// which mimics the simulator's last-digit rules.
/// </summary>
public class PaymentsControllerTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly FakeBankClient _bank = new();
    private readonly HttpClient _client;
    private readonly IPaymentsRepository _repository;

    public PaymentsControllerTests(WebApplicationFactory<Program> factory)
    {
        var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBankClient>();
            services.AddSingleton<IBankClient>(_bank);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        }));
        _client = app.CreateClient();
        _repository = app.Services.GetRequiredService<IPaymentsRepository>();
    }

    private static object ValidRequest(string cardNumber = "2222405343248877") => new
    {
        cardNumber,
        expiryMonth = 4,
        expiryYear = 2027,
        currency = "GBP",
        amount = 1050,
        cvv = "123"
    };

    private async Task<HttpResponseMessage> PostAsync(object body) =>
        await _client.PostAsJsonAsync("/api/payments", body);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;

    [Fact]
    public async Task Post_CardEndingInOddDigit_IsAuthorized()
    {
        var response = await PostAsync(ValidRequest("2222405343248877"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payment = await ReadAsync<PostPaymentResponse>(response);
        Assert.NotEqual(Guid.Empty, payment.Id);
        Assert.Equal(PaymentStatus.Authorized, payment.Status);
        Assert.Equal(8877, payment.CardNumberLastFour);
        Assert.Equal(4, payment.ExpiryMonth);
        Assert.Equal(2027, payment.ExpiryYear);
        Assert.Equal("GBP", payment.Currency);
        Assert.Equal(1050, payment.Amount);
    }

    [Fact]
    public async Task Post_CardEndingInEvenDigit_IsDeclinedAndStored()
    {
        var response = await PostAsync(ValidRequest("2222405343248112"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payment = await ReadAsync<PostPaymentResponse>(response);
        Assert.Equal(PaymentStatus.Declined, payment.Status);
        Assert.NotNull(_repository.Get(payment.Id!.Value));
    }

    [Fact]
    public async Task Post_SendsMappedRequestToBank()
    {
        var payment = await ReadAsync<PostPaymentResponse>(await PostAsync(ValidRequest("2222405343248877")));

        var sent = Assert.Single(_bank.Requests);
        Assert.Equal(new BankPaymentRequest("2222405343248877", "04/2027", "GBP", 1050, "123", payment.Id.ToString()), sent);
    }

    [Fact]
    public async Task Post_ResponseNeverContainsFullCardNumberOrCvv()
    {
        var response = await PostAsync(ValidRequest("2222405343248877"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("2222405343248877", body);
        Assert.DoesNotContain("cvv", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Post_InvalidRequest_IsRejectedWithoutCallingBank()
    {
        var response = await PostAsync(new
        {
            cardNumber = "123",
            expiryMonth = 13,
            expiryYear = 2027,
            currency = "JPY",
            amount = 100,
            cvv = "12"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var rejected = await ReadAsync<PostPaymentResponse>(response);
        Assert.Equal(PaymentStatus.Rejected, rejected.Status);
        Assert.Null(rejected.Id);
        Assert.Equal(
            new[] { "cardNumber", "expiryMonth", "currency", "cvv" },
            rejected.Errors.Select(e => e.Field));
        Assert.Contains(new PaymentError(ErrorCodes.InvalidLength, "cvv", "CVV must be 3-4 characters long."), rejected.Errors);
        Assert.Empty(_bank.Requests);
    }

    [Fact]
    public async Task Post_ExpiredCard_IsRejected()
    {
        var response = await PostAsync(new
        {
            cardNumber = "2222405343248877",
            expiryMonth = 5,
            expiryYear = 2026,
            currency = "GBP",
            amount = 100,
            cvv = "123"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single((await ReadAsync<PostPaymentResponse>(response)).Errors);
        Assert.Equal(new PaymentError(ErrorCodes.Expired, "expiryYear", "Card expiry date must be in the future."), error);
        Assert.Empty(_bank.Requests);
    }

    [Theory]
    [InlineData("""{"cardNumber":"2222405343248877","expiryMonth":4,"expiryYear":2027,"currency":"GBP","amount":10.5,"cvv":"123"}""")]
    [InlineData("""{"cardNumber":"2222405343248877","expiryMonth":4,"expiryYear":2027,"currency":"GBP","amount":"abc","cvv":"123"}""")]
    [InlineData("""not json""")]
    public async Task Post_MalformedBody_IsRejected(string json)
    {
        var response = await _client.PostAsync("/api/payments", new StringContent(json, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var rejected = await ReadAsync<PostPaymentResponse>(response);
        Assert.Equal(PaymentStatus.Rejected, rejected.Status);
        Assert.NotEmpty(rejected.Errors);
        Assert.All(rejected.Errors, e =>
        {
            Assert.Equal(ErrorCodes.MalformedRequest, e.Code);
            Assert.False(string.IsNullOrWhiteSpace(e.Message));
        });
        Assert.Empty(_bank.Requests);
    }

    [Fact]
    public async Task Post_MalformedField_NamesTheField()
    {
        var json = """{"cardNumber":"2222405343248877","expiryMonth":4,"expiryYear":2027,"currency":"GBP","amount":10.5,"cvv":"123"}""";
        var response = await _client.PostAsync("/api/payments", new StringContent(json, Encoding.UTF8, "application/json"));

        var body = await response.Content.ReadAsStringAsync();
        var rejected = await ReadAsync<PostPaymentResponse>(response);
        Assert.Equal(new PaymentError(ErrorCodes.MalformedRequest, "amount", "'amount' has an invalid value."), Assert.Single(rejected.Errors));
        Assert.DoesNotContain("System.", body); // no .NET type names leak to the client
    }

    [Fact]
    public async Task Post_UnreadableBody_GivesOneGeneralError()
    {
        var response = await _client.PostAsync("/api/payments", new StringContent("not json", Encoding.UTF8, "application/json"));

        var rejected = await ReadAsync<PostPaymentResponse>(response);
        Assert.Equal(new PaymentError(ErrorCodes.MalformedRequest, null, "The request body is not valid JSON."), Assert.Single(rejected.Errors));
    }

    [Fact]
    public async Task Post_BankUnavailable_Returns502WithReference()
    {
        var response = await PostAsync(ValidRequest("2222405343248870"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var failed = await ReadAsync<PostPaymentResponse>(response);
        Assert.Null(failed.Id);
        Assert.Null(failed.Status); // neither Authorized, Declined nor Rejected
        Assert.Equal(
            new PaymentError(ErrorCodes.BankUnavailable, null, "The bank did not confirm the payment, and it may still have been charged. Check its status using the reference before trying again."),
            Assert.Single(failed.Errors));
        // The reference sent to the bank is returned for reconciliation, but nothing is stored under it.
        var sent = Assert.Single(_bank.Requests);
        Assert.Equal(sent.Reference, failed.Reference.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/payments/{sent.Reference}")).StatusCode);
    }

    [Fact]
    public async Task Get_ReturnsPreviouslyProcessedPayment()
    {
        var created = await ReadAsync<PostPaymentResponse>(await PostAsync(ValidRequest()));

        var response = await _client.GetAsync($"/api/payments/{created.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fetched = await ReadAsync<GetPaymentResponse>(response);
        Assert.Equivalent(fetched, created); // every GET field matches the POST response
    }

    [Fact]
    public async Task Get_ReturnsStoredPayment()
    {
        var payment = new Payment(Guid.NewGuid(), PaymentStatus.Declined, "0123", 12, 2030, "USD", 42, null);
        _repository.Add(payment);

        var fetched = await ReadAsync<GetPaymentResponse>(await _client.GetAsync($"/api/payments/{payment.Id}"));

        Assert.Equal(PaymentStatus.Declined, fetched.Status);
        // The template DTO stores last four as an int, so a leading zero is lost: "0123" is returned as 123.
        Assert.Equal(123, fetched.CardNumberLastFour);
    }

    [Fact]
    public async Task Get_UnknownId_Returns404()
    {
        var response = await _client.GetAsync($"/api/payments/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- Idempotency-Key ----------------------------------------------------------------------

    private async Task<HttpResponseMessage> PostWithKeyAsync(object body, string key)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/payments") { Content = JsonContent.Create(body) };
        message.Headers.Add("Idempotency-Key", key);
        return await _client.SendAsync(message);
    }

    [Theory]
    [InlineData("2222405343248877", "2222405343248877")] // same body
    [InlineData("2222405343248870", "2222405343248870")] // the first one failed at the bank (502)
    public async Task Post_ReusedIdempotencyKey_Returns409WithoutCallingTheBank(string firstCard, string secondCard)
    {
        await PostWithKeyAsync(ValidRequest(firstCard), "order-42");

        var response = await PostWithKeyAsync(ValidRequest(secondCard), "order-42");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var refused = await ReadAsync<PostPaymentResponse>(response);
        Assert.Equal(
            new PaymentError(ErrorCodes.IdempotencyKeyAlreadyUsed, "Idempotency-Key", "This Idempotency-Key was already used."),
            Assert.Single(refused.Errors));
        Assert.Null(refused.Id);
        Assert.Null(refused.Reference);
        Assert.Single(_bank.Requests);
    }

    // An empty ("") value can't be tested here: the in-process test client drops empty headers before sending them.
    // It was checked against real Kestrel with curl (`-H "Idempotency-Key;"` → 400).
    [Theory]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task Post_BlankIdempotencyKey_IsRejected(string key)
    {
        var response = await PostWithKeyAsync(ValidRequest(), key);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            new PaymentError(ErrorCodes.InvalidIdempotencyKey, "Idempotency-Key", "Idempotency-Key must be 1-255 characters and not blank."),
            Assert.Single((await ReadAsync<PostPaymentResponse>(response)).Errors));
        Assert.Empty(_bank.Requests);
    }

    [Fact]
    public async Task Post_TooLongIdempotencyKey_IsRejected()
    {
        var response = await PostWithKeyAsync(ValidRequest(), new string('k', 256));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_bank.Requests);
    }

    [Fact]
    public async Task Post_MaxLengthIdempotencyKey_IsAccepted()
    {
        var response = await PostWithKeyAsync(ValidRequest(), new string('k', 255));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- One response shape --------------------------------------------------------------------

    [Fact]
    public async Task Post_Success_HasEmptyErrorsAndOmitsReference()
    {
        var body = await (await PostAsync(ValidRequest())).Content.ReadAsStringAsync();

        Assert.Contains("\"errors\":[]", body);
        Assert.DoesNotContain("reference", body);
    }

    [Fact]
    public async Task Post_Rejected_OmitsPaymentFieldsInsteadOfSendingNulls()
    {
        var body = await (await PostAsync(new { cardNumber = "123" })).Content.ReadAsStringAsync();

        Assert.Contains("\"status\":\"Rejected\"", body);
        Assert.DoesNotContain("null", body);
        Assert.DoesNotContain("\"id\"", body);
    }

    /// <summary>Same rules as the bank simulator: odd → authorized, even → declined, 0 → unavailable.</summary>
    private class FakeBankClient : IBankClient
    {
        public List<BankPaymentRequest> Requests { get; } = new();

        /// <summary>Makes the next call fail as if the bank timed out, whatever the card number.</summary>
        public bool FailNext { get; set; }

        public Task<BankPaymentResponse> ProcessPaymentAsync(BankPaymentRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var lastDigit = request.CardNumber[^1] - '0';
            if (lastDigit == 0 || FailNext)
            {
                FailNext = false;
                throw new BankUnavailableException("Simulated failure", outcomeUnknown: true);
            }

            return Task.FromResult(lastDigit % 2 == 1
                ? new BankPaymentResponse(true, Guid.NewGuid().ToString())
                : new BankPaymentResponse(false, ""));
        }
    }
}
