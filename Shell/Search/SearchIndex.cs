using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FancyEngine;

/// <summary>Pro Zeichen eine Kandidatenliste. Für die Suche genügt die kürzeste der Listen.</summary>
internal sealed class SearchIndex<T>
{
    readonly Dictionary<char, List<(string Key, T Item)>> buckets = new();
    public SearchIndex(IEnumerable<T> items, Func<T,string> title)
    {
        foreach (T item in items)
        {
            string key = Normalize(title(item));
            foreach (char ch in key.Distinct())
            {
                if (!buckets.TryGetValue(ch, out var matches)) buckets[ch] = matches = new();
                matches.Add((key, item));
            }
        }
    }

    public IEnumerable<T> Find(string query)
    {
        string key = Normalize(query.Trim());
        List<(string Key, T Item)>? candidates = null;
        foreach (char ch in key)
        {
            if (!buckets.TryGetValue(ch, out var matches)) return [];
            if (candidates == null || candidates.Count > matches.Count) candidates = matches;
        }
        if (candidates == null) return [];
        return candidates.Select(x => (x.Key, x.Item, Pos: x.Key.IndexOf(key, StringComparison.Ordinal)))
            .Where(x => x.Pos >= 0)
            .OrderBy(x => x.Key == key ? 0 : x.Pos == 0 ? 1 : !char.IsLetterOrDigit(x.Key[x.Pos - 1]) ? 2 : 3)
            .ThenBy(x => x.Key.Length).Select(x => x.Item);
    }

    static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
}
