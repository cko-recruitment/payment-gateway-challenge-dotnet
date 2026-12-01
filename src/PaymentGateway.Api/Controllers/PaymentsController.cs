using Microsoft.AspNetCore.Mvc;

using PaymentGateway.Api.Exceptions;
using PaymentGateway.Api.Models.Enums;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Services;

namespace PaymentGateway.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class PaymentsController : Controller
{
    private readonly PaymentsRepository _paymentsRepository;
    private readonly PaymentService _paymentService;

    public PaymentsController(
        PaymentsRepository paymentsRepository,
        PaymentService paymentService)
    {
        _paymentsRepository = paymentsRepository;
        _paymentService = paymentService;
    }

    /// <summary>
    /// Retrieves a previously processed payment.
    /// </summary>
    /// <param name="id">The unique payment identifier.</param>
    /// <response code="200">Payment successfully retrieved.</response>
    /// <response code="404">No payment exists with the supplied identifier.</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(PostPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<PostPaymentResponse> GetPayment(Guid id)
    {
        var payment = _paymentsRepository.Get(id);

        if (payment is null)
        {
            return NotFound();
        }

        return Ok(payment);
    }

    /// <summary>
    /// Submits a payment for processing by the acquiring bank.
    /// </summary>
    /// <remarks>
    /// Validates the payment request before submitting it to the acquiring bank.
    /// Authorised and declined payments are persisted for later retrieval.
    /// Payment amounts must be supplied in minor currency units.
    /// </remarks>
    /// <response code="200">
    /// Payment successfully processed. The payment was authorised or declined.
    /// </response>
    /// <response code="400">
    /// Payment request rejected because the supplied data is invalid.
    /// </response>
    /// <response code="502">
    /// Acquiring bank communication failed or an invalid response was received.
    /// </response>
    /// <response code="504">
    /// Acquiring bank did not respond within the configured timeout.
    /// </response>
    [HttpPost]
    [ProducesResponseType(typeof(PostPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RejectedPaymentResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<PostPaymentResponse>> PostPaymentAsync(
        [FromBody] PostPaymentRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var payment = await _paymentService.ProcessPaymentAsync(
                request,
                cancellationToken);

            return Ok(payment);
        }
        catch (PaymentValidationException exception)
        {
            return BadRequest(new RejectedPaymentResponse
            {
                Errors = exception.Errors
            });
        }
        catch (BankException exception)
        {
            return exception.Reason switch
            {
                BankFailureReason.Timeout => Problem(
                    title: "Acquiring bank request timed out.",
                    statusCode: StatusCodes.Status504GatewayTimeout),

                BankFailureReason.CommunicationFailure => Problem(
                    title: "Acquiring bank communication failed.",
                    statusCode: StatusCodes.Status502BadGateway),

                BankFailureReason.InvalidResponse => Problem(
                    title: "Acquiring bank returned an invalid response.",
                    statusCode: StatusCodes.Status502BadGateway),

                _ => Problem(
                    title: "An unexpected bank error occurred.",
                    statusCode: StatusCodes.Status502BadGateway)
            };
        }
    }
}