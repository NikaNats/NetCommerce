using System.Collections.Frozen;

namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     ISO 3166-1 alpha-2 country codes. Checkout stores and prices by this code;
///     the courier APIs (DHL, FedEx), the tax table and the shipping-rate table
///     all key on it, so free text such as "Georgia" or "USA" is normalised here
///     once instead of being misread downstream.
/// </summary>
public static class CountryCodes
{
    private static readonly FrozenSet<string> Iso2 = new[]
    {
        "AD", "AE", "AF", "AG", "AI", "AL", "AM", "AO", "AQ", "AR", "AS", "AT", "AU", "AW", "AX", "AZ",
        "BA", "BB", "BD", "BE", "BF", "BG", "BH", "BI", "BJ", "BL", "BM", "BN", "BO", "BQ", "BR", "BS",
        "BT", "BV", "BW", "BY", "BZ", "CA", "CC", "CD", "CF", "CG", "CH", "CI", "CK", "CL", "CM", "CN",
        "CO", "CR", "CU", "CV", "CW", "CX", "CY", "CZ", "DE", "DJ", "DK", "DM", "DO", "DZ", "EC", "EE",
        "EG", "EH", "ER", "ES", "ET", "FI", "FJ", "FK", "FM", "FO", "FR", "GA", "GB", "GD", "GE", "GF",
        "GG", "GH", "GI", "GL", "GM", "GN", "GP", "GQ", "GR", "GS", "GT", "GU", "GW", "GY", "HK", "HM",
        "HN", "HR", "HT", "HU", "ID", "IE", "IL", "IM", "IN", "IO", "IQ", "IR", "IS", "IT", "JE", "JM",
        "JO", "JP", "KE", "KG", "KH", "KI", "KM", "KN", "KP", "KR", "KW", "KY", "KZ", "LA", "LB", "LC",
        "LI", "LK", "LR", "LS", "LT", "LU", "LV", "LY", "MA", "MC", "MD", "ME", "MF", "MG", "MH", "MK",
        "ML", "MM", "MN", "MO", "MP", "MQ", "MR", "MS", "MT", "MU", "MV", "MW", "MX", "MY", "MZ", "NA",
        "NC", "NE", "NF", "NG", "NI", "NL", "NO", "NP", "NR", "NU", "NZ", "OM", "PA", "PE", "PF", "PG",
        "PH", "PK", "PL", "PM", "PN", "PR", "PS", "PT", "PW", "PY", "QA", "RE", "RO", "RS", "RU", "RW",
        "SA", "SB", "SC", "SD", "SE", "SG", "SH", "SI", "SJ", "SK", "SL", "SM", "SN", "SO", "SR", "SS",
        "ST", "SV", "SX", "SY", "SZ", "TC", "TD", "TF", "TG", "TH", "TJ", "TK", "TL", "TM", "TN", "TO",
        "TR", "TT", "TV", "TW", "TZ", "UA", "UG", "UM", "US", "UY", "UZ", "VA", "VC", "VE", "VG", "VI",
        "VN", "VU", "WF", "WS", "YE", "YT", "ZA", "ZM", "ZW"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Aliases = new Dictionary<string, string>
    {
        ["UK"] = "GB",
        ["USA"] = "US",
        ["GEO"] = "GE",
        ["GBR"] = "GB",
        ["DEU"] = "DE",
        ["FRA"] = "FR",
        ["CAN"] = "CA",
        ["AUS"] = "AU",
        ["IND"] = "IN",
        ["UNITED KINGDOM"] = "GB",
        ["GREAT BRITAIN"] = "GB",
        ["ENGLAND"] = "GB",
        ["SCOTLAND"] = "GB",
        ["WALES"] = "GB",
        ["UNITED STATES"] = "US",
        ["UNITED STATES OF AMERICA"] = "US",
        ["GEORGIA"] = "GE",
        ["SAKARTVELO"] = "GE",
        ["საქართველო"] = "GE",
        ["GERMANY"] = "DE",
        ["DEUTSCHLAND"] = "DE",
        ["FRANCE"] = "FR",
        ["CANADA"] = "CA",
        ["AUSTRALIA"] = "AU",
        ["INDIA"] = "IN",
        ["ARMENIA"] = "AM",
        ["AZERBAIJAN"] = "AZ",
        ["TURKEY"] = "TR",
        ["TÜRKIYE"] = "TR",
        ["TURKIYE"] = "TR",
        ["UKRAINE"] = "UA",
        ["POLAND"] = "PL",
        ["ITALY"] = "IT",
        ["SPAIN"] = "ES",
        ["NETHERLANDS"] = "NL"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    ///     Returns the ISO alpha-2 code for <paramref name="value" /> (a code in any
    ///     case, a common alpha-3 code, or a common English name), or false.
    /// </summary>
    public static bool TryNormalize(string? value, out string iso2)
    {
        iso2 = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var key = value.Trim().ToUpperInvariant();
        if (Iso2.Contains(key))
        {
            iso2 = key;
            return true;
        }

        if (Aliases.TryGetValue(key, out var mapped))
        {
            iso2 = mapped;
            return true;
        }

        return false;
    }
}
