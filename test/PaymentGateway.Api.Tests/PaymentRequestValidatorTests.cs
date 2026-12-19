using Microsoft.Extensions.Time.Testing;

using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Validation;

namespace PaymentGateway.Api.Tests;

public class PaymentRequestValidatorTests
{
    // "Now" is fixed at 15 June 2026 so expiry tests are deterministic.
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private readonly PaymentRequestValidator _validator = new(new FakeTimeProvider(Now));

    private static PostPaymentRequest ValidRequest() => new()
    {
        CardNumber = "2222405343248877",
        ExpiryMonth = 4,
        ExpiryYear = 2027,
        Currency = "GBP",
        Amount = 100,
        Cvv = "123"
    };

    private List<PaymentError> Validate(Action<PostPaymentRequest> mutate)
    {
        var request = ValidRequest();
        mutate(request);
        return _validator.Validate(request);
    }

    /// <summary>Asserts the request failed with exactly these errors, in order.</summary>
    private static void AssertErrors(List<PaymentError> errors, params PaymentError[] expected)
    {
        Assert.Equal(expected, errors);
    }

    private static void AssertError(List<PaymentError> errors, PaymentError expected)
    {
        Assert.Equal(expected, Assert.Single(errors));
    }

    [Fact]
    public void ValidRequest_HasNoErrors()
    {
        Assert.Empty(_validator.Validate(ValidRequest()));
    }

    [Fact]
    public void EmptyRequest_ReportsEveryFieldAsRequired()
    {
        AssertErrors(_validator.Validate(new PostPaymentRequest()),
            new(ErrorCodes.Required, "cardNumber", "Card number is required."),
            new(ErrorCodes.Required, "expiryMonth", "Expiry month is required."),
            new(ErrorCodes.Required, "expiryYear", "Expiry year is required."),
            new(ErrorCodes.Required, "currency", "Currency is required."),
            new(ErrorCodes.Required, "amount", "Amount is required."),
            new(ErrorCodes.Required, "cvv", "CVV is required."));
    }

    // ---- Card number ----

    [Theory]
    [InlineData("12345678901234")]      // 14 digits
    [InlineData("1234567890123456789")] // 19 digits
    [InlineData("0000000000000001")]    // leading zeros kept
    public void CardNumber_Valid(string cardNumber)
    {
        Assert.Empty(Validate(r => r.CardNumber = cardNumber));
    }

    [Fact]
    public void CardNumber_Empty_IsRequired()
    {
        AssertError(Validate(r => r.CardNumber = ""),
            new(ErrorCodes.Required, "cardNumber", "Card number is required."));
    }

    [Theory]
    [InlineData("1234567890123")]        // 13 digits
    [InlineData("12345678901234567890")] // 20 digits
    public void CardNumber_WrongLength_Invalid(string cardNumber)
    {
        AssertError(Validate(r => r.CardNumber = cardNumber),
            new(ErrorCodes.InvalidLength, "cardNumber", "Card number must be between 14 and 19 characters long."));
    }

    [Theory]
    [InlineData("12345678901234a")]
    [InlineData("1234567890123 4")]
    [InlineData("١٢٣٤٥٦٧٨٩٠١٢٣٤")] // non-ASCII digits
    public void CardNumber_NonNumeric_Invalid(string cardNumber)
    {
        AssertError(Validate(r => r.CardNumber = cardNumber),
            new(ErrorCodes.NotNumeric, "cardNumber", "Card number must only contain numeric characters."));
    }

    [Fact]
    public void CardNumber_WrongLengthAndNonNumeric_ReportsBoth()
    {
        AssertErrors(Validate(r => r.CardNumber = "1234-5678"),
            new(ErrorCodes.InvalidLength, "cardNumber", "Card number must be between 14 and 19 characters long."),
            new(ErrorCodes.NotNumeric, "cardNumber", "Card number must only contain numeric characters."));
    }

    // ---- Expiry ----

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    public void ExpiryMonth_OutOfRange_Invalid(int month)
    {
        AssertError(Validate(r => r.ExpiryMonth = month),
            new(ErrorCodes.OutOfRange, "expiryMonth", "Expiry month must be between 1 and 12."));
    }

