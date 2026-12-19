using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Tests;

/// <summary>
/// Runs the whole API with the real <c>BankClient</c> and <c>HttpClient</c> registration, only swapping the network
/// for <see cref="StubBankHandler"/>. Covers the bank wiring in Program.cs (URL, timeout) and what the gateway does
/// end to end when the bank is slow or fails.
/// </summary>
public class BankIntegrationApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly WebApplicationFactory<Program> _factory;

    public BankIntegrationApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    /// <summary>A stub bank with the simulator's rules: odd last digit → authorized, even → declined, 0 → 503.</summary>
    private static HttpResponseMessage SimulatorRules(HttpRequestMessage request)
    {
        using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
        var lastDigit = body.RootElement.GetProperty("card_number").GetString()![^1] - '0';
        return lastDigit switch
        {
            0 => StubBankHandler.Json(HttpStatusCode.ServiceUnavailable, "{}"),
            _ when lastDigit % 2 == 1 => StubBankHandler.Json(HttpStatusCode.OK, $$"""{"authorized":true,"authorization_code":"{{Guid.NewGuid()}}"}"""),
            _ => StubBankHandler.Json(HttpStatusCode.OK, """{"authorized":false,"authorization_code":""}""")
        };
    }

    private HttpClient CreateClient(StubBankHandler bank, double timeoutSeconds = 10, string baseUrl = "http://bank.test") =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Bank:BaseUrl", baseUrl);
            builder.UseSetting("Bank:TimeoutSeconds", timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.ConfigureTestServices(services =>
            {
                services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => bank));
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero)));
            });
        }).CreateClient();

    private static object Payment(string cardNumber) => new
    {
        cardNumber,
        expiryMonth = 4,
        expiryYear = 2027,
        currency = "GBP",
        amount = 1050,
        cvv = "123"
    };

    [Theory]
    [InlineData("http://bank.test", "http://bank.test/payments")]
    [InlineData("http://bank.test/acquirer", "http://bank.test/acquirer/payments")]
    [InlineData("http://bank.test/acquirer/", "http://bank.test/acquirer/payments")]
    public async Task UsesConfiguredBankUrl(string baseUrl, string expectedUrl)
    {
        var bank = new StubBankHandler(SimulatorRules);
        var client = CreateClient(bank, baseUrl: baseUrl);

        var response = await client.PostAsJsonAsync("/api/payments", Payment("2222405343248877"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedUrl, bank.LastRequest!.RequestUri!.ToString());
    }

    [Fact]
    public async Task ImpatientRetriesWithSameKey_WhileBankIsSlow_ChargeOnlyOnce()
    {
        // A merchant whose client retries aggressively because the bank is slow.
        var bankCalls = 0;
        var bank = new StubBankHandler(
            req => { Interlocked.Increment(ref bankCalls); return SimulatorRules(req); },
            delay: () => TimeSpan.FromMilliseconds(500));
        var client = CreateClient(bank);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
        {
            var message = new HttpRequestMessage(HttpMethod.Post, "/api/payments")
            {
                Content = JsonContent.Create(Payment("2222405343248877"))
            };
            message.Headers.Add("Idempotency-Key", "order-42");
            return client.SendAsync(message);
        }));

        // Exactly one request claims the key; the other nine get 409, however they overlap.
        Assert.Equal(1, bankCalls);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var conflict in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var refused = (await conflict.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions))!;
            Assert.Equal(
                new PaymentError(ErrorCodes.IdempotencyKeyAlreadyUsed, "Idempotency-Key", "This Idempotency-Key was already used."),
                Assert.Single(refused.Errors));
        }

        // A later retry, after the first one finished, is refused the same way.
        var late = new HttpRequestMessage(HttpMethod.Post, "/api/payments") { Content = JsonContent.Create(Payment("2222405343248877")) };
        late.Headers.Add("Idempotency-Key", "order-42");
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(late)).StatusCode);
        Assert.Equal(1, bankCalls);
    }

    public static TheoryData<string, Func<HttpResponseMessage>> BankFailures => new()
    {
        { "503", () => StubBankHandler.Json(HttpStatusCode.ServiceUnavailable, "{}") },
        { "429", () => StubBankHandler.Json(HttpStatusCode.TooManyRequests, "{}") },
        { "500", () => StubBankHandler.Json(HttpStatusCode.InternalServerError, "{}") },
        { "connection refused", () => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused") },
        { "connection dropped", () => throw new HttpRequestException(HttpRequestError.ResponseEnded, "dropped") },
    };

    /// <summary>
    /// No automatic retries: a 503 may come from a proxy after the bank already approved, so a second call could
    /// charge the shopper twice. Retrying with the same Idempotency-Key is refused (409) instead.
    /// </summary>
    [Theory]
    [MemberData(nameof(BankFailures))]
    public async Task BankFailure_IsNotRetried(string failure, Func<HttpResponseMessage> respond)
    {
        _ = failure; // names the case in the test output
        var bank = new StubBankHandler(_ => respond());

        var response = await CreateClient(bank).PostAsJsonAsync("/api/payments", Payment("2222405343248877"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(1, bank.Calls);
    }

    [Fact]
    public async Task BankTimeout_IsNotRetried()
    {
        var bank = new StubBankHandler(SimulatorRules, delay: () => TimeSpan.FromSeconds(30));

        var response = await CreateClient(bank, timeoutSeconds: 0.3).PostAsJsonAsync("/api/payments", Payment("2222405343248877"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(1, bank.Calls);
    }
}
