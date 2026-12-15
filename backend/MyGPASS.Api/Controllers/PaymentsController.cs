using MyGPASS.Api.DTOs.Payments;
using MyGPASS.Api.Extensions;
using MyGPASS.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace MyGPASS.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class PaymentsController : ControllerBase
{
    private readonly IPaymentService _paymentService;

    public PaymentsController(IPaymentService paymentService)
    {
        _paymentService = paymentService;
    }

    [HttpPost("{paymentId:long}/demo-confirm")]
    public async Task<ActionResult<PaymentResponseDto>> DemoConfirmPayment(long paymentId)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!long.TryParse(userIdClaim, out var userId))
        {
            return Unauthorized();
        }

        try
        {
            var payment = await _paymentService.ConfirmPaymentForUserAsync(userId, paymentId);
            return Ok(payment);
        }
        catch (ArgumentException)
        {
            return NotFound();
        }
    }

    [HttpPost("{paymentId:long}/guest-demo-confirm")]
    [AllowAnonymous]
    [EnableRateLimiting(SecurityExtensions.GuestPaymentConfirmRateLimitPolicy)]
    public async Task<ActionResult<PaymentResponseDto>> DemoConfirmGuestPayment(
        long paymentId,
        [FromHeader(Name = "X-Guest-Access-Token")] string? guestAccessToken)
    {
        if (string.IsNullOrWhiteSpace(guestAccessToken)) return NotFound();

        try
        {
            var payment = await _paymentService.ConfirmPaymentForGuestAsync(paymentId, guestAccessToken);
            return Ok(payment);
        }
        catch (ArgumentException)
        {
            return NotFound();
        }
    }
}