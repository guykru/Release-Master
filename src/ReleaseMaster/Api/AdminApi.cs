using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record RuleIn(string? Value);
/// <summary>Die Werte, die die bestätigende Person gesehen hat. Weicht der Antrag inzwischen ab, gilt die Bestätigung nicht.</summary>
/// <summary>Der angezeigte Antrag (Rollen und Änderung), den die bestätigende Person gesehen hat.</summary>
public sealed record UserConfirmIn(string[]? Roles, string? Change);
public sealed record AuthConfirmIn(Dictionary<string, string>? Values);
public sealed record UserIn(string? Login, string? Display, string[]? Roles, string? Password, bool? Active, string? Email = null);

/// <summary>Beantragte Änderung an den Anmelde-Einstellungen, die eine zweite administrierende Person bestätigt.</summary>
public static class AuthPending
{
    public static readonly HashSet<string> Keys = new(StringComparer.Ordinal) { "Auth:Mode", "Auth:AdminGroup", "Auth:Oidc:Authority", "Auth:Oidc:ClientId" };
    public const string Key = "Auth:Pending";
    public const string ByKey = "Auth:PendingBy";

    public static (Dictionary<string, string>? Values, string By) Get(Db db)
    {
        var json = AuthorRule.Get(db, Key);
        if (string.IsNullOrEmpty(json)) return (null, "");
        Dictionary<string, string>? values;
        try { values = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (System.Text.Json.JsonException) { values = null; }
        values = values?.Where(x => Keys.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
        return (values is { Count: > 0 } ? values : null, AuthorRule.Get(db, ByKey) ?? "");
    }
}

public static class AdminApi
{
    /// <summary>Einstellungen mit Vorgabewert. Werte aus config.json sind Startwerte, Änderungen liegen in der Datenbank.</summary>
    public static readonly (string Key, string Default)[] Settings =
    [
        ("General:Company", ""), ("General:Language", "Deutsch (Schweiz)"), (AppClock.SettingKey, AppClock.DefaultZone),
        ("Auth:Mode", AuthModes.Local), ("Auth:AdminGroup", ""), (PasswordResets.MailSetting, "aus"), ("Auth:Oidc:Authority", ""), ("Auth:Oidc:ClientId", ""),
        
        ("Import:Sure", "90"), ("Import:Check", "60"),
        ("Archive:Years", "10"), ("Archive:Format", "PDF/A mit eingebetteter Schrift, zusätzlich JSON und HTML"),
        ("Calendar:MaintenanceDays", "Sa"), ("General:BaseUrl", ""),
        ("Mail:Host", ""), ("Mail:Port", "25"), ("Mail:Ssl", "nein"), ("Mail:From", ""), ("Mail:PickupDirectory", ""),
        ("Assistant:Provider", AssistantProviders.Local), ("Assistant:Url", ""), ("Assistant:Model", ""), ("Assistant:OpenAIOrg", ""), ("Assistant:Import", "aus"),
        (AiHelp.SettingKey, AiHelp.DefaultSetting), (VersionTakeover.AutoSetting, "aus"),
        (Notify.ReviewMail, "aus"), (Notify.Digest, "aus"), (Notify.DigestTime, "07:00"), (Notify.Teams, ""),
    ];

    /// <summary>Aktueller Wert einer Einstellung: zuerst Datenbank, dann Konfiguration, dann Vorgabe.</summary>
    /// <summary>Was im Audit-Trail steht: Geheimnisse wie die Teams-Adresse (Signatur in der Adresse) nie im Klartext, nur ihr Host.</summary>
    public static string AuditValue(string key, string value)
    {
        if (key != Notify.Teams) return value;
        if (value.Trim().Length == 0) return "(leer)";
        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u) ? $"(gesetzt, {u.Host})" : "(gesetzt)";
    }

    public static string Setting(Db db, IConfiguration cfg, string key) =>
        db.Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), key).FirstOrDefault()
        ?? cfg[key] ?? Settings.FirstOrDefault(s => s.Key == key).Default ?? "";

    /// <summary>Prüft die Einrichtung des Assistenten. Private Konten sind nicht vorgesehen: Claude und OpenAI nur über
    /// die festen Adressen der Anbieter, OpenAI nur mit der Organisations-ID der Firma, Azure nur über Azure-Adressen.</summary>
    private static string? AssistantProblem(Dictionary<string, string> values, Db db, IConfiguration cfg)
    {
        if (!values.Keys.Any(k => k.StartsWith("Assistant:", StringComparison.Ordinal))) return null;
        string Now(string k) => (values.TryGetValue(k, out var v) ? v : Setting(db, cfg, k)).Trim();
        var provider = Now("Assistant:Provider");
        if (!AssistantProviders.All.Contains(provider)) return "Unbekannter Anbieter für den Assistenten";
        var url = Now("Assistant:Url");
        if (provider == AssistantProviders.Local && url.Length > 0
            && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"))
            return "Die Adresse des Servers muss mit http:// oder https:// beginnen.";
        if (provider == AssistantProviders.Local && url.Length > 0 && System.Net.IPAddress.TryParse(new Uri(url).Host.Trim('[', ']'), out var ip) && !NetGuard.IsInternal(ip))
            return "Der Anbieter «Lokal» ist für Server im eigenen Netz. Für Anbieter im Internet bitte Claude, Azure OpenAI oder OpenAI wählen.";
        if (provider == AssistantProviders.Azure && url.Length > 0 && !AssistantProviders.IsAzureHost(url))
            return "Die Adresse muss die Ihrer Azure-OpenAI-Ressource sein, z. B. https://firma.openai.azure.com.";
        var org = Now("Assistant:OpenAIOrg");
        if (provider == AssistantProviders.OpenAI && org.Length > 0 && !org.StartsWith("org-", StringComparison.Ordinal))
            return "Die Organisations-ID von OpenAI beginnt mit org-.";
        return null;
    }

    private static void SetValue(Db.Tx tx, string key, string value) =>
        tx.SetSetting(key, value);

    public const int ImportMaxBytes = 20 * 1024 * 1024;

    public static void Map(WebApplication app, string dataDir)
    {
        var state = app.Services.GetRequiredService<AuthState>();

        app.MapPost("/api/import", async (string? name, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest("Dateiname fehlt");
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = ImportMaxBytes;
            using var ms = new MemoryStream();
            try { await ctx.Request.Body.CopyToAsync(ms); }
            catch (BadHttpRequestException) { return Results.BadRequest("Die Datei ist grösser als 20 MB."); }
            if (ms.Length == 0) return Results.BadRequest("Die Datei ist leer.");
            ms.Position = 0;
            try
            {
                var list = Importer.Read(Path.GetFileName(name), ms);
                return Results.Ok(list.Select(c => new { c.Category, c.Title, c.Description, c.Reference, c.Source, c.Confidence, c.Level }));
            }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).RequireAuthorization(Roles.Author);

        app.MapGet("/api/settings", (Db db, IConfiguration cfg) =>
        {
            var stored = db.Query("SELECT key, value FROM settings", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);
            return Settings.Select(s => new
            {
                key = s.Key,
                value = stored.TryGetValue(s.Key, out var v) ? v : cfg[s.Key] ?? s.Default,
                source = stored.ContainsKey(s.Key) ? "App" : cfg[s.Key] is not null ? "Setup" : "Vorgabe",
                active = s.Key != "Auth:Mode" || (stored.GetValueOrDefault(s.Key) ?? cfg[s.Key] ?? s.Default).Equals(state.Mode, StringComparison.OrdinalIgnoreCase),
            });
        }).RequireAuthorization(Roles.Admin);

        app.MapPut("/api/settings", (Dictionary<string, string?> input, ClaimsPrincipal u, Db db, IConfiguration cfg) =>
        {
            if (input.Any(x => x.Value is null)) return Results.BadRequest("Ein Wert fehlt");
            var values = input.ToDictionary(x => x.Key, x => x.Value!);
            foreach (var (k, v) in values)
            {
                if (!Settings.Any(s => s.Key == k)) return Results.BadRequest($"Unbekannte Einstellung {k}");
                // Adressen von Teams-Workflows sind lang (mit Signatur), darum dort mehr Platz.
                if (v.Length > (k == Notify.Teams ? 2000 : Limits.Reference)) return Results.BadRequest($"Wert für {k} ist zu lang");
                if (k is Notify.ReviewMail or Notify.Digest && v is not ("an" or "aus")) return Results.BadRequest(k + " ist an oder aus");
                if (k == Notify.DigestTime && !Notify.ValidTime(v)) return Results.BadRequest("Uhrzeit der Zusammenfassung im Format HH:MM, z. B. 07:00");
                if (k == Notify.Teams && Notify.TeamsProblem(v) is { } teamsProblem) return Results.BadRequest(teamsProblem);
                if (k == "Auth:Mode" && !AuthModes.All.Contains(v)) return Results.BadRequest("Unbekannte Anmeldeart");
                if (k == "Assistant:Import" && v is not ("an" or "aus")) return Results.BadRequest("Assistant:Import ist an oder aus");
                if (k == VersionTakeover.AutoSetting && v is not ("an" or "aus")) return Results.BadRequest(VersionTakeover.AutoSetting + " ist an oder aus");
                if (k == PasswordResets.MailSetting && v is not ("an" or "aus")) return Results.BadRequest(PasswordResets.MailSetting + " ist an oder aus");
                if (k == AiHelp.SettingKey && v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(x => !AiHelp.All.Contains(x)))
                    return Results.BadRequest("Unbekannte KI-Hilfe. Erlaubt: " + string.Join(", ", AiHelp.All));
                // Nur neue Werte prüfen: Ohne Sprachdaten (z. B. Windows Server 2016) kennt das System «Europe/Zurich» nicht,
                // speichern muss trotzdem gehen; die Uhr nimmt dann die Zeitzone des Servers.
                if (k == AppClock.SettingKey && v != Setting(db, cfg, k) && AppClock.Find(v) is null)
                    return Results.BadRequest($"Unbekannte Zeitzone «{v}». Beispiel: {AppClock.DefaultZone}");
                if (k is "Import:Sure" or "Import:Check" or "Archive:Years" or "Mail:Port" && !int.TryParse(v, out _))
                    return Results.BadRequest($"{k} muss eine Zahl sein");
            }
            if (values.Keys.Any(k => k.StartsWith("Auth:", StringComparison.Ordinal)) && AuthChangeProblem(values, db, cfg) is { } problem)
                return Results.BadRequest(problem);
            if (AssistantProblem(values, db, cfg) is { } assistantProblem) return Results.BadRequest(assistantProblem);
            // Anzeigenamen wie «Claude Opus 5.5» als genaue Kennung speichern, sonst antwortet der Anbieter mit 404.
            if (values.TryGetValue("Assistant:Model", out var model))
                values["Assistant:Model"] = AssistantModels.Normalize(
                    values.TryGetValue("Assistant:Provider", out var prov) ? prov : Setting(db, cfg, "Assistant:Provider").Trim(), model);
            if (values.TryGetValue("Mail:PickupDirectory", out var pickup)
                && SharePaths.Problem(pickup.Trim(), cfg, Setting(db, cfg, "Mail:PickupDirectory"), cfg["Mail:PickupDirectory"]) is { } shareProblem)
                return Results.BadRequest(shareProblem);
            // Anmelde-Einstellungen entscheiden, wer Administrator wird (AD-Gruppe) und wem die App glaubt (OIDC-Aussteller).
            // Wie bei Rollen und Freigaberegel gilt eine Änderung erst mit einer zweiten administrierenden Person.
            var me = u.Login();
            var auth = values.Where(x => AuthPending.Keys.Contains(x.Key) && x.Value != Setting(db, cfg, x.Key)).ToDictionary(x => x.Key, x => x.Value);
            var authPending = auth.Count > 0 && OtherAdminExists(db, me);
            if (authPending) foreach (var k in auth.Keys) values.Remove(k);
            if (values.TryGetValue("General:BaseUrl", out var baseUrl) && baseUrl.Length > 0
                && !(Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed) && parsed.Scheme is "http" or "https"))
                return Results.BadRequest("Die Adresse muss mit http:// oder https:// beginnen.");
            db.Write(tx =>
            {
                foreach (var (k, v) in values)
                {
                    tx.SetSetting(k, v);
                    tx.Audit(me, "Einstellung geändert", $"{k} = {AuditValue(k, v)}");
                }
                if (authPending)
                {
                    tx.SetSetting(AuthPending.Key, System.Text.Json.JsonSerializer.Serialize(auth));
                    tx.SetSetting(AuthPending.ByKey, me);
                    tx.Audit(me, "Anmelde-Einstellung beantragt", string.Join(", ", auth.Select(x => $"{x.Key} = {x.Value}")) + ", wartet auf eine zweite administrierende Person");
                }
                return 0;
            });
            // Die Demo-Datenbank hat eigene Einstellungen; die Uhr der App folgt nur der echten.
            if (!db.IsDemo && values.TryGetValue(AppClock.SettingKey, out var tz)) AppClock.Use(tz);
            return Results.Ok(new { restartNeeded = values.ContainsKey("Auth:Mode") && values["Auth:Mode"] != state.Mode, pending = authPending });
        }).RequireAuthorization(Roles.Admin);

        app.MapGet("/api/settings/auth-pending", (Db db) =>
        {
            var (values, by) = AuthPending.Get(db);
            return Results.Ok(new { values, by });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/settings/auth-pending/confirm", (AuthConfirmIn? input, ClaimsPrincipal u, Db db, IConfiguration cfg) =>
        {
            var me = u.Login();
            var json = AuthorRule.Get(db, AuthPending.Key);
            var (values, by) = AuthPending.Get(db);
            if (values is null) return Http.Fail(409, "Es wartet keine Änderung auf Bestätigung.");
            if (by.Equals(me, StringComparison.OrdinalIgnoreCase)) return Http.Fail(403, "Bestätigen muss eine andere administrierende Person.");
            // Bestätigt wird genau das, was angezeigt wurde: Hat die beantragende Person den Antrag inzwischen geändert, zuerst neu ansehen.
            if (input?.Values is not { } seen || seen.Count != values.Count || values.Any(x => !seen.TryGetValue(x.Key, out var s) || s != x.Value))
                return Http.Fail(409, "Der Antrag hat sich geändert. Bitte die Seite neu laden und die aktuellen Werte prüfen.");
            if (AuthChangeProblem(values, db, cfg) is { } problem) return Http.Fail(409, problem);
            var changed = db.Write(tx =>
            {
                // In derselben Transaktion nochmals: Zwischen Lesen und Schreiben darf der Antrag nicht ausgetauscht werden.
                if (tx.Scalar("SELECT value FROM settings WHERE key=$a", AuthPending.Key) as string != json) return true;
                foreach (var (k, v) in values) tx.SetSetting(k, v);
                tx.Exec("DELETE FROM settings WHERE key IN ($a,$b)", AuthPending.Key, AuthPending.ByKey);
                tx.Audit(me, "Anmelde-Einstellung geändert", string.Join(", ", values.Select(x => $"{x.Key} = {x.Value}")) + $", beantragt von {by}, bestätigt von {me}");
                return false;
            });
            if (changed) return Http.Fail(409, "Der Antrag hat sich geändert. Bitte die Seite neu laden und die aktuellen Werte prüfen.");
            return Results.Ok(new { restartNeeded = values.TryGetValue("Auth:Mode", out var m) && m != state.Mode });
        }).RequireAuthorization(Roles.Admin);

        // Verwerfen darf jede administrierende Person, auch die beantragende.
        app.MapDelete("/api/settings/auth-pending", (ClaimsPrincipal u, Db db) =>
        {
            var (values, by) = AuthPending.Get(db);
            if (values is null) return Http.Fail(409, "Es wartet keine Änderung auf Bestätigung.");
            db.Write(tx =>
            {
                tx.Exec("DELETE FROM settings WHERE key IN ($a,$b)", AuthPending.Key, AuthPending.ByKey);
                tx.Audit(u.Login(), "Anmelde-Einstellung verworfen", string.Join(", ", values.Select(x => $"{x.Key} = {x.Value}")) + $", beantragt von {by}");
                return 0;
            });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // ---------- Freigabe: Regel für Mitautoren ----------
        app.MapGet("/api/settings/author-rule", (Db db) => new
        {
            value = AuthorRule.Current(db),
            pending = AuthorRule.Get(db, AuthorRule.PendingKey) ?? "",
            pendingBy = AuthorRule.Get(db, AuthorRule.PendingByKey) ?? "",
        }).RequireAuthorization(Roles.Admin);

        app.MapPut("/api/settings/author-rule", (RuleIn input, ClaimsPrincipal u, Db db) =>
        {
            var value = input.Value ?? "";
            if (!AuthorRule.All.Contains(value)) return Results.BadRequest("Unbekannte Regel. Erlaubt: " + string.Join(", ", AuthorRule.All));
            var me = u.Login();
            var cur = AuthorRule.Current(db);
            var pending = AuthorRule.Level(value) < AuthorRule.Level(cur) && OtherAdminExists(db, me);
            db.Write(tx =>
            {
                tx.Exec("DELETE FROM settings WHERE key IN ($a,$b)", AuthorRule.PendingKey, AuthorRule.PendingByKey);
                if (pending)
                {
                    SetValue(tx, AuthorRule.PendingKey, value);
                    SetValue(tx, AuthorRule.PendingByKey, me);
                    tx.Audit(me, "Freigaberegel Änderung beantragt", $"{cur} → {value}, wartet auf eine zweite administrierende Person");
                }
                else
                {
                    SetValue(tx, AuthorRule.Key, value);
                    tx.Audit(me, "Freigaberegel geändert", $"{cur} → {value}");
                }
                return 0;
            });
            return Results.Ok(new { pending, value = pending ? cur : value });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/settings/author-rule/confirm", (RuleIn? input, ClaimsPrincipal u, Db db) =>
        {
            var me = u.Login();
            var value = AuthorRule.Get(db, AuthorRule.PendingKey);
            var by = AuthorRule.Get(db, AuthorRule.PendingByKey) ?? "";
            if (string.IsNullOrEmpty(value)) return Http.Fail(409, "Es wartet keine Änderung auf Bestätigung.");
            if (by.Equals(me, StringComparison.OrdinalIgnoreCase)) return Http.Fail(403, "Bestätigen muss eine andere administrierende Person.");
            // Bestätigt wird genau der angezeigte Wert.
            if (input?.Value != value) return Http.Fail(409, Changed);
            var cur = AuthorRule.Current(db);
            var swapped = db.Write(tx =>
            {
                if (tx.Scalar("SELECT value FROM settings WHERE key=$a", AuthorRule.PendingKey) as string != value
                    || tx.Scalar("SELECT value FROM settings WHERE key=$a", AuthorRule.PendingByKey) as string != by) return true;
                SetValue(tx, AuthorRule.Key, value);
                tx.Exec("DELETE FROM settings WHERE key IN ($a,$b)", AuthorRule.PendingKey, AuthorRule.PendingByKey);
                tx.Audit(me, "Freigaberegel geändert", $"{cur} → {value}, beantragt von {by}, bestätigt von {me}");
                return false;
            });
            if (swapped) return Http.Fail(409, Changed);
            return Results.Ok(new { value });
        }).RequireAuthorization(Roles.Admin);

        // ---------- Arbeitsweise: voller Ablauf oder einfacher Modus ----------
        // Welche Funktionen genutzt werden, aus dem Audit-Trail (Einstellungen › Nutzung).
        app.MapGet("/api/admin/usage", (int? days, Db db) =>
        {
            var d = Math.Clamp(days ?? 90, 7, 3650);
            return Results.Ok(new { days = d, features = Usage.For(db, d) });
        }).RequireAuthorization(Roles.Admin);

        app.MapGet("/api/settings/workflow", (Db db) => new
        {
            value = Workflow.Current(db),
            pending = AuthorRule.Get(db, Workflow.PendingKey) ?? "",
            pendingBy = AuthorRule.Get(db, Workflow.PendingByKey) ?? "",
            running = db.Query(
                "SELECT r.name FROM releases r WHERE r.archived_at='' AND r.status<>$a AND EXISTS (SELECT 1 FROM entries e WHERE e.release_id=r.id AND e.status<>$b) ORDER BY r.planned",
                x => x.GetString(0), Statuses.Approved, Statuses.Draft),
        }).RequireAuthorization(Roles.Admin);

        app.MapPut("/api/settings/workflow", (RuleIn input, ClaimsPrincipal u, Db db) =>
        {
            var value = input.Value ?? "";
            if (!Workflow.All.Contains(value)) return Results.BadRequest("Unbekannte Arbeitsweise. Erlaubt: " + string.Join(", ", Workflow.All));
            var me = u.Login();
            var cur = Workflow.Current(db);
            var pending = value == Workflow.Simple && cur != Workflow.Simple && OtherAdminExists(db, me);
            db.Write(tx =>
            {
                tx.Exec("DELETE FROM settings WHERE key IN ($a,$b)", Workflow.PendingKey, Workflow.PendingByKey);
                if (pending)
                {
                    SetValue(tx, Workflow.PendingKey, value);
                    SetValue(tx, Workflow.PendingByKey, me);
                    tx.Audit(me, "Arbeitsweise Änderung beantragt", $"{cur} → {value}, wartet auf eine zweite administrierende Person");
                }
                else if (value != cur)
                {
                    SetValue(tx, Workflow.Key, value);
                    tx.Audit(me, "Arbeitsweise geändert", $"{cur} → {value}");
                    // Zurück im vollen Ablauf: Was nur im einfachen Modus veröffentlicht wurde, ist nicht freigegeben.
                    // Laufende Releases gehen darum zurück in Arbeit und durchlaufen Gates und Vier-Augen-Freigabe.
                    // Versiegelte Fassungen und PDFs bleiben im Archiv.
                    if (value == Workflow.Full)
                    {
                        var reopen = tx.Read(
                            "SELECT r.id, r.name, (SELECT content FROM seals s WHERE s.release_id=r.id ORDER BY s.id DESC LIMIT 1) FROM releases r WHERE r.status=$a AND r.archived_at='' AND r.live_state=''",
                            x => (Id: x.GetInt64(0), Name: x.GetString(1), Content: x.IsDBNull(2) ? null : x.GetString(2)), Statuses.Approved)
                            .Where(x => x.Content is not null && Seal.Parse(x.Content).Simple).ToList();
                        foreach (var x in reopen) tx.Exec("UPDATE releases SET status=$a WHERE id=$b", Statuses.Draft, x.Id);
                        if (reopen.Count > 0)
                            tx.Audit(me, "Releases zurück in Arbeit", $"{reopen.Count} im einfachen Modus veröffentlicht, im vollen Ablauf noch nicht freigegeben: {string.Join(", ", reopen.Select(x => x.Name).Take(20))}");
                    }
                }
                return 0;
            });
            return Results.Ok(new { pending, value = pending ? cur : value });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/settings/workflow/confirm", (RuleIn? input, ClaimsPrincipal u, Db db) =>
        {
            var me = u.Login();
            var value = AuthorRule.Get(db, Workflow.PendingKey);
            var by = AuthorRule.Get(db, Workflow.PendingByKey) ?? "";
            if (string.IsNullOrEmpty(value)) return Http.Fail(409, "Es wartet keine Änderung auf Bestätigung.");
            if (by.Equals(me, StringComparison.OrdinalIgnoreCase)) return Http.Fail(403, "Bestätigen muss eine andere administrierende Person.");
            // Bestätigt wird genau der angezeigte Wert.
            if (input?.Value != value) return Http.Fail(409, Changed);
            var cur = Workflow.Current(db);
            var swapped = db.Write(tx =>
            {
                // In derselben Transaktion nochmals: Ein inzwischen zurückgezogener oder ersetzter Antrag gilt nicht.
                if (tx.Scalar("SELECT value FROM settings WHERE key=$a", Workflow.PendingKey) as string != value
                    || tx.Scalar("SELECT value FROM settings WHERE key=$a", Workflow.PendingByKey) as string != by) return true;
                SetValue(tx, Workflow.Key, value);
                tx.Exec("DELETE FROM settings WHERE key IN ($a,$b)", Workflow.PendingKey, Workflow.PendingByKey);
                tx.Audit(me, "Arbeitsweise geändert", $"{cur} → {value}, beantragt von {by}, bestätigt von {me}");
                return false;
            });
            if (swapped) return Http.Fail(409, Changed);
            return Results.Ok(new { value });
        }).RequireAuthorization(Roles.Admin);

        app.MapGet("/api/settings/certificates", (IConfiguration cfg) =>
        {
            var list = new List<object>();
            var thumb = cfg["Https:CertificateThumbprint"];
            var path = cfg["Https:CertificatePath"];
            try
            {
                X509Certificate2? cert = null;
                if (!string.IsNullOrEmpty(thumb) && OperatingSystem.IsWindows())
                {
                    using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
                    store.Open(OpenFlags.ReadOnly);
                    cert = store.Certificates.Find(X509FindType.FindByThumbprint, thumb, false).FirstOrDefault();
                }
                else if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    cert = X509CertificateLoader.LoadPkcs12FromFile(path, cfg["Https:CertificatePassword"]);
                if (cert is not null)
                    list.Add(new { use = "HTTPS der Web-Oberfläche", subject = cert.GetNameInfo(X509NameType.SimpleName, false), notAfter = cert.NotAfter.ToString("yyyy-MM-dd"),
                        daysLeft = (int)(cert.NotAfter - DateTime.Now).TotalDays });
                else if (!string.IsNullOrEmpty(thumb) || !string.IsNullOrEmpty(path))
                    list.Add(new { use = "HTTPS der Web-Oberfläche", subject = "nicht gefunden", notAfter = "", daysLeft = -1 });
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                list.Add(new { use = "HTTPS der Web-Oberfläche", subject = "nicht lesbar", notAfter = "", daysLeft = -1 });
            }
            return new { certificates = list, note = list.Count == 0 ? "Kein HTTPS-Zertifikat eingerichtet. Das Setup legt es fest." : "" };
        }).RequireAuthorization(Roles.Admin);

        // ---------- Benutzer ----------
        app.MapGet("/api/users", (Db db) => db.Query($"SELECT {User.Columns}, last_seen, email, totp_secret FROM users ORDER BY display", r =>
        {
            var u = User.Read(r);
            return new { u.Id, u.Login, u.Display, roles = Roles.Parse(u.Roles), pendingRoles = Roles.Parse(u.PendingRoles), u.PendingBy, u.Active,
                hasPassword = u.PasswordHash.Length > 0, u.PendingChange, u.PendingChangeBy, email = r.GetString(14), totp = r.GetString(15).Length > 0, mustChangePassword = u.MustChangePassword };
        })).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/users", (UserIn input, ClaimsPrincipal me, Db db) =>
        {
            var login = input.Login?.Trim() ?? "";
            if (login.Length is 0 or > Limits.Name) return Results.BadRequest("Benutzername fehlt");
            if (login.StartsWith("System", StringComparison.OrdinalIgnoreCase)) return Http.Fail(400, "Namen, die mit «System» beginnen, sind für Abläufe der App reserviert.");
            if (Users.Find(db, login) is not null) return Http.Fail(409, "Diesen Benutzer gibt es schon.");
            var display = string.IsNullOrWhiteSpace(input.Display) ? login : input.Display.Trim();
            if (display.Length > Limits.Name) return Results.BadRequest("Name ist zu lang");
            var wanted = Roles.Parse(string.Join(',', input.Roles ?? [Roles.Reader]));
            var email = input.Email?.Trim() ?? "";
            if (email.Length > 0 && !PasswordResets.ValidEmail(email)) return Results.BadRequest("Die Mailadresse ist ungültig.");
            var pw = input.Password ?? "";
            if (state.Mode == AuthModes.Local && pw.Length < Passwords.MinLength)
                return Results.BadRequest($"Das Startpasswort braucht mindestens {Passwords.MinLength} Zeichen.");
            // Solange es keine zweite administrierende Person gibt, die bestätigen könnte, gilt die Rolle sofort.
            var alone = !OtherAdminExists(db, me.Login());
            var direct = (alone ? wanted : wanted.Except(Roles.Privileged)).DefaultIfEmpty(Roles.Reader).ToArray();
            var pending = alone ? [] : wanted.Intersect(Roles.Privileged).ToArray();
            var id = db.Write(tx =>
            {
                var id = tx.Insert("INSERT INTO users(login, display, roles, pending_roles, pending_by, password_hash, email, password_by) VALUES($a,$b,$c,$d,$e,$f,$g,$h)",
                    login, display, Roles.Join(direct), Roles.Join(pending), pending.Length > 0 ? me.Login() : "", pw.Length > 0 ? Passwords.Hash(pw) : "", email,
                    // Das Startpasswort kennt, wer das Konto anlegt: Die Person wählt bei der ersten Anmeldung ein eigenes.
                    pw.Length > 0 ? me.Login() : "");
                tx.Audit(me.Login(), "Benutzer angelegt", $"{login}, Rollen: {Roles.Join(direct)}" + (pending.Length > 0 ? $", wartet auf Bestätigung: {Roles.Join(pending)}" : "")
                    + (alone && wanted.Intersect(Roles.Privileged).Any() ? ", ohne zweite Bestätigung, da kein weiterer Administrator" : ""));
                return id;
            });
            return Results.Ok(new { id, pending });
        }).RequireAuthorization(Roles.Admin);

        // Rollen ändern. Freigeber und Administrator werden erst nach Bestätigung durch eine zweite administrierende Person wirksam.
        app.MapPut("/api/users/{id:long}", (long id, UserIn input, ClaimsPrincipal me, Db db) =>
        {
            var u = Users.Get(db, id);
            if (u is null) return Results.NotFound();
            var current = Roles.Parse(u.Roles);
            var wanted = input.Roles is null ? current : Roles.Parse(string.Join(',', input.Roles));
            var active = input.Active ?? u.Active;
            if (db.IsDemo && active != u.Active) return Http.Fail(409, DemoMode.AccountsBlocked);
            var display = string.IsNullOrWhiteSpace(input.Display) ? u.Display : input.Display.Trim();
            if (display.Length > Limits.Name) return Results.BadRequest("Name ist zu lang");
            var oldEmail = db.Query("SELECT email FROM users WHERE id=$a", r => r.GetString(0), id).Single();
            var email = input.Email is null ? oldEmail : input.Email.Trim();
            if (email.Length > 0 && !PasswordResets.ValidEmail(email)) return Results.BadRequest("Die Mailadresse ist ungültig.");
            // Gewährte privilegierte Rollen bleiben, neue warten auf Bestätigung.
            var alone = !OtherAdminExists(db, me.Login());
            var direct = wanted.Where(r => alone || !Roles.Privileged.Contains(r) || current.Contains(r)).ToArray();
            var pending = wanted.Where(r => !alone && Roles.Privileged.Contains(r) && !current.Contains(r)).ToArray();
            // Ein wartender Rollenantrag bleibt mit seiner beantragenden Person stehen, wenn diese Änderung die Rollen
            // nicht anfasst (nur Name, Mail, aktiv) oder denselben Antrag nochmals mitschickt.
            var stored = Roles.Parse(u.PendingRoles);
            var pendingBy = pending.Length > 0 ? me.Login() : "";
            if (stored.Length > 0 && !alone && (input.Roles is null || Roles.Join(pending) == Roles.Join(stored)))
            { pending = stored; pendingBy = u.PendingBy; }
            // Eine andere administrierende Person sperren oder ihr die Rolle nehmen: Das würde das Vier-Augen-Prinzip
            // aushebeln (danach wäre man allein und dürfte alles sofort). Deshalb wartet auch das auf eine zweite Person.
            var change = "";
            // Ein gesperrtes Konto mit Freigeber- oder Administratorrolle wieder einschalten: sonst liesse sich darüber
            // (mit neuem Passwort) eine zweite Person vortäuschen. Wartet auf eine zweite administrierende Person.
            if (!u.Active && active && !alone && HasPrivileged(u) && !u.Login.Equals(me.Login(), StringComparison.OrdinalIgnoreCase))
            { change = PendingChanges.Reactivate; active = false; }
            else if (IsOtherAdmin(u, me.Login()))
            {
                if (!active) { change = PendingChanges.Deactivate; active = true; }
                else if (!direct.Contains(Roles.Admin)) { change = PendingChanges.RemoveAdmin; direct = [.. direct, Roles.Admin]; }
            }
            var losesAdmin = current.Contains(Roles.Admin) && (!direct.Contains(Roles.Admin) || !active);
            if (losesAdmin && AdminCount(db) <= 1) return Http.Fail(409, "Der letzte Administrator kann nicht entfernt oder gesperrt werden.");
            db.Write(tx =>
            {
                tx.Exec("UPDATE users SET display=$a, roles=$b, pending_roles=$c, pending_by=$d, active=$e WHERE id=$f",
                    display, Roles.Join(direct), Roles.Join(pending), pendingBy, active ? 1 : 0, id);
                if (!active) { Users.EndSessions(tx, id); tx.Exec("DELETE FROM meta WHERE key=$a", RoleLoader.SubjectKey(id)); }
                if (email != oldEmail)
                {
                    tx.Exec("UPDATE users SET email=$a WHERE id=$b", email, id);
                    tx.Audit(me.Login(), "Mailadresse geändert", $"{u.Login}: {(email.Length > 0 ? email : "keine")}");
                }
                if (change.Length > 0)
                    tx.Exec("UPDATE users SET pending_change=$a, pending_change_by=$b, pending_hash='' WHERE id=$c", change, me.Login(), id);
                tx.Audit(me.Login(), "Benutzer geändert", $"{u.Login}: Rollen {Roles.Join(direct)}, aktiv {(active ? "ja" : "nein")}"
                    + (pending.Length > 0 ? $", wartet auf Bestätigung: {Roles.Join(pending)}" : "")
                    + (change.Length > 0 ? $", wartet auf Bestätigung: {change}" : ""));
                return 0;
            });
            return Results.Ok(new { pending, pendingChange = change });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/users/{id:long}/confirm", (long id, UserConfirmIn? input, ClaimsPrincipal me, Db db) =>
        {
            var u = Users.Get(db, id);
            if (u is null) return Results.NotFound();
            if (u.PendingRoles.Length == 0 && u.PendingChange.Length == 0) return Http.Fail(409, "Es wartet nichts auf Bestätigung.");
            // Aus dem echten Betrieb mitkopierte Anträge (Sperren, Passwort) lassen sich in der Demo nicht bestätigen.
            if (db.IsDemo && u.PendingChange is PendingChanges.Deactivate or PendingChanges.Reactivate or PendingChanges.Password or PendingChanges.Totp) return Http.Fail(409, DemoMode.AccountsBlocked);
            bool Same(string a) => a.Equals(me.Login(), StringComparison.OrdinalIgnoreCase);
            // Neue Rechte bestätigt nie die Person selbst. Dem Entzug der eigenen Rechte darf sie dagegen zustimmen.
            var rolesOk = u.PendingRoles.Length > 0 && !Same(u.PendingBy) && !Same(u.Login);
            // Ein neues Passwort bestätigt nie die betroffene Person: Die beantragende Person kennt es.
            var changeOk = u.PendingChange.Length > 0 && !Same(u.PendingChangeBy) && !(u.PendingChange is PendingChanges.Password or PendingChanges.Totp && Same(u.Login));
            if (!rolesOk && !changeOk) return Http.Fail(403, "Bestätigen muss eine zweite administrierende Person.");
            // Bestätigt wird genau der angezeigte Antrag: Wurde er inzwischen ausgetauscht (z. B. Freigeber → Administrator), zuerst neu ansehen.
            if (input is null || Roles.Join(Roles.Parse(string.Join(',', input.Roles ?? []))) != Roles.Join(Roles.Parse(u.PendingRoles)) || (input.Change ?? "") != u.PendingChange)
                return Http.Fail(409, Changed);
            if (changeOk && u.PendingChange is PendingChanges.Deactivate or PendingChanges.RemoveAdmin && AdminCount(db) <= 1)
                return Http.Fail(409, "Der letzte Administrator kann nicht entfernt oder gesperrt werden.");
            var swapped = db.Write(tx =>
            {
                // In derselben Transaktion nochmals: Zwischen Lesen und Schreiben darf der Antrag nicht ausgetauscht werden.
                var now = tx.Read("SELECT pending_roles, pending_by, pending_change, pending_change_by, pending_hash FROM users WHERE id=$a",
                    r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)), id).SingleOrDefault();
                if (now != (u.PendingRoles, u.PendingBy, u.PendingChange, u.PendingChangeBy, u.PendingHash)) return true;
                // Stand der Rollen in dieser Transaktion: Der Entzug der Administratorrolle weiter unten baut auf der eben bestätigten Rolle auf.
                var roles = Roles.Parse(u.Roles);
                if (rolesOk)
                {
                    roles = Roles.Parse(u.Roles + "," + u.PendingRoles);
                    tx.Exec("UPDATE users SET roles=$a, pending_roles='', pending_by='' WHERE id=$b", Roles.Join(roles), id);
                    tx.Audit(me.Login(), "Rolle bestätigt", $"{u.Login}: {u.PendingRoles}, beantragt von {u.PendingBy}");
                    // Ein offener Antrag «Passwort vergessen» (Link oder Code) stammt aus der Zeit mit weniger Rechten: Er gilt nicht mehr.
                    if (Roles.Parse(u.PendingRoles).Intersect(Roles.Privileged).Any())
                        tx.Exec("UPDATE password_resets SET state=$a, closed_at=$b, closed_by='System' WHERE user_id=$c AND state IN ($d,$e,$f)",
                            PasswordResets.Expired, PasswordResets.Now(), id, PasswordResets.Open, PasswordResets.AwaitingConfirm, PasswordResets.Active);
                }
                if (changeOk)
                {
                    if (u.PendingChange == PendingChanges.Deactivate) { tx.Exec("UPDATE users SET active=0 WHERE id=$a", id); tx.Exec("DELETE FROM meta WHERE key=$a", RoleLoader.SubjectKey(id)); }
                    else if (u.PendingChange == PendingChanges.Reactivate) tx.Exec("UPDATE users SET active=1 WHERE id=$a", id);
                    else if (u.PendingChange == PendingChanges.RemoveAdmin)
                        tx.Exec("UPDATE users SET roles=$a WHERE id=$b", Roles.Join(roles.Where(r => r != Roles.Admin).DefaultIfEmpty(Roles.Reader)), id);
                    else if (u.PendingChange == PendingChanges.Password && u.PendingHash.Length > 0)
                        tx.Exec("UPDATE users SET password_hash=$a, password_by=$c WHERE id=$b", u.PendingHash, id, u.PendingChangeBy);
                    else if (u.PendingChange == PendingChanges.Totp) Totp.Clear(tx, id);
                    tx.Exec("UPDATE users SET pending_change='', pending_change_by='', pending_hash='' WHERE id=$a", id);
                    Users.EndSessions(tx, id);
                    if (u.PendingChange is PendingChanges.Password or PendingChanges.Totp) Users.EndFeeds(tx, id);
                    tx.Audit(me.Login(), "Änderung bestätigt", $"{u.Login}: {u.PendingChange}, beantragt von {u.PendingChangeBy}");
                }
                return false;
            });
            if (swapped) return Http.Fail(409, Changed);
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // Wartende Rollen und Änderungen verwerfen. Das darf jede administrierende Person, auch die betroffene.
        app.MapPost("/api/users/{id:long}/reject", (long id, ClaimsPrincipal me, Db db) =>
        {
            var u = Users.Get(db, id);
            if (u is null) return Results.NotFound();
            if (u.PendingRoles.Length == 0 && u.PendingChange.Length == 0) return Http.Fail(409, "Es wartet nichts auf Bestätigung.");
            db.Write(tx =>
            {
                tx.Exec("UPDATE users SET pending_roles='', pending_by='', pending_change='', pending_change_by='', pending_hash='' WHERE id=$a", id);
                tx.Audit(me.Login(), "Beantragte Änderung verworfen", $"{u.Login}: {string.Join(", ", new[] { u.PendingRoles, u.PendingChange }.Where(x => x.Length > 0))}");
                return 0;
            });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/users/{id:long}/password", (long id, PasswordIn input, ClaimsPrincipal me, Db db) =>
        {
            var u = Users.Get(db, id);
            if (u is null) return Results.NotFound();
            if (state.Mode != AuthModes.Local) return Http.Fail(409, "Passwörter gibt es nur bei eigenen Benutzern.");
            if (db.IsDemo) return Http.Fail(409, DemoMode.AccountsBlocked);
            if ((input.New ?? "").Length < Passwords.MinLength) return Results.BadRequest($"Das Passwort braucht mindestens {Passwords.MinLength} Zeichen.");
            // Mit dem Passwort einer anderen administrierenden Person könnte man sich als sie anmelden und sich selbst bestätigen.
            // Dasselbe gilt für Freigeber (eigenes Release freigeben) und für gesperrte Konten mit diesen Rollen.
            // Bestätigen muss eine dritte Person: Stimmte die betroffene Person selbst zu, kennte die beantragende ihr gültiges Passwort.
            // Gibt es ausser der betroffenen keine zweite administrierende Person, gilt das Passwort auch nicht sofort (Entscheid Guy 12.12.2026):
            // Sonst setzte bei genau zwei Admins der eine das Passwort des anderen und bestätigte sich als dieser selbst. Dann hilft «notfall-admin».
            var privileged = HasPrivileged(u) && !u.Login.Equals(me.Login(), StringComparison.OrdinalIgnoreCase);
            var wait = privileged && OtherAdminExists(db, me.Login(), u.Login);
            if (privileged && !wait && OtherAdminExists(db, me.Login()))
                return Http.Fail(409, "Das Passwort einer anderen administrierenden Person braucht die Bestätigung durch eine dritte, die es nicht gibt. "
                    + $"Sie kann es selbst unter «Mein Konto» ändern, sonst bitte den Notfallbefehl «ReleaseMaster notfall-admin {u.Login}» am Server verwenden.");
            db.Write(tx =>
            {
                if (wait)
                {
                    tx.Exec("UPDATE users SET pending_change=$a, pending_change_by=$b, pending_hash=$c WHERE id=$d", PendingChanges.Password, me.Login(), Passwords.Hash(input.New!), id);
                    tx.Audit(me.Login(), "Passwort zurücksetzen beantragt", $"{u.Login}, wartet auf eine zweite administrierende Person");
                }
                else
                {
                    // Für jemand anderen gesetzt: Die Person wählt bei der nächsten Anmeldung ein eigenes Passwort.
                    tx.Exec("UPDATE users SET password_hash=$a, password_by=$c WHERE id=$b", Passwords.Hash(input.New!), id,
                        u.Login.Equals(me.Login(), StringComparison.OrdinalIgnoreCase) ? "" : me.Login());
                    Users.EndSessions(tx, id);
                    Users.EndFeeds(tx, id);
                    // Ein offener Antrag «Passwort vergessen» ist damit erledigt, ein schon erstellter Code gilt nicht mehr.
                    var closed = tx.Exec("UPDATE password_resets SET state=$a, closed_at=$b, closed_by=$c WHERE user_id=$d AND state IN ($e,$f,$g)",
                        PasswordResets.Done, PasswordResets.Now(), me.Login(), id, PasswordResets.Open, PasswordResets.AwaitingConfirm, PasswordResets.Active);
                    tx.Audit(me.Login(), "Passwort zurückgesetzt", u.Login + ", alle Sitzungen beendet" + (closed > 0 ? ", offener Antrag «Passwort vergessen» erledigt" : ""));
                }
                return 0;
            });
            return Results.Ok(new { pending = wait });
        }).RequireAuthorization(Roles.Admin);
    }

    /// <summary>
    /// Prüft eine Änderung an der Anmeldung, bevor sie gespeichert wird. Sonst sperrt ein Wechsel der Anmeldeart beim
    /// nächsten Start alle aus: ohne Admin-Gruppe ist bei Windows niemand Administrator, ohne die Angaben zum
    /// Firmenkonto startet die Anmeldung gar nicht.
    /// </summary>
    private static string? AuthChangeProblem(Dictionary<string, string> values, Db db, IConfiguration cfg)
    {
        string Now(string key) => values.TryGetValue(key, out var v) ? v : Setting(db, cfg, key);
        var mode = AuthModes.All.FirstOrDefault(m => m.Equals(Now("Auth:Mode"), StringComparison.OrdinalIgnoreCase)) ?? AuthModes.Local;
        if (mode == AuthModes.Windows)
        {
            if (Now("Auth:AdminGroup").Length == 0)
                return "Für die Windows-Anmeldung braucht es die AD-Gruppe der Administratoren. Sonst wäre nach dem Neustart niemand mehr Administrator.";
        }
        if (mode == AuthModes.Oidc)
        {
            if (Now("Auth:Oidc:Authority").Length == 0 || Now("Auth:Oidc:ClientId").Length == 0)
                return "Für die Anmeldung über das Firmenkonto braucht es Adresse (Authority) und Client-ID.";
            if (!Uri.TryCreate(Now("Auth:Oidc:Authority"), UriKind.Absolute, out var a) || a.Scheme != "https")
                return "Die Adresse (Authority) des Firmenkontos muss mit https:// beginnen.";
            if (string.IsNullOrEmpty(cfg["Auth:Oidc:ClientSecret"]))
                return "Das Client-Geheimnis fehlt. Es wird aus Sicherheitsgründen nicht hier, sondern auf dem Server in config.json eingetragen (Auth:Oidc:ClientSecret).";
            var initial = cfg["Auth:InitialAdmin"] ?? "";
            if (initial.Length == 0)
                return "Der erste Administrator fehlt. Bitte auf dem Server in config.json eintragen (Auth:InitialAdmin, Anmeldename wie im Firmenkonto). Sonst wäre nach dem Neustart niemand Administrator.";
        }
        return null;
    }

    private static bool IsOtherAdmin(User u, string me) =>
        u.Active && Roles.Parse(u.Roles).Contains(Roles.Admin) && !u.Login.Equals(me, StringComparison.OrdinalIgnoreCase);

    private const string Changed = "Der Antrag hat sich geändert. Bitte die Seite neu laden und die aktuellen Werte prüfen.";

    private static bool HasPrivileged(User u) => Roles.Parse(u.Roles).Intersect(Roles.Privileged).Any();

    internal static bool OtherAdminExists(Db db, string me, string? besides = null) => db.Query("SELECT login, roles, active FROM users", r => (r.GetString(0), r.GetString(1), r.GetInt64(2)))
        .Any(x => x.Item3 == 1 && !x.Item1.Equals(me, StringComparison.OrdinalIgnoreCase) && !(besides is not null && x.Item1.Equals(besides, StringComparison.OrdinalIgnoreCase))
            && Roles.Parse(x.Item2).Contains(Roles.Admin));

    private static int AdminCount(Db db) => db.Query("SELECT roles, active FROM users", r => (r.GetString(0), r.GetInt64(1)))
        .Count(x => x.Item2 == 1 && Roles.Parse(x.Item1).Contains(Roles.Admin));
}
