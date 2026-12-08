using Entities.Enums;
using Entities.Models;
using Infrastructure.FirebaseDatabase;
using System.Text.Json.Nodes;
using static Infrastructure.StoreData;

namespace Infrastructure;

public sealed class StoreRuleException(int statusCode, string code, string message) : Exception(message)
{
    public int StatusCode => statusCode;
    public string Code => code;
}

public sealed class StoreOrders(FirebaseService database)
{
    public Task<StoreCart> GetCartAsync(ulong userId) =>
        database.ReadLocalAsync(root => Cart(root, userId));

    public Task<StoreCart> AddAsync(ulong userId, ulong gameId) =>
        database.UpdateLocalAsync(root =>
        {
            var game = Find<Product>(root, "products", gameId);
            if (game == null || game.IsArchived)
                throw new StoreRuleException(404, "game_not_found", "Game not found.");
            if (OwnedGames(root, userId).Contains(gameId))
                throw new StoreRuleException(409, "already_owned", "You already own this game.");

            var cart = Cart(root, userId);
            if (cart.HasMixedCurrencies || cart.Items.Length > 0 && cart.Currency != game.Currency)
                throw new StoreRuleException(409, "currency_conflict", "All items must use the same currency.");
            CartEntries(root, userId)[gameId.ToString()] = 1;
            return Cart(root, userId);
        });

    public Task RemoveAsync(ulong userId, ulong gameId) =>
        database.UpdateLocalAsync(root =>
        {
            if (!CartEntries(root, userId).Remove(gameId.ToString()))
                throw new StoreRuleException(404, "cart_item_not_found", "Cart item not found.");
            return true;
        });

    public Task<Bill> CreateAsync(ulong userId, Guid? requestId) =>
        database.UpdateLocalAsync(root =>
        {
            var checkouts = Collection(root, "storecheckoutrequests");
            var requestKey = $"{userId}-{requestId}";
            if (requestId.HasValue && checkouts[requestKey]?.GetValue<ulong>() is ulong previous)
                return Order(root, userId, previous);

            var cart = Cart(root, userId);
            if (cart.Items.Length == 0)
                throw new StoreRuleException(409, "empty_cart", "The cart is empty.");
            if (cart.HasMixedCurrencies)
                throw new StoreRuleException(409, "currency_conflict", "All items must use the same currency.");
            var owned = OwnedGames(root, userId);
            if (cart.Items.Any(item => owned.Contains(item.Game.Id)))
                throw new StoreRuleException(409, "already_owned", "You already own a game in the cart.");

            var now = DateTime.UtcNow;
            var bill = new Bill
            {
                Id = NextId(root, "bills"), UserId = userId, Currency = cart.Currency,
                TotalAmount = cart.Total, Status = BillStatus.Pending, CreatedAt = now, UsesOrderPayment = true
            };
            foreach (var item in cart.Items)
                Save(root, "billitems", new BillItem
                {
                    Id = NextId(root, "billitems"), BillId = bill.Id, ProductId = item.Game.Id,
                    Quantity = 1, PriceAtPurchase = item.Price, CreatedAt = now
                });
            Save(root, "bills", bill);
            if (requestId.HasValue)
                checkouts[requestKey] = bill.Id;
            return bill;
        });

    public Task<Bill> GetAsync(ulong userId, ulong orderId) =>
        database.ReadLocalAsync(root => Order(root, userId, orderId));

    public Task<Bill> StartPaymentAsync(ulong userId, ulong orderId) =>
        database.UpdateLocalAsync(root =>
        {
            var bill = Order(root, userId, orderId);
            if (!bill.UsesOrderPayment || bill.Status is not (BillStatus.Pending or BillStatus.Declined))
                throw new StoreRuleException(409, "payment_conflict", "The order cannot start another payment.");
            var owned = OwnedGames(root, userId);
            if (Items(root, bill.Id).Any(item => owned.Contains(item.ProductId)))
                throw new StoreRuleException(409, "already_owned", "You already own a game in the order.");

            bill.Status = BillStatus.Processing;
            bill.AttemptCount++;
            bill.UpdatedAt = DateTime.UtcNow;
            Save(root, "bills", bill);
            return bill;
        });

    public Task CompleteAsync(ulong orderId) =>
        database.UpdateLocalAsync(root =>
        {
            var bill = Find<Bill>(root, "bills", orderId);
            if (bill == null || !bill.UsesOrderPayment || bill.Status is not (BillStatus.Paid or BillStatus.Completed))
                throw new StoreRuleException(409, "order_not_paid", "Only a paid order can be completed.");
            if (bill.Status == BillStatus.Paid)
            {
                bill.Status = BillStatus.Completed;
                bill.UpdatedAt = DateTime.UtcNow;
                Save(root, "bills", bill);
            }
            return true;
        });

    public Task<ulong[]> ProcessingAsync() =>
        database.ReadLocalAsync(root => ReadAll<Bill>(root, "bills")
            .Where(bill => bill.UsesOrderPayment && bill.Status == BillStatus.Processing
                && bill.UpdatedAt <= DateTime.UtcNow.AddMilliseconds(-500))
            .Select(bill => bill.Id).ToArray());

    public Task ResolvePaymentAsync(ulong orderId, Func<Bill, bool> approve) =>
        database.UpdateLocalAsync(root =>
        {
            var bill = Find<Bill>(root, "bills", orderId);
            if (bill == null || !bill.UsesOrderPayment || bill.Status != BillStatus.Processing)
                return false;

            var items = Items(root, bill.Id).ToArray();
            var owned = OwnedGames(root, bill.UserId);
            var user = Find<User>(root, "users", bill.UserId);
            var now = DateTime.UtcNow;
            bill.Status = BillStatus.Declined;
            if (user != null && !items.Any(item => owned.Contains(item.ProductId)) && approve(bill))
            {
                var cart = CartEntries(root, bill.UserId);
                foreach (var item in items)
                {
                    IssueLicense(root, item, now);
                    cart.Remove(item.ProductId.ToString());
                }
                bill.Status = BillStatus.Paid;
            }
            bill.UpdatedAt = now;
            Save(root, "bills", bill);
            return true;
        });

    private static StoreCart Cart(JsonObject root, ulong userId)
    {
        var entries = root["storecarts"]?[userId.ToString()] as JsonObject;
        var items = entries == null ? [] : entries
            .Select(entry => Find<Product>(root, "products", ulong.Parse(entry.Key)))
            .OfType<Product>().Where(game => !game.IsArchived)
            .Select(game => new StoreCartItem(game, Price(game))).ToArray();
        return new StoreCart(items, items.Sum(item => item.Price), items.FirstOrDefault()?.Game.Currency ?? "UAH");
    }

    private static JsonObject CartEntries(JsonObject root, ulong userId) =>
        Collection(Collection(root, "storecarts"), userId.ToString());

    private static Bill Order(JsonObject root, ulong userId, ulong id)
    {
        var bill = Find<Bill>(root, "bills", id);
        if (bill == null || bill.UserId != userId)
            throw new StoreRuleException(404, "order_not_found", "Order not found.");
        return bill;
    }

    private static IEnumerable<BillItem> Items(JsonObject root, ulong id) =>
        ReadAll<BillItem>(root, "billitems").Where(item => item.BillId == id);
}

public sealed record StoreCart(StoreCartItem[] Items, decimal Total, string Currency)
{
    public bool HasMixedCurrencies => Items.Any(item => item.Game.Currency != Currency);
}
public sealed record StoreCartItem(Product Game, decimal Price);
