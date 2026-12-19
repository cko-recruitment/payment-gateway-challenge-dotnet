using Microsoft.AspNetCore.Mvc;

using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Services;
using PaymentGateway.Api.Validation;

namespace PaymentGateway.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Produces("application/json")]
public class PaymentsController : ControllerBase
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 255;

    private readonly PaymentService _paymentService;
    private readonly PaymentRequestValidator _validator;

    public PaymentsController(PaymentService paymentService, PaymentRequestValidator validator)
    {
        _paymentService = paymentService;
        _validator = validator;
    }

    /// <summary>Processes a card payment through the acquiring bank.</summary>
    /// <param name="request">The payment.</param>
    /// <param name="idempotencyKey">
    /// Optional. The bank is called at most once per key: any later request with the same key gets 409.
    /// </param>
    /// <param name="cancellationToken">Cancelled when the merchant disconnects.</param>
    /// <response code="200">The bank authorized or declined the payment.</response>
    /// <response code="400">The payment was rejected; the bank was not called.</response>
    /// <response code="409">The Idempotency-Key was already used; the bank was not called.</response>
    /// <response code="502">The acquiring bank was unavailable; no payment was created.</response>
    [HttpPost]
    [ProducesResponseType<PostPaymentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<PostPaymentResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<PostPaymentResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<PostPaymentResponse>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> PostPaymentAsync(
        PostPaymentRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var errors = _validator.Validate(request);
        // Model binding turns a blank header into null, so check whether the header was sent at all: a merchant who
        // sends a blank key expects idempotency and must not silently get none.
        var keySent = Request.Headers.ContainsKey(IdempotencyKeyHeader);
        if (keySent && (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > MaxIdempotencyKeyLength))
        {
            errors.Add(new PaymentError(ErrorCodes.InvalidIdempotencyKey, IdempotencyKeyHeader,
                $"{IdempotencyKeyHeader} must be 1-{MaxIdempotencyKeyLength} characters and not blank."));
        }
        if (errors.Count > 0)
        {
            return BadRequest(PaymentMappings.Rejected(errors));
        }

        var outcome = await _paymentService.ProcessAsync(request, idempotencyKey, cancellationToken);
        switch (outcome)
        {
            case PaymentOutcome.Processed processed:
                return Ok(processed.Payment.ToPostPaymentResponse());

            case PaymentOutcome.BankUnavailable unavailable:
                // The reference sent to the bank is returned, so a payment with an unknown outcome can be reconciled.
                return StatusCode(StatusCodes.Status502BadGateway, PaymentMappings.Failed(
                    new PaymentError(ErrorCodes.BankUnavailable, null,
                        "The bank did not confirm the payment, and it may still have been charged. Check its status using the reference before trying again."),
                    unavailable.Reference));

            case PaymentOutcome.IdempotencyKeyAlreadyUsed:
                return Conflict(PaymentMappings.Failed(new PaymentError(ErrorCodes.IdempotencyKeyAlreadyUsed,
                    IdempotencyKeyHeader, $"This {IdempotencyKeyHeader} was already used.")));

            default:
                throw new InvalidOperationException($"Unhandled outcome {outcome.GetType().Name}.");
        }
    }

    /// <summary>Retrieves a previously processed payment.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<GetPaymentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult GetPayment(Guid id)
    {
        var payment = _paymentService.Get(id);
        return payment is null ? NotFound() : Ok(payment.ToGetPaymentResponse());
    }
}
