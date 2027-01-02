using System.Net.Http.Json;
using System.Text.Json;

namespace ReleaseMaster.Tests;

/// <summary>Kurze Wege für Tests, die einen ganzen Ablauf brauchen.</summary>
public static class Flow
{
    /// <summary>Bestätigt einen wartenden Antrag an einem Benutzer mit den Werten, die die Benutzerliste anzeigt (wie die Oberfläche).</summary>
    public static async Task<HttpResponseMessage> ConfirmUser(HttpClient c, long uid)
    {
        var users = await c.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/users");
        var u = users.EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == uid);
        return await c.PostAsJsonAsync($"/api/users/{uid}/confirm", new { roles = u.GetProperty("pendingRoles").EnumerateArray().Select(x => x.GetString()).ToArray(), change = u.GetProperty("pendingChange").GetString() });
    }

    /// <summary>Bestätigt die wartende Freigaberegel mit dem angezeigten Wert.</summary>
    public static async Task<HttpResponseMessage> ConfirmAuthorRule(HttpClient c)
    {
        var r = await c.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/settings/author-rule");
        return await c.PostAsJsonAsync("/api/settings/author-rule/confirm", new { value = r.GetProperty("pending").GetString() });
    }

    /// <summary>Gibt einen Eintrag frei, mit der Revision, die gerade gilt (wie die Oberfläche).</summary>
    public static async Task<HttpResponseMessage> Approve(this HttpClient c, long eid, string? reason = null)
    {
        var rev = (await c.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}")).GetProperty("rev").GetInt64();
        return await c.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben", reason, rev });
    }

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

    /// <summary>Legt ein Release an. Das Standarddatum 19.12.2026 liegt vier Tage nach dem «Heute» der Tests (TestClock).</summary>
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
        (await approver.Approve(eid)).EnsureSuccessStatusCode();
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
