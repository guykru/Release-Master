using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Wie gut ein Heat-Ticket zum Kunden eines Releases passt.</summary>
public enum CustomerFit { Match, Other, Unknown }

/// <summary>
/// Kunde eines Heat-Tickets und die Sicht «alles pro Kunde» (Applikationen, Changes, Incidents, Problems). Der Kunde eines Tickets kommt
/// aus der Spalte Organization (oder Kunde, Firma …); im Heat-Export ist «Customer» die Person und zählt nur, wenn sie zu einer
/// Karteikarte passt. Fehlt jede Spalte, entscheidet eine Applikation im Betreff. Sonst ist das Ticket «ohne Kunde».
/// </summary>
public static class CustomerView
{
    public static readonly string[] OrgCols = ["organization", "organisation", "kunde", "firma", "company", "mandant", "client", "auftraggeber"];
    public static readonly string[] PersonCols = ["customer"];
    private static readonly string[] ClosedWords = ["resolved", "closed", "gelöst", "geschlossen", "erledigt", "fixed", "behoben", "implemented", "completed",
        "umgesetzt", "abgeschlossen", "cancelled", "canceled", "rejected", "abgelehnt", "storniert", "done", "verified"];

    /// <summary>Offen ist alles, was nicht gelöst, geschlossen, umgesetzt oder abgebrochen ist.</summary>
    public static bool IsOpen(string status)
    {
        var s = (status ?? "").Trim().ToLowerInvariant();
        return s.Length == 0 || !ClosedWords.Any(w => s.Contains(w));
    }

    /// <summary>Kundenname des Tickets (Name der Karteikarte, sonst der Text aus Heat); leer, wenn er sich nicht bestimmen lässt.</summary>
    public static string CustomerOf(List<Customer> cards, List<AppRecord> apps, Dictionary<string, string> extra, string subject)
    {
        var org = HeatChangesApi.Pick(extra, OrgCols).Trim();
        if (org.Length > 0) return cards.FirstOrDefault(c => Customers.MatchesHeat(c, org))?.Name ?? org;
        var who = HeatChangesApi.Pick(extra, PersonCols).Trim();
        if (who.Length > 0 && cards.FirstOrDefault(c => Customers.MatchesHeat(c, who)) is { } card) return card.Name;
        var hay = subject + " " + string.Join(" ", extra.Values);
        var app = apps.Where(a => a.Customer.Length > 0 && a.Name.Length >= 4).OrderByDescending(a => a.Name.Length)
            .FirstOrDefault(a => System.Text.RegularExpressions.Regex.IsMatch(hay,
                @"(?<![\p{L}\p{N}])" + System.Text.RegularExpressions.Regex.Escape(a.Name) + @"(?![\p{L}\p{N}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        return app?.Customer ?? "";
    }

    /// <summary>Gehört das Ticket zum Kunden des Release? Ohne Kunde im Release passt alles.</summary>
    public static CustomerFit Fit(string releaseCustomer, Customer? releaseCard, string ticketCustomer)
    {
        if (releaseCustomer.Trim().Length == 0) return CustomerFit.Match;
        if (ticketCustomer.Length == 0) return CustomerFit.Unknown;
        var name = releaseCard?.Name ?? releaseCustomer.Trim();
        return string.Equals(ticketCustomer, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(ticketCustomer, releaseCustomer.Trim(), StringComparison.OrdinalIgnoreCase)
            || releaseCard is not null && Customers.MatchesHeat(releaseCard, ticketCustomer)
            ? CustomerFit.Match : CustomerFit.Other;
    }

    /// <summary>Datum des Tickets (geplant, sonst zuletzt abgeglichen) als yyyy-MM-dd; leer, wenn keines lesbar ist.</summary>
    public static string DateOf(Dictionary<string, string> extra, string fetchedAt)
    {
        var d = Autopilot.ParseDate(HeatChangesApi.Pick(extra, Autopilot.DateCols)) ?? Autopilot.ParseDate(fetchedAt);
        return d?.ToString("yyyy-MM-dd") ?? "";
    }
}
