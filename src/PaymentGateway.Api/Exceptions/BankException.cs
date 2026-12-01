using PaymentGateway.Api.Models.Enums;

namespace PaymentGateway.Api.Exceptions;

public sealed class BankException : Exception
{
    public BankFailureReason Reason { get; }

    public BankException(
        BankFailureReason reason,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
    }
}