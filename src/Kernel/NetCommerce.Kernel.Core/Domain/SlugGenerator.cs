#nullable enable
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NetCommerce.Kernel.Core.Domain;

/// <summary>
///     Turns a name into the readable part of a URL.
/// </summary>
public static partial class SlugGenerator
{
    /// <summary>Longer names are cut here, so that every slug fits its database column.</summary>
    public const int MaxLength = 120;

    /// <summary>
    ///     The national romanization of Georgian, without its apostrophes. Without it a Georgian
    ///     name has no slug at all, and two Georgian categories collide on the empty one.
    /// </summary>
    private static readonly FrozenDictionary<char, string> Georgian = new Dictionary<char, string>
    {
        ['ა'] = "a", ['ბ'] = "b", ['გ'] = "g", ['დ'] = "d", ['ე'] = "e", ['ვ'] = "v", ['ზ'] = "z",
        ['თ'] = "t", ['ი'] = "i", ['კ'] = "k", ['ლ'] = "l", ['მ'] = "m", ['ნ'] = "n", ['ო'] = "o",
        ['პ'] = "p", ['ჟ'] = "zh", ['რ'] = "r", ['ს'] = "s", ['ტ'] = "t", ['უ'] = "u", ['ფ'] = "p",
        ['ქ'] = "k", ['ღ'] = "gh", ['ყ'] = "q", ['შ'] = "sh", ['ჩ'] = "ch", ['ც'] = "ts",
        ['ძ'] = "dz", ['წ'] = "ts", ['ჭ'] = "ch", ['ხ'] = "kh", ['ჯ'] = "j", ['ჰ'] = "h"
    }.ToFrozenDictionary();

    /// <summary>
    ///     Generates a lowercase, hyphenated slug. Georgian letters are romanized and accents are
    ///     dropped; the result is empty when the text has no letter or digit left.
    /// </summary>
    public static string Generate(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        var slug = Romanize(text.ToLowerInvariant())
            .Replace("&", "and")
            .Replace("'", "")
            .Replace("\"", "")
            .Replace(" ", "-")
            .Replace("_", "-");

        slug = NonAlphanumericRegex().Replace(slug, "");
        slug = MultipleHyphensRegex().Replace(slug, "-");

        slug = slug.Trim('-');
        return slug.Length <= MaxLength ? slug : slug[..MaxLength].TrimEnd('-');
    }

    private static string Romanize(string text)
    {
        var result = new StringBuilder(text.Length);
        // FormD splits "é" into "e" and its accent, so the accent alone can be left out.
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
        {
            if (Georgian.TryGetValue(letter, out var latin))
                result.Append(latin);
            else if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
                result.Append(letter);
        }

        return result.ToString();
    }

    [GeneratedRegex("[^a-z0-9-]")]
    private static partial Regex NonAlphanumericRegex();

    [GeneratedRegex("-+")]
    private static partial Regex MultipleHyphensRegex();
}
