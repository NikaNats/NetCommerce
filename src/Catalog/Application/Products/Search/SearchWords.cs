#nullable enable
using System.Text;

namespace NetCommerce.Catalog.Application.Products.Search;

/// <summary>
///     Turns what a shopper types into the spellings a product may use. The same item can be
///     searched as "ყურსასმენი", "ყურსასმენები", "yursasmeni" or "headphones".
/// </summary>
public static class SearchWords
{
    private const int MaxWords = 6;
    private const int MaxWordLength = 40;
    private const int MaxSpellings = 32;

    /// <summary>Longest first, so that "sh" is not read as "s" and "h".</summary>
    private static readonly (string Latin, string[] Georgian)[] Letters =
    [
        ("sh", ["შ"]), ("ch", ["ჩ", "ჭ"]), ("ts", ["ც", "წ"]), ("dz", ["ძ"]), ("zh", ["ჟ"]),
        ("gh", ["ღ"]), ("kh", ["ხ"]),
        ("a", ["ა"]), ("b", ["ბ"]), ("c", ["ც"]), ("d", ["დ"]), ("e", ["ე"]), ("f", ["ფ"]),
        ("g", ["გ"]), ("h", ["ჰ"]), ("i", ["ი"]), ("j", ["ჯ"]), ("k", ["კ", "ქ"]), ("l", ["ლ"]),
        ("m", ["მ"]), ("n", ["ნ"]), ("o", ["ო"]), ("p", ["პ", "ფ"]), ("q", ["ქ", "ყ"]), ("r", ["რ"]),
        ("s", ["ს"]), ("t", ["ტ", "თ"]), ("u", ["უ"]), ("v", ["ვ"]), ("w", ["წ"]), ("x", ["ხ"]),
        ("y", ["ყ"]), ("z", ["ზ"])
    ];

    /// <summary>Case and plural endings, longest first. What remains is contained in every form.</summary>
    private static readonly string[] GeorgianEndings =
        ["ებისთვის", "ისთვის", "ებით", "ების", "ებში", "ებზე", "ებს", "ები", "ის", "ით", "ი", "ა", "ე"];

    private static readonly string[][] Synonyms =
    [
        ["ყურსასმენი", "headphone", "headset", "earphone", "earbud"],
        ["ლეპტოპი", "ნოუთბუქი", "laptop", "notebook"],
        ["ტელეფონი", "სმარტფონი", "მობილური", "smartphone", "phone"],
        ["მაგიდა", "table", "desk"],
        ["სკამი", "სავარძელი", "chair", "armchair"],
        ["სანათი", "ნათურა", "ლამპა", "lamp"],
        ["ფინჯანი", "ჭიქა", "cup", "mug"],
        ["ჩანთა", "bag", "backpack"],
        ["საათი", "watch", "clock"],
        ["დივანი", "sofa", "couch"],
        ["თარო", "shelf"],
        ["ბალიში", "pillow", "cushion"],
        ["კლავიატურა", "keyboard"],
        ["მაუსი", "mouse"],
        ["მონიტორი", "ეკრანი", "monitor"]
    ];

    private static readonly Dictionary<string, string[]> SynonymsByStem = Synonyms
        .Select(group => group.Select(Stem).ToArray())
        .SelectMany(group => group.Select(stem => (stem, group)))
        .ToDictionary(entry => entry.stem, entry => entry.group);

    /// <summary>
    ///     One entry per typed word, each with the lower-case spellings to look for. A product
    ///     matches when every word is found in at least one spelling.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Expand(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.ToLowerInvariant()
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Take(MaxWords)
                .Select(word => SpellingsOf(word.Length > MaxWordLength ? word[..MaxWordLength] : word))
                .ToList();

    private static List<string> SpellingsOf(string word)
    {
        var stems = Transliterate(word).Prepend(word).Select(Stem).Distinct().ToList();
        var synonyms = stems.SelectMany(stem => SynonymsByStem.GetValueOrDefault(stem) ?? []);
        return stems.Concat(synonyms).Distinct().ToList();
    }

    /// <summary>
    ///     Latin letters stand for several Georgian ones ("t" is ტ or თ), so a word has several
    ///     readings. A word with a character outside a-z (a SKU, a number) has none.
    /// </summary>
    private static List<string> Transliterate(string word)
    {
        List<StringBuilder> readings = [new()];
        for (var at = 0; at < word.Length;)
        {
            var (latin, georgian) = Letters.FirstOrDefault(letter =>
                string.CompareOrdinal(word, at, letter.Latin, 0, letter.Latin.Length) == 0);
            if (latin is null) return [];

            var choices = readings.Count * georgian.Length > MaxSpellings ? georgian[..1] : georgian;
            readings = choices
                .SelectMany(letter => readings.Select(reading => new StringBuilder().Append(reading).Append(letter)))
                .ToList();
            at += latin.Length;
        }

        return readings.ConvertAll(reading => reading.ToString());
    }

    private static string Stem(string word)
    {
        if (word.Length == 0) return word;
        if (word[^1] is >= 'ა' and <= 'ჰ')
        {
            var ending = Array.Find(GeorgianEndings, e =>
                word.EndsWith(e, StringComparison.Ordinal) && word.Length - e.Length >= 3);
            return ending is null ? word : word[..^ending.Length];
        }

        return word.Length > 4 && word[^1] == 's' && word[^2] != 's' ? word[..^1] : word;
    }
}
