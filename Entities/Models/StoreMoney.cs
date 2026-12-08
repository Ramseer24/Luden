using System.Globalization;

namespace Entities.Models;

public static class StoreMoney
{
    private static readonly Dictionary<string, int> CurrencyDigits = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
        .GroupBy(culture => new RegionInfo(culture.Name).ISOCurrencySymbol)
        .ToDictionary(group => group.Key, group => group.Max(culture => culture.NumberFormat.CurrencyDecimalDigits));

    public static int FractionDigits(string currency) => CurrencyDigits.GetValueOrDefault(currency, 2);

    public static decimal FromMinor(long amount, string currency) => amount / (decimal)Math.Pow(10, FractionDigits(currency));

    public static long ToMinor(decimal amount, string currency) =>
        decimal.ToInt64(decimal.Round(amount * (decimal)Math.Pow(10, FractionDigits(currency)), MidpointRounding.AwayFromZero));
}
