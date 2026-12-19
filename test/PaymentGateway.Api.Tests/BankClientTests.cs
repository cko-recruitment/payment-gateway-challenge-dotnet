using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using PaymentGateway.Api.Bank;

namespace PaymentGateway.Api.Tests;

public class BankClientTests
{
    private static readonly BankPaymentRequest Request = new("2222405343248877", "04/2027", "GBP", 100, "123", "3f2c1d9e-0000-4000-8000-000000000001");

    private static (BankClient client, StubBankHandler handler) CreateClient(
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        Func<TimeSpan>? delay = null,
        TimeSpan? timeout = null)
    {
        var handler = new StubBankHandler(respond, delay);
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://bank.test/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(10)
        };
        return (new BankClient(httpClient, NullLogger<BankClient>.Instance), handler);
    }

    private static HttpResponseMessage Authorized(HttpRequestMessage _) =>
        StubBankHandler.Json(HttpStatusCode.OK, """{"authorized":true,"authorization_code":"abc"}""");

    [Fact]
    public async Task SendsSnakeCaseRequestToPaymentsEndpoint()
    {
        var (client, handler) = CreateClient(Authorized);

        await client.ProcessPaymentAsync(Request, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("http://bank.test/payments", handler.LastRequest.RequestUri!.ToString());
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("2222405343248877", body.RootElement.GetProperty("card_number").GetString());
        Assert.Equal("04/2027", body.RootElement.GetProperty("expiry_date").GetString());
        Assert.Equal("GBP", body.RootElement.GetProperty("currency").GetString());
        Assert.Equal(100, body.RootElement.GetProperty("amount").GetInt32());
        Assert.Equal("123", body.RootElement.GetProperty("cvv").GetString());
        Assert.Equal("3f2c1d9e-0000-4000-8000-000000000001", body.RootElement.GetProperty("reference").GetString());
    }

    [Theory]
    [InlineData("""{"authorized":true,"authorization_code":"abc"}""", true, "abc")]
    [InlineData("""{"authorized":false,"authorization_code":""}""", false, "")]
    public async Task ParsesBankResponse(string body, bool authorized, string authorizationCode)
    {
        var (client, _) = CreateClient(_ => StubBankHandler.Json(HttpStatusCode.OK, body));

        var response = await client.ProcessPaymentAsync(Request, CancellationToken.None);

        Assert.Equal(new BankPaymentResponse(authorized, authorizationCode), response);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ErrorStatus_ThrowsBankUnavailable(HttpStatusCode status)
    {
        var (client, _) = CreateClient(_ => StubBankHandler.Json(status, "{}"));

        var ex = await Assert.ThrowsAsync<BankUnavailableException>(() => client.ProcessPaymentAsync(Request, CancellationToken.None));
        Assert.Contains(((int)status).ToString(), ex.Message);
        Assert.False(ex.OutcomeUnknown); // the bank answered with an error: nothing was charged
    }

    [Theory]
    [InlineData("null")]
    [InlineData("not json")]
    public async Task UnusableSuccessBody_ThrowsBankUnavailable(string body)
    {
        var (client, _) = CreateClient(_ => StubBankHandler.Json(HttpStatusCode.OK, body));

        var ex = await Assert.ThrowsAsync<BankUnavailableException>(() => client.ProcessPaymentAsync(Request, CancellationToken.None));
        Assert.True(ex.OutcomeUnknown); // a 200 we can't read may have been an authorization
    }

    [Fact]
    public async Task ConnectionFailure_ThrowsBankUnavailable()
    {
        var (client, _) = CreateClient(_ => throw new HttpRequestException("connection refused"));

        var ex = await Assert.ThrowsAsync<BankUnavailableException>(() => client.ProcessPaymentAsync(Request, CancellationToken.None));
        Assert.IsType<HttpRequestException>(ex.InnerException);
        Assert.True(ex.OutcomeUnknown);
    }

    // ---- Network latency / jitter -------------------------------------------------------------

    [Fact]
    public async Task SlowBank_WithinTimeout_Succeeds()
    {
        var (client, _) = CreateClient(Authorized, delay: () => TimeSpan.FromMilliseconds(200), timeout: TimeSpan.FromSeconds(2));

        var response = await client.ProcessPaymentAsync(Request, CancellationToken.None);

        Assert.True(response.Authorized);
    }

    [Fact]
    public async Task SlowBank_BeyondTimeout_ThrowsBankUnavailableQuickly()
    {
        var (client, _) = CreateClient(Authorized, delay: () => TimeSpan.FromSeconds(30), timeout: TimeSpan.FromMilliseconds(200));
        var stopwatch = Stopwatch.StartNew();

        var ex = await Assert.ThrowsAsync<BankUnavailableException>(() => client.ProcessPaymentAsync(Request, CancellationToken.None));
        Assert.True(ex.OutcomeUnknown); // the bank may still process it after we stop waiting

        // Fails at the timeout rather than waiting for the slow bank.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task CallerCancellation_WhileBankIsSlow_IsNotReportedAsBankUnavailable()
    {
        var (client, _) = CreateClient(Authorized, delay: () => TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ProcessPaymentAsync(Request, cts.Token));
        Assert.IsNotType<BankUnavailableException>(ex);
    }

}

/// <summary>
/// Stands in for the acquiring bank at the HTTP level, optionally delaying each response to mimic network latency.
/// </summary>
public class StubBankHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
    private readonly Func<TimeSpan>? _delay;
    private readonly object _lock = new();

    public HttpRequestMessage? LastRequest { get; private set; }
    public string? LastRequestBody { get; private set; }

    private readonly List<string?> _bodies = new();

    /// <summary>Number of attempts that reached the bank, including ones that then timed out.</summary>
    public int Calls { get { lock (_lock) return _bodies.Count; } }

    /// <summary>Request body of every attempt, in order.</summary>
    public IReadOnlyList<string?> Bodies { get { lock (_lock) return _bodies.ToList(); } }

    public StubBankHandler(Func<HttpRequestMessage, HttpResponseMessage> respond, Func<TimeSpan>? delay = null)
    {
        _respond = respond;
        _delay = delay;
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_lock)
        {
            _bodies.Add(body);
            LastRequest = request;
            LastRequestBody = body;
        }

        TimeSpan delay;
        lock (_lock) { delay = _delay?.Invoke() ?? TimeSpan.Zero; } // Random is not thread-safe
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken);
        }

        return _respond(request);
    }
}
