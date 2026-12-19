using Microsoft.AspNetCore.Mvc.ModelBinding;

using PaymentGateway.Api.Domain;

namespace PaymentGateway.Api.Models.Responses;

/// <summary>
/// Builds the API responses. Neither response carries the full card number, CVV or the bank's authorization code.
/// </summary>
public static class PaymentMappings
{
    public static PostPaymentResponse ToPostPaymentResponse(this Payment payment) => new()
    {
        Id = payment.Id,
        Status = payment.Status,
        CardNumberLastFour = int.Parse(payment.CardNumberLastFour),
        ExpiryMonth = payment.ExpiryMonth,
        ExpiryYear = payment.ExpiryYear,
        Currency = payment.Currency,
        Amount = payment.Amount
    };

    public static GetPaymentResponse ToGetPaymentResponse(this Payment payment) => new()
    {
        Id = payment.Id,
        Status = payment.Status,
        CardNumberLastFour = int.Parse(payment.CardNumberLastFour),
        ExpiryMonth = payment.ExpiryMonth,
        ExpiryYear = payment.ExpiryYear,
        Currency = payment.Currency,
        Amount = payment.Amount
    };

    /// <summary>Invalid request: the bank was not called.</summary>
    public static PostPaymentResponse Rejected(IEnumerable<PaymentError> errors) => new()
    {
        Status = PaymentStatus.Rejected,
        Errors = errors.ToList()
    };

    /// <summary>
    /// Turns JSON binding failures into client-friendly errors: one per bad field (ModelState keys look like
    /// "$.amount"), or a single error when the body as a whole can't be read. The framework's own messages are not
    /// passed on, as they expose .NET type names.
    /// </summary>
    public static List<PaymentError> MalformedRequestErrors(ModelStateDictionary modelState)
    {
        var fieldErrors = modelState
            .Where(e => e.Value?.Errors.Count > 0 && e.Key.StartsWith("$."))
            .Select(e => e.Key[2..])
            .Distinct()
            .Select(field => new PaymentError(ErrorCodes.MalformedRequest, field, $"'{field}' has an invalid value."))
            .ToList();

        return fieldErrors.Count > 0
            ? fieldErrors
            : [new PaymentError(ErrorCodes.MalformedRequest, null, "The request body is not valid JSON.")];
    }

    /// <summary>No payment was created, for a reason other than invalid input.</summary>
    public static PostPaymentResponse Failed(PaymentError error, Guid? reference = null) => new()
    {
        Errors = [error],
        Reference = reference
    };
}