    [Fact]
    public void ExpiryMonth_OutOfRange_DoesNotAlsoRunExpiryCheck()
    {
        // (2026, 0) would compare as "in the past"; an invalid month must not produce a second, misleading error.
        AssertError(Validate(r => { r.ExpiryMonth = 0; r.ExpiryYear = 2026; }),
            new(ErrorCodes.OutOfRange, "expiryMonth", "Expiry month must be between 1 and 12."));
    }

    [Fact]
    public void ExpiryYear_Missing_WithValidMonth_IsRequired()
    {
        AssertError(Validate(r => r.ExpiryYear = null),
            new(ErrorCodes.Required, "expiryYear", "Expiry year is required."));
    }

    [Fact]
    public void ExpiryMonth_Missing_WithValidYear_IsRequired()
    {
        AssertError(Validate(r => r.ExpiryMonth = null),
            new(ErrorCodes.Required, "expiryMonth", "Expiry month is required."));
    }

    [Theory]
    [InlineData(6, 2026)]  // current month: card valid until month end
    [InlineData(7, 2026)]
    [InlineData(1, 2027)]
    [InlineData(12, 2099)]
    public void Expiry_CurrentOrFuture_Valid(int month, int year)
    {
        Assert.Empty(Validate(r => { r.ExpiryMonth = month; r.ExpiryYear = year; }));
    }

    [Theory]
    [InlineData(5, 2026)]
    [InlineData(1, 2026)]  // boundary month 1
    [InlineData(12, 2025)] // boundary month 12
    [InlineData(6, 26)]    // two-digit years are treated literally and therefore in the past
    public void Expiry_InThePast_Invalid(int month, int year)
    {
        AssertError(Validate(r => { r.ExpiryMonth = month; r.ExpiryYear = year; }),
            new(ErrorCodes.Expired, "expiryYear", "Card expiry date must be in the future."));
    }

    // ---- Currency ----

    [Theory]
    [InlineData("GBP")]
    [InlineData("USD")]
    [InlineData("EUR")]
    public void Currency_Supported_Valid(string currency)
    {
        Assert.Empty(Validate(r => r.Currency = currency));
    }

    [Theory]
    [InlineData("", ErrorCodes.Required, "Currency is required.")]
    [InlineData("GB", ErrorCodes.InvalidLength, "Currency must be 3 characters.")]
    [InlineData("GBPP", ErrorCodes.InvalidLength, "Currency must be 3 characters.")]
    [InlineData("JPY", ErrorCodes.UnsupportedCurrency, "Currency must be one of: GBP, USD, EUR.")] // valid ISO, unsupported
    [InlineData("gbp", ErrorCodes.UnsupportedCurrency, "Currency must be one of: GBP, USD, EUR.")]
    public void Currency_Invalid(string currency, string code, string message)
    {
        AssertError(Validate(r => r.Currency = currency), new(code, "currency", message));
    }

    // ---- Amount ----

    [Fact]
    public void Amount_One_Valid()
    {
        Assert.Empty(Validate(r => r.Amount = 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Amount_NotPositive_Invalid(int amount)
    {
        AssertError(Validate(r => r.Amount = amount),
            new(ErrorCodes.MustBePositive, "amount", "Amount must be greater than zero."));
    }

    // ---- CVV ----

    [Theory]
    [InlineData("123")]
    [InlineData("1234")]
    [InlineData("012")]
    public void Cvv_Valid(string cvv)
    {
        Assert.Empty(Validate(r => r.Cvv = cvv));
    }

    [Theory]
    [InlineData("", ErrorCodes.Required, "CVV is required.")]
    [InlineData("12", ErrorCodes.InvalidLength, "CVV must be 3-4 characters long.")]
    [InlineData("12345", ErrorCodes.InvalidLength, "CVV must be 3-4 characters long.")]
    [InlineData("12a", ErrorCodes.NotNumeric, "CVV must only contain numeric characters.")]
    public void Cvv_Invalid(string cvv, string code, string message)
    {
        AssertError(Validate(r => r.Cvv = cvv), new(code, "cvv", message));
    }
}
