using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// «Alles pro Kunde»: Applikationen, Changes, Incidents und Problems in einer Liste, jeweils mit dem Kunden. Nur lesend, für alle
/// angemeldeten Personen. Der Kunde eines Heat-Tickets kommt aus seiner Spalte Organization (siehe <see cref="CustomerView"/>).
/// </summary>
public static class CustomerViewApi
{
    private static string AppState(string state) => state switch
    {
        Rollouts.Open => "Update offen", Rollouts.Planned => "Eingeplant", Rollouts.Later => "Verschoben", Rollouts.Skipped => "Ausgelassen",
        Rollouts.Held => "Gesperrt", Rollouts.Retired => "Ausser Betrieb", Rollouts.Current => "Aktuell", _ => "Aktiv",
    };

    /// <summary>Tag eines ISO-Zeitstempels in Ortszeit (wie auf der Applikationsseite), sonst leer.</summary>
    public static string LocalDay(string iso) =>
        DateTime.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var d)
            ? (d.Kind == DateTimeKind.Utc ? d.ToLocalTime() : d).ToString("yyyy-MM-dd") : "";

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/customer-view", (Db db) =>
        {
            var cards = Customers.All(db);
            var apps = Apps.All(db);
            var items = new List<object>();
            var cells = Rollouts.Cells(db).ToDictionary(c => c.AppId);
            foreach (var a in apps)
            {
                cells.TryGetValue(a.Id, out var cell);
                var state = cell?.State ?? "";
                var version = a.F.GetValueOrDefault("version", "");
                items.Add(new
                {
                    type = "App", nr = "", title = a.Name + (version.Length > 0 ? " " + version : ""), original = a.Name,
                    status = AppState(state), date = cell?.ReleasePlanned is { Length: > 0 } planned ? planned : LocalDay(a.VersionAt), customer = a.Customer.Trim(),
                    open = state is Rollouts.Open or Rollouts.Later, id = a.Id,
                });
            }
            foreach (var (kind, type, prefix) in new[] { ("changes", "Change", ""), ("incidents", "Incident", "INC "), ("problems", "Problem", "PRB ") })
                foreach (var t in HeatChangesApi.Tickets(db, kind))
                    items.Add(new
                    {
                        type, nr = prefix + t.Number, title = t.Title, original = t.Original, status = t.Status, date = CustomerView.DateOf(t.Extra, t.FetchedAt),
                        customer = CustomerView.CustomerOf(cards, apps, t.Extra, t.Original), open = CustomerView.IsOpen(t.Status), id = 0L,
                    });
            var releases = db.Query("SELECT id, name, customer, planned FROM releases WHERE archived_at='' AND status<>'Freigegeben' AND planned<>'' ORDER BY planned, id",
                r => new { id = r.GetInt64(0), name = r.GetString(1), customer = r.GetString(2).Trim(), planned = r.GetString(3) });
            return Results.Ok(new { customers = cards.Select(c => c.Name), items, releases });
        });
    }
}
