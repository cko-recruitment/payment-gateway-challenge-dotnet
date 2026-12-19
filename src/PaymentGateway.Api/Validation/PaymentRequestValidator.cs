using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Validation;

public class PaymentRequestValidator
{
    /// <summary>The spec asks for no more than 3 supported ISO 4217 codes.</summary>
    public static readonly IReadOnlySet<string> SupportedCurrencies = new HashSet<string> { "GBP", "USD", "EUR" };

    // JSON field names, as the client sees them.
    private const string CardNumber = "cardNumber";
    private const string ExpiryMonth = "expiryMonth";
    private const string ExpiryYear = "expiryYear";
    private const string Currency = "currency";
    private const string Amount = "amount";
    private const string Cvv = "cvv";

    private readonly TimeProvider _timeProvider;

    public PaymentRequestValidator(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <returns>The errors found; empty when the request is valid.</returns>
    public List<PaymentError> Validate(PostPaymentRequest request)
    {
        var errors = new List<PaymentError>();
        void Add(string code, string field, string message) => errors.Add(new PaymentError(code, field, message));

        // Card number
        if (string.IsNullOrEmpty(request.CardNumber))
        {
            Add(ErrorCodes.Required, CardNumber, "Card number is required.");
        }
        else
        {
            if (request.CardNumber.Length is < 14 or > 19)
                Add(ErrorCodes.InvalidLength, CardNumber, "Card number must be between 14 and 19 characters long.");
            if (!IsAllDigits(request.CardNumber))
                Add(ErrorCodes.NotNumeric, CardNumber, "Card number must only contain numeric characters.");
        }

        // Expiry month / year
        if (request.ExpiryMonth is null)
            Add(ErrorCodes.Required, ExpiryMonth, "Expiry month is required.");
        else if (request.ExpiryMonth is < 1 or > 12)
            Add(ErrorCodes.OutOfRange, ExpiryMonth, "Expiry month must be between 1 and 12.");

        if (request.ExpiryYear is null)
            Add(ErrorCodes.Required, ExpiryYear, "Expiry year is required.");

        if (request.ExpiryMonth is >= 1 and <= 12 && request.ExpiryYear is not null)
        {
            // A card is valid until the end of its expiry month, so the current month is still accepted.
            var now = _timeProvider.GetUtcNow();
            var expiry = (request.ExpiryYear.Value, request.ExpiryMonth.Value);
            if (expiry.CompareTo((now.Year, now.Month)) < 0)
                Add(ErrorCodes.Expired, ExpiryYear, "Card expiry date must be in the future.");
        }

        // Currency
        if (string.IsNullOrEmpty(request.Currency))
            Add(ErrorCodes.Required, Currency, "Currency is required.");
        else if (request.Currency.Length != 3)
            Add(ErrorCodes.InvalidLength, Currency, "Currency must be 3 characters.");
        else if (!SupportedCurrencies.Contains(request.Currency))
            Add(ErrorCodes.UnsupportedCurrency, Currency,
                $"Currency must be one of: {string.Join(", ", SupportedCurrencies)}.");

        // Amount (an integer is enforced by the JSON type; non-integers fail model binding)
        if (request.Amount is null)
            Add(ErrorCodes.Required, Amount, "Amount is required.");
        else if (request.Amount <= 0)
            Add(ErrorCodes.MustBePositive, Amount, "Amount must be greater than zero.");

        // CVV
        if (string.IsNullOrEmpty(request.Cvv))
        {
            Add(ErrorCodes.Required, Cvv, "CVV is required.");
        }
        else
        {
            if (request.Cvv.Length is < 3 or > 4)
                Add(ErrorCodes.InvalidLength, Cvv, "CVV must be 3-4 characters long.");
            if (!IsAllDigits(request.Cvv))
                Add(ErrorCodes.NotNumeric, Cvv, "CVV must only contain numeric characters.");
        }

        return errors;
    }

    // char.IsDigit accepts non-ASCII digits (e.g. Arabic-Indic), so check the ASCII range explicitly.
    private static bool IsAllDigits(string value) => value.All(c => c is >= '0' and <= '9');
}
