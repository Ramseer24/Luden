using Entities.Enums;
using Entities.Models;
using Entities.Models.Requests;
using Infrastructure.FirebaseDatabase;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Infrastructure;

public class LocalCheckoutService(FirebaseService database)
{
    public Task<Bill> CompleteAsync(ulong userId, DemoCheckoutRequest request)
    {
        return database.UpdateLocalAsync(root =>
        {
            var user = root["users"]?[userId.ToString()]?.Deserialize<User>(JsonOptions.Default)
                ?? throw new InvalidOperationException("Account not found.");
            var bills = Collection(root, "bills");
            var checkouts = Collection(root, "democheckouts");
            var requestKey = userId + "-" + request.RequestId;
            if (checkouts[requestKey] is JsonValue previous)
                return bills[previous.GetValue<string>()]!.Deserialize<Bill>(JsonOptions.Default)!;

            if (request.RequestId == Guid.Empty || request.Items.Count == 0)
                throw new ArgumentException("The cart is empty or the checkout identifier is missing.");
            var ownedGames = StoreData.OwnedGames(root, userId);
            if (request.Items.Any(item => ownedGames.Contains(item.ProductId)))
                throw new ArgumentException("You already own a game in the cart.");

            var now = DateTime.UtcNow;
            var billItems = Collection(root, "billitems");
            var bill = new Bill
            {
                Id = NextId(bills), UserId = userId, Currency = "UAH",
                Status = BillStatus.Paid, CreatedAt = now, UpdatedAt = now
            };
            decimal subtotal = 0;
            foreach (var item in request.Items.DistinctBy(item => item.ProductId))
            {
                var product = root["products"]?[item.ProductId.ToString()]?.Deserialize<Product>(JsonOptions.Default)
                    ?? throw new ArgumentException("A product in this cart no longer exists.");
                if (product.IsArchived || product.Currency != bill.Currency)
                    throw new ArgumentException("A product is unavailable for this checkout.");
                var price = StoreData.Price(product);
                var billItem = new BillItem
                {
                    Id = NextId(billItems), BillId = bill.Id, ProductId = product.Id,
                    Quantity = 1, PriceAtPurchase = price, CreatedAt = now, UpdatedAt = now
                };
                billItems[billItem.Id.ToString()] = JsonSerializer.SerializeToNode(billItem, JsonOptions.Default);
                subtotal += price;
                StoreData.IssueLicense(root, billItem, now);
            }

            var usedBonuses = Math.Clamp((decimal)request.BonusPointsUsed, 0m, Math.Min(user.BonusPoints, decimal.Floor(subtotal)));
            bill.TotalAmount = subtotal - usedBonuses;
            user.BonusPoints += (int)decimal.Floor(bill.TotalAmount * 0.1m) - usedBonuses;
            root["users"]![userId.ToString()] = JsonSerializer.SerializeToNode(user, JsonOptions.Default);
            bills[bill.Id.ToString()] = JsonSerializer.SerializeToNode(bill, JsonOptions.Default);
            checkouts[requestKey] = bill.Id.ToString();
            return bill;
        });
    }

    private static JsonObject Collection(JsonObject root, string name)
    {
        if (root[name] == null) root[name] = new JsonObject();
        return root[name]!.AsObject();
    }

    private static ulong NextId(JsonObject collection)
    {
        var id = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        while (collection.ContainsKey(id.ToString())) id++;
        return id;
    }
}
