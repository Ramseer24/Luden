using Entities.Enums;
using Entities.Models;
using Infrastructure.FirebaseDatabase;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Infrastructure;

internal static class StoreData
{
    public static IEnumerable<T> ReadAll<T>(JsonObject root, string name) =>
        root[name] is JsonObject collection
            ? collection.Where(entry => entry.Value != null)
                .Select(entry => entry.Value!.Deserialize<T>(JsonOptions.Default)!)
            : [];

    public static T? Find<T>(JsonObject root, string name, ulong id) =>
        root[name]?[id.ToString()] is JsonNode entry ? entry.Deserialize<T>(JsonOptions.Default) : default;

    public static void Save<T>(JsonObject root, string name, T value) where T : IEntity =>
        Collection(root, name)[value.Id.ToString()] = JsonSerializer.SerializeToNode(value, JsonOptions.Default);

    public static JsonObject Collection(JsonObject root, string name)
    {
        if (root[name] == null) root[name] = new JsonObject();
        return root[name]!.AsObject();
    }

    public static ulong NextId(JsonObject root, string name)
    {
        var collection = Collection(root, name);
        var id = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        while (collection.ContainsKey(id.ToString())) id++;
        return id;
    }

    public static HashSet<ulong> OwnedGames(JsonObject root, ulong userId)
    {
        var paidBills = ReadAll<Bill>(root, "bills")
            .Where(bill => bill.UserId == userId && bill.Status is BillStatus.Paid or BillStatus.Completed)
            .Select(bill => bill.Id).ToHashSet();
        return ReadAll<BillItem>(root, "billitems").Where(item => paidBills.Contains(item.BillId))
            .Select(item => item.ProductId).ToHashSet();
    }

    public static decimal Price(Product product) =>
        decimal.Round(product.Price * (1 - Math.Clamp(product.DiscountPercentage, 0, 100) / 100m),
            StoreMoney.FractionDigits(product.Currency), MidpointRounding.AwayFromZero);

    public static void IssueLicense(JsonObject root, BillItem item, DateTime now)
    {
        Save(root, "licenses", new License
        {
            Id = NextId(root, "licenses"),
            ProductId = item.ProductId,
            BillItemId = item.Id,
            LicenseKey = "DEMO-" + Guid.NewGuid().ToString("N").ToUpperInvariant(),
            Status = "Active",
            CreatedAt = now,
            UpdatedAt = now
        });
    }
}
