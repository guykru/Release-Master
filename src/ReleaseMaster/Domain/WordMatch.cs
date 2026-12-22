using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

/// <summary>
/// Kommt ein Name als ganzes Wort in einem Text vor (Gross-/Kleinschreibung egal, Buchstaben und Ziffern davor oder
/// danach zählen als Teil eines anderen Wortes)? Der Ausdruck je Name wird einmal gebaut und behalten: Die Ticketlisten
/// prüfen jedes Ticket gegen jede Applikation, und .NET behält von sich aus nur die letzten 15 Ausdrücke.
/// </summary>
public static class WordMatch
{
    private const int MaxCached = 5000;
    private static readonly ConcurrentDictionary<string, Regex> Cache = new(StringComparer.Ordinal);

    public static bool Has(string text, string name)
    {
        if (!Cache.TryGetValue(name, out var re))
        {
            // Namen kommen aus Applikationsliste und Kundenkartei; die Grenze verhindert nur unbegrenztes Wachstum.
            if (Cache.Count >= MaxCached) Cache.Clear();
            re = Cache.GetOrAdd(name, n => new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(n) + @"(?![\p{L}\p{N}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }
        return re.IsMatch(text);
    }
}
