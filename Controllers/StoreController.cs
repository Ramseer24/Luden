using Application.Abstractions.Interfaces;
using Application.Abstractions.Interfaces.Repository;
using Application.DTOs.UserDTOs;
using Entities.Models;
using Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using AccountAuthorization = Application.Abstractions.Interfaces.IAuthorizationService;

namespace LudenWebAPI.Controllers;

[ApiController]
[Route("")]
[Route("api")]
public sealed class StoreController(
    StoreCatalog catalog, StoreOrders orders, AccountAuthorization auth, IUserRepository users, ITokenService tokens)
    : Controller
{
    [HttpPost("auth/register")]
    public async Task<IActionResult> Register(RegisterAccount request)
    {
        var email = request.Email?.Trim();
        if (string.IsNullOrEmpty(email) || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email)
            || string.IsNullOrWhiteSpace(request.Password)
            || request.Password.Length < 8 || request.Password != request.PasswordConfirmation)
            return Error(422, "invalid_registration", "Enter an email and matching passwords of at least eight characters.");

        var status = await auth.RegisterAsync(new UserRegisterDTO { Email = email, Password = request.Password });
        if (status == RegisterStatus.EmailBusy)
            return Error(409, "email_in_use", "This email is already registered.");
        if (status != RegisterStatus.Success)
            return Error(422, "invalid_registration", "The registration details are invalid.");
        return StatusCode(201, await SessionAsync(email, request.Password));
    }

    [HttpPost("auth/login")]
    public async Task<IActionResult> Login(LoginAccount request)
    {
        var email = request.Email?.Trim();
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(request.Password))
            return Error(401, "invalid_credentials", "Email or password is incorrect.");
        var status = await auth.LoginUserAsync(new UserLoginDTO { Email = email, Password = request.Password });
        if (status != LoginStatus.Success)
            return Error(401, "invalid_credentials", "Email or password is incorrect.");
        return Ok(await SessionAsync(email, request.Password));
    }

    [HttpGet("games")]
    public async Task<IActionResult> Games()
    {
        var query = Request.Query;
        if (query.Any(x => x.Key is not ("query" or "genre") || x.Value.Count != 1))
            return Error(422, "invalid_filter", "Use one query and one genre filter.");
        var games = await catalog.ListAsync(query["query"].ToString().Trim(), query["genre"].ToString().Trim());
        return Ok(games.Select(GameResponse));
    }

    [HttpGet("games/{id}")]
    public async Task<IActionResult> Game(Guid id) =>
        Ok(GameResponse(await catalog.GetAsync(StoreId.ToInternal(id, StoreId.Game))));

    [HttpPost("games")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CreateGame(JsonElement fields)
    {
        var game = await catalog.SaveAsync(null, fields);
        return StatusCode(201, GameResponse(game));
    }

    [HttpPatch("games/{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> PatchGame(Guid id, JsonElement fields) =>
        Ok(GameResponse(await catalog.SaveAsync(StoreId.ToInternal(id, StoreId.Game), fields)));

    [HttpDelete("games/{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteGame(Guid id)
    {
        await catalog.ArchiveAsync(StoreId.ToInternal(id, StoreId.Game));
        return NoContent();
    }

    [HttpGet("cart")]
    [Authorize]
    public async Task<IActionResult> Cart() => Ok(CartResponse(await orders.GetCartAsync(UserId())));

    [HttpPost("cart/items")]
    [Authorize]
    public async Task<IActionResult> AddCartItem(AddItem request)
    {
        if (request.GameId == Guid.Empty)
            return Error(422, "invalid_game_id", "A game identifier is required.");
        return Ok(CartResponse(await orders.AddAsync(UserId(), StoreId.ToInternal(request.GameId, StoreId.Game))));
    }

    [HttpDelete("cart/items/{id}")]
    [Authorize]
    public async Task<IActionResult> DeleteCartItem(Guid id)
    {
        await orders.RemoveAsync(UserId(), StoreId.ToInternal(id, StoreId.Game));
        return NoContent();
    }

    [HttpPost("orders")]
    [Authorize]
    public async Task<IActionResult> CreateOrder([FromHeader(Name = "Idempotency-Key")] Guid? requestId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body)
    {
        if (HasFields(body))
            return Error(422, "invalid_order", "The order is created from your cart.");
        return StatusCode(201, OrderResponse(await orders.CreateAsync(UserId(), requestId)));
    }

    [HttpPost("orders/{id}/payment")]
    [Authorize]
    public async Task<IActionResult> Pay(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body)
    {
        if (HasFields(body))
            return Error(422, "invalid_payment", "The demo payment does not accept payment details.");
        return StatusCode(202, OrderResponse(await orders.StartPaymentAsync(UserId(), StoreId.ToInternal(id, StoreId.Order))));
    }

    [HttpGet("orders/{id}")]
    [Authorize]
    public async Task<IActionResult> Order(Guid id) =>
        Ok(OrderResponse(await orders.GetAsync(UserId(), StoreId.ToInternal(id, StoreId.Order))));

    [HttpGet("me/library")]
    [Authorize]
    public async Task<IActionResult> Library() => Ok((await catalog.LibraryAsync(UserId())).Select(GameResponse));

    public override void OnActionExecuted(ActionExecutedContext context)
    {
        if (context.Exception is StoreRuleException error)
        {
            context.ExceptionHandled = true;
            context.Result = Error(error.StatusCode, error.Code, error.Message);
        }
        base.OnActionExecuted(context);
    }

    private ulong UserId() => ulong.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id : throw new StoreRuleException(401, "unauthenticated", "Sign in to continue.");

    private async Task<object> SessionAsync(string email, string password)
    {
        var account = await users.GetByEmailAsync(email) ?? throw new InvalidOperationException("Account not found.");
        var token = await tokens.GenerateToken(new UserLoginDTO { Email = email, Password = password });
        return new
        {
            account = new
            {
                id = StoreId.From(account.Id, StoreId.Account), email = account.Email,
                role = account.Role == Entities.Enums.UserRole.Admin ? "Admin" : "Buyer", created_at = account.CreatedAt
            },
            session = new { token }
        };
    }

    private static object GameResponse(Product game) => new
    {
        id = StoreId.From(game.Id, StoreId.Game), title = game.Name, price_minor = StoreMoney.ToMinor(game.Price, game.Currency),
        currency = game.Currency, currency_digits = StoreMoney.FractionDigits(game.Currency), genres = StoreCatalog.Genres(game)
    };

    private static object CartResponse(StoreCart cart) => new
    {
        items = cart.Items.Select(item => new
        {
            game_id = StoreId.From(item.Game.Id, StoreId.Game), title = item.Game.Name,
            quantity = 1, currency = item.Game.Currency, currency_digits = StoreMoney.FractionDigits(item.Game.Currency),
            unit_price_minor = StoreMoney.ToMinor(item.Price, item.Game.Currency)
        }),
        total_minor = cart.HasMixedCurrencies ? (long?)null : StoreMoney.ToMinor(cart.Total, cart.Currency),
        currency = cart.Currency, currency_digits = StoreMoney.FractionDigits(cart.Currency)
    };

    private static object OrderResponse(Bill bill) => new
    {
        id = StoreId.From(bill.Id, StoreId.Order), account_id = StoreId.From(bill.UserId, StoreId.Account),
        status = bill.Status.ToString().ToUpperInvariant(), total_minor = StoreMoney.ToMinor(bill.TotalAmount, bill.Currency),
        currency = bill.Currency, currency_digits = StoreMoney.FractionDigits(bill.Currency),
        created_at = bill.CreatedAt, attempt_count = bill.AttemptCount
    };

    private static bool HasFields(JsonElement? body) =>
        body.HasValue && (body.Value.ValueKind != JsonValueKind.Object || body.Value.EnumerateObject().Any());

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, ErrorBody(code, message));

    internal static object ErrorBody(string code, string message) => new { error = new { code, message } };

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record RegisterAccount(string? Email, string? Password,
        [property: JsonPropertyName("password_confirmation")] string? PasswordConfirmation);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record LoginAccount(string? Email, string? Password);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AddItem([property: JsonPropertyName("game_id")] Guid GameId);
}
