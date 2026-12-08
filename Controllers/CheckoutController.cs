using Entities.Models.Requests;
using Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace LudenWebAPI.Controllers;

[ApiController]
[Route("api/checkout")]
[Authorize]
public class CheckoutController(LocalCheckoutService checkout) : ControllerBase
{
    [HttpPost("demo")]
    public async Task<IActionResult> Complete([FromBody] DemoCheckoutRequest request)
    {
        if (!ulong.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        try
        {
            var bill = await checkout.CompleteAsync(userId, request);
            return Ok(new { billId = bill.Id, status = bill.Status.ToString() });
        }
        catch (ArgumentException error) { return BadRequest(new { message = error.Message }); }
    }
}
