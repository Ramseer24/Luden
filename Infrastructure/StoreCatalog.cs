using Entities.Models;
using Infrastructure.FirebaseDatabase;
using System.Text.Json;
using static Infrastructure.StoreData;

namespace Infrastructure;

public sealed class StoreCatalog(FirebaseService database)
{
    public Task<Product[]> ListAsync(string? query, string? genre) =>
        database.ReadLocalAsync(root => ReadAll<Product>(root, "products")
            .Where(game => !game.IsArchived
                && (string.IsNullOrEmpty(query) || game.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrEmpty(genre) || Genres(game).Contains(genre, StringComparer.OrdinalIgnoreCase)))
            .ToArray());

    public Task<Product> GetAsync(ulong id) =>
        database.ReadLocalAsync(root => Available(Find<Product>(root, "products", id)));

    public Task<Product[]> LibraryAsync(ulong userId) =>
        database.ReadLocalAsync(root =>
        {
            var owned = OwnedGames(root, userId);
            return ReadAll<Product>(root, "products").Where(game => owned.Contains(game.Id)).ToArray();
        });

    public Task<Product> SaveAsync(ulong? id, JsonElement fields) =>
        database.UpdateLocalAsync(root =>
        {
            var game = id.HasValue ? Available(Find<Product>(root, "products", id.Value)) : new Product
            {
                Id = NextId(root, "products"), Description = "", CreatedAt = DateTime.UtcNow
            };
            if (fields.ValueKind != JsonValueKind.Object)
                throw InvalidFields();

            var oldCurrency = game.Currency;
            int? priceMinor = null;
            var seen = new HashSet<string>();
            foreach (var field in fields.EnumerateObject())
            {
                if (!seen.Add(field.Name))
                    throw InvalidFields();

                switch (field.Name)
                {
                    case "title" when field.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(field.Value.GetString()):
                        game.Name = field.Value.GetString()!.Trim();
                        break;
                    case "price_minor" when field.Value.ValueKind == JsonValueKind.Number
                        && field.Value.TryGetInt32(out int price) && price > 0:
                        priceMinor = price;
                        break;
                    case "currency" when field.Value.ValueKind == JsonValueKind.String
                        && field.Value.GetString() is { Length: 3 } currency && currency.All(char.IsAsciiLetterUpper):
                        game.Currency = currency;
                        break;
                    case "genres" when field.Value.ValueKind == JsonValueKind.Array:
                        var genres = new List<string>();
                        foreach (var genre in field.Value.EnumerateArray())
                        {
                            if (genre.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(genre.GetString()))
                                throw InvalidFields();
                            genres.Add(genre.GetString()!.Trim());
                        }
                        game.Genres = genres.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        game.Category = string.Join(", ", game.Genres);
                        break;
                    default:
                        throw InvalidFields();
                }
            }

            if (seen.Count == 0 || !id.HasValue && seen.Count != 4)
                throw InvalidFields();
            if (oldCurrency != game.Currency && WouldMixCartCurrencies(root, game))
                throw new StoreRuleException(409, "currency_conflict", "This currency would mix currencies in an existing cart.");
            if (priceMinor.HasValue)
                game.Price = StoreMoney.FromMinor(priceMinor.Value, game.Currency);
            else if (oldCurrency != game.Currency)
                game.Price = StoreMoney.FromMinor(StoreMoney.ToMinor(game.Price, oldCurrency), game.Currency);
            if (id.HasValue)
                game.UpdatedAt = DateTime.UtcNow;
            Save(root, "products", game);
            return game;
        });

    public Task ArchiveAsync(ulong id) =>
        database.UpdateLocalAsync(root =>
        {
            var game = Available(Find<Product>(root, "products", id));
            game.IsArchived = true;
            game.UpdatedAt = DateTime.UtcNow;
            Save(root, "products", game);
            if (root["storecarts"] is System.Text.Json.Nodes.JsonObject carts)
                foreach (var cart in carts)
                    cart.Value?.AsObject().Remove(id.ToString());
            return true;
        });

    public static string[] Genres(Product game) =>
        game.Genres ?? game.Category.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool WouldMixCartCurrencies(System.Text.Json.Nodes.JsonObject root, Product changed)
    {
        if (root["storecarts"] is not System.Text.Json.Nodes.JsonObject carts)
            return false;
        var id = changed.Id.ToString();
        return carts.Any(cart => cart.Value is System.Text.Json.Nodes.JsonObject entries && entries.ContainsKey(id)
            && entries.Any(entry => entry.Key != id && ulong.TryParse(entry.Key, out var otherId)
                && Find<Product>(root, "products", otherId) is { IsArchived: false } other
                && other.Currency != changed.Currency));
    }

    private static Product Available(Product? game) =>
        game != null && !game.IsArchived ? game : throw new StoreRuleException(404, "game_not_found", "Game not found.");

    private static StoreRuleException InvalidFields() =>
        new(422, "invalid_game", "Provide a title, positive price in minor units, three-letter currency and a list of genres.");
}
