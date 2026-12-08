using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Kurze Wege für Tests, die einen ganzen Ablauf brauchen.</summary>
public static class Flow
{
    public static async Task<long> Id(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    public static object Complete(string title = "TLS 1.3", string risk = "Hoch") => new
    {
        category = "Sicherheit", title, description = "Alte Protokolle aus", reference = "CHG-" + Math.Abs(title.GetHashCode() % 100000),
        owner = "S. Brunner", testEvidence = "Protokoll Testumgebung", rollback = "Getestet",
        impactLevel = risk == "Hoch" ? "Hoch" : "Gering", downtime = risk == "Hoch" ? "Über 30 Minuten" : "Keine",
        textBusiness = "Sicherere Verbindungen.", textTech = "TLS 1.2 wird abgelehnt.", textMgmt = "Sicherheit auf aktuellem Stand.",
    };

    public static Task<long> Release(HttpClient author, string name, string planned = "2026-12-19", string customer = "Musterbank AG") =>
        Id(author.PostAsJsonAsync("/api/releases", new { name, customer, planned }).Result);

    public static Task<long> Entry(HttpClient author, long rid, object? body = null) =>
        Id(author.PostAsJsonAsync($"/api/releases/{rid}/entries", body ?? Complete()).Result);

    /// <summary>Release mit einem vollständigen, freigegebenen Eintrag. Gibt Release-Id und den Freigeber zurück.</summary>
    public static async Task<(long Rid, HttpClient Approver)> ReadyRelease(AppFactory app, string name, string planned = "2026-12-19")
    {
        var admin = app.Admin();
        var rid = await Release(admin, name, planned);
        var eid = await Entry(admin, rid);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        var approver = app.As("freigeber", "Prüfer", "Freigeber");
        (await approver.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();
        return (rid, approver);
    }

    public static async Task<(long Rid, HttpClient Approver)> SealedRelease(AppFactory app, string name)
    {
        var (rid, approver) = await ReadyRelease(app, name);
        var r = await approver.PostAsync($"/api/releases/{rid}/approve", null);
        if (!r.IsSuccessStatusCode) throw new Exception(await r.Content.ReadAsStringAsync());
        return (rid, approver);
    }
}
