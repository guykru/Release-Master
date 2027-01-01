using System.Net.Mail;
using System.Security.Claims;
using System.Text;
using System.Threading.Channels;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Domain;

/// <summary>
/// Benachrichtigungen (Optimierung 5): E-Mail an Prüfer, sobald ein Eintrag auf Prüfung wartet; Tageszusammenfassung
/// «Was heute auf Sie wartet» an jede Person mit offenen Aufgaben (Mo bis Fr); dieselben Hinweise auf Wunsch in einen
/// Teams-Kanal (Workflow «Wenn eine Webhook-Anforderung empfangen wird»). Alles aus, bis ein Administrator es einschaltet.
/// Im Demo-Modus geht nie etwas hinaus. Versand im Hintergrund, damit eine Anfrage nie auf den Mailserver wartet.
/// </summary>
public static class Notify
{
    public const string ReviewMail = "Notify:ReviewMail", Digest = "Notify:Digest", DigestTime = "Notify:DigestTime",
        Teams = "Notify:TeamsWebhook", DigestDay = "Notify:DigestDay";

    public static bool On(Db db, IConfiguration cfg, string key) => AdminApi.Setting(db, cfg, key).Equals("an", StringComparison.OrdinalIgnoreCase);

    public static string? TeamsUrl(Db db, IConfiguration cfg) => db.IsDemo ? null : AdminApi.Setting(db, cfg, Teams).Trim() is { Length: > 0 } u ? u : null;

    /// <summary>Prüft die Adresse für Teams: nur https, keine Anmeldedaten in der Adresse.</summary>
    public static string? TeamsProblem(string url)
    {
        if (url.Trim().Length == 0) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            return "Die Teams-Adresse muss mit https:// beginnen (aus dem Workflow «Wenn eine Webhook-Anforderung empfangen wird»).";
        if (u.UserInfo.Length > 0) return "Die Teams-Adresse darf keinen Benutzernamen oder kein Passwort enthalten.";
        return null;
    }

    public static bool ValidTime(string s) => TimeOnly.TryParseExact(s.Trim(), "HH:mm", out _);

    /// <summary>Aktive Personen mit E-Mail-Adresse und ihren Rollen.</summary>
    public static List<(string Login, string Display, string[] Roles, string Email)> People(Db db) =>
        db.Query("SELECT login, display, roles, email FROM users WHERE active=1 AND email<>''",
            r => (r.GetString(0), r.GetString(1), Roles.Parse(r.GetString(2)).ToArray(), r.GetString(3)));

    /// <summary>Wer einen Eintrag freigeben darf und benachrichtigt wird: Prüfer und Freigeber, nicht wer ihn verschoben oder geschrieben hat.</summary>
    public static List<(string Login, string Display, string[] Roles, string Email)> Reviewers(Db db, long entryId, string by)
    {
        var authors = db.Query("SELECT user FROM authors WHERE entry_id=$a", r => r.GetString(0), entryId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return People(db).Where(p => (p.Roles.Contains(Roles.Reviewer) || p.Roles.Contains(Roles.Approver))
            && !p.Login.Equals(by, StringComparison.OrdinalIgnoreCase) && !authors.Contains(p.Login)).ToList();
    }

    public static (string Subject, string Body) ReviewText(string release, string title, string byDisplay, string link, bool again = false) =>
        ($"Zur Prüfung: {title} ({release})",
         $"Guten Tag\n\n{byDisplay} " + (again ? "hat einen freigegebenen Eintrag geändert. Die Freigabe ist aufgehoben, er wartet wieder auf Prüfung" : "hat einen Eintrag zur Prüfung gegeben") + $":\n\n  {title}\n  Release: {release}\n\nPrüfen und freigeben: {link}\n\n" +
         "Diese Nachricht kommt von Release Master. Abbestellen kann sie ein Administrator unter Einstellungen › Benachrichtigungen.");

    /// <summary>Text der Tageszusammenfassung, oder null, wenn nichts wartet.</summary>
    public static (string Subject, string Body)? DigestText(string display, IReadOnlyList<MyDayApi.Task> tasks, string baseUrl)
    {
        if (tasks.Count == 0) return null;
        var b = new StringBuilder($"Guten Tag {display}\n\n");
        b.Append(tasks.Count == 1 ? "Heute wartet 1 Sache auf Sie:\n\n" : $"Heute warten {tasks.Count} Dinge auf Sie:\n\n");
        foreach (var group in tasks.GroupBy(t => t.Release))
        {
            b.Append($"{group.Key}\n");
            foreach (var t in group) b.Append($"  - {t.Title}: {t.What}\n").Append(baseUrl.Length > 0 ? $"    {baseUrl}/{t.Href}\n" : "");
            b.Append('\n');
        }
        b.Append("Diese Zusammenfassung kommt von Release Master, montags bis freitags. Abbestellen kann sie ein Administrator unter Einstellungen › Benachrichtigungen.");
        return (tasks.Count == 1 ? "Release Master: 1 Sache wartet auf Sie" : $"Release Master: {tasks.Count} Dinge warten auf Sie", b.ToString());
    }

    /// <summary>Nachricht für Teams als Adaptive Card, wie sie Workflows (Power Automate) erwarten.</summary>
    public static object TeamsCard(string title, string text, string? link) => new
    {
        type = "message",
        attachments = new[]
        {
            new
            {
                contentType = "application/vnd.microsoft.card.adaptive",
                content = new Dictionary<string, object>
                {
                    ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
                    ["type"] = "AdaptiveCard",
                    ["version"] = "1.4",
                    ["body"] = new object[]
                    {
                        new { type = "TextBlock", text = title, weight = "Bolder", size = "Medium", wrap = true },
                        new { type = "TextBlock", text, wrap = true },
                    },
                    ["actions"] = link is null ? Array.Empty<object>() : new object[] { new { type = "Action.OpenUrl", title = "In Release Master öffnen", url = link } },
                },
            },
        },
    };

    /// <summary>Angemeldete Person nachgebildet, damit die Zusammenfassung genau «Mein Tag» entspricht.</summary>
    public static ClaimsPrincipal Principal(string login, string display, IEnumerable<string> roles)
    {
        var id = new ClaimsIdentity("Notify");
        id.AddClaim(new Claim(ClaimTypes.Name, login));
        id.AddClaim(new Claim(AuthSetup.DisplayClaim, display));
        foreach (var r in roles) id.AddClaim(new Claim(ClaimTypes.Role, r));
        return new ClaimsPrincipal(id);
    }

    public static bool MailFailure(Exception e) => e is SmtpException or FormatException or InvalidOperationException or IOException;
}

/// <summary>Versendet Benachrichtigungen im Hintergrund und schickt die Tageszusammenfassung zur eingestellten Uhrzeit.</summary>
public sealed class Notifier(Db realDb, IConfiguration cfg, IHttpClientFactory http, ILogger<Notifier> log) : BackgroundService
{
    private readonly Channel<Func<Task>> queue = Channel.CreateBounded<Func<Task>>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });
    public const string HttpName = "teams";

    /// <summary>Ein Eintrag wartet auf Prüfung. db ist die Datenbank der Anfrage (im Demo-Modus geht nichts hinaus).</summary>
    public void ReviewWaiting(Db db, long entryId, string byLogin, string byDisplay, string baseUrl, bool again = false)
    {
        if (db.IsDemo) return;
        var mail = Notify.On(db, cfg, Notify.ReviewMail);
        var teams = Notify.TeamsUrl(db, cfg);
        if (!mail && teams is null) return;
        queue.Writer.TryWrite(async () =>
        {
            var e = EntryApi.Get(db, entryId);
            if (e is null || e.Status != Statuses.Review) return;
            var release = ReleaseApi.Get(db, e.ReleaseId)?.Name ?? "";
            var link = $"{baseUrl}/#/eintrag/{entryId}";
            var title = e.Title.Length > 0 ? e.Title : "(ohne Titel)";
            if (mail)
            {
                var mailer = new Mailer(db, cfg);
                if (mailer.Configured)
                {
                    var (subject, body) = Notify.ReviewText(release, title, byDisplay, link, again);
                    foreach (var p in Notify.Reviewers(db, entryId, byLogin))
                    {
                        try { mailer.Send(p.Email, subject, body); }
                        catch (Exception x) when (Notify.MailFailure(x)) { log.LogWarning("Hinweis «Zur Prüfung» an {Email} fehlgeschlagen: {Message}", p.Email, x.Message); }
                    }
                }
            }
            if (teams is not null)
                await PostTeams(teams, Notify.TeamsCard($"Zur Prüfung: {title}", again ? $"{byDisplay} hat im Release «{release}» einen freigegebenen Eintrag geändert. Die Freigabe ist aufgehoben." : $"{byDisplay} hat im Release «{release}» einen Eintrag zur Prüfung gegeben.", link));
        });
    }

    /// <summary>Probe-Nachricht für Teams (Einstellungen). true, wenn Teams sie angenommen hat.</summary>
    public async Task<string?> TestTeams(string url)
    {
        try
        {
            if (await InternalTarget(url) is { } refused) return refused;
            using var r = await Client().PostAsJsonAsync(url, Notify.TeamsCard("Release Master", "Probe-Nachricht: Die Verbindung zu Teams funktioniert.", null));
            return r.IsSuccessStatusCode ? null : "Teams hat die Probe-Nachricht abgelehnt. Bitte die Adresse aus dem Workflow prüfen.";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // Die Einzelheiten nur ins Protokoll: Die Antwort soll nicht verraten, welche Rechner und Dienste es gibt.
            log.LogWarning("Teams-Probe fehlgeschlagen: {Message}", e.Message);
            return "Teams ist nicht erreichbar. Einzelheiten stehen im Protokoll des Servers.";
        }
    }

    /// <summary>Teams-Workflows laufen im Internet. Eine Adresse im eigenen Netz wird nie angesprochen (sonst liesse sich
    /// das interne Netz über die Probe-Nachricht abtasten).</summary>
    public static async Task<string?> InternalTarget(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "Die Teams-Adresse ist ungültig.";
        var addresses = await NetGuard.Resolve(u.Host, CancellationToken.None);
        return addresses.Any(NetGuard.IsInternal) ? "Die Teams-Adresse zeigt ins eigene Netz. Erlaubt sind nur Adressen von Workflows im Internet." : null;
    }

    private HttpClient Client() => http.CreateClient(HttpName);

    private async Task PostTeams(string url, object card)
    {
        try
        {
            if (await InternalTarget(url) is { } refused) { log.LogWarning("Teams-Nachricht nicht gesendet: {Reason}", refused); return; }
            using var r = await Client().PostAsJsonAsync(url, card);
            if (!r.IsSuccessStatusCode) log.LogWarning("Teams-Nachricht abgelehnt: {Status}", (int)r.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { log.LogWarning("Teams nicht erreichbar: {Message}", e.Message); }
    }

    /// <summary>Tageszusammenfassung, wenn fällig: Mo bis Fr, ab der eingestellten Uhrzeit, einmal pro Tag. Gibt die Zahl der Mails zurück.</summary>
    public async Task<int> DigestIfDue(DateTime localNow)
    {
        var db = realDb;
        if (!Notify.On(db, cfg, Notify.Digest)) return 0;
        if (localNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return 0;
        var time = TimeOnly.TryParseExact(AdminApi.Setting(db, cfg, Notify.DigestTime).Trim(), "HH:mm", out var t) ? t : new TimeOnly(7, 0);
        if (TimeOnly.FromDateTime(localNow) < time) return 0;
        var today = DateOnly.FromDateTime(localNow);
        var day = today.ToString("yyyy-MM-dd");
        if (AdminApi.Setting(db, cfg, Notify.DigestDay) == day) return 0;
        // Zuerst festhalten: Fällt der Versand mittendrin aus, bekommt niemand die Zusammenfassung doppelt. Prüfen und Setzen
        // in einer Schreib-Transaktion: Laufen zwei Server auf derselben Datenbank, verschickt nur einer.
        var mine = db.Write(tx =>
        {
            if (tx.Scalar("SELECT value FROM settings WHERE key=$a", Notify.DigestDay) as string == day) return false;
            tx.SetSetting(Notify.DigestDay, day);
            return true;
        });
        if (!mine) return 0;
        var baseUrl = AdminApi.Setting(db, cfg, "General:BaseUrl").TrimEnd('/');
        var mailer = new Mailer(db, cfg);
        var sent = 0;
        var waiting = 0;
        foreach (var p in Notify.People(db))
        {
            var tasks = MyDayApi.For(db, Notify.Principal(p.Login, p.Display, p.Roles), today);
            waiting += tasks.Count(x => x.Kind == "pruefen");
            if (!mailer.Configured || Notify.DigestText(p.Display, tasks, baseUrl) is not { } m) continue;
            try { mailer.Send(p.Email, m.Subject, m.Body); sent++; }
            catch (Exception x) when (Notify.MailFailure(x)) { log.LogWarning("Tageszusammenfassung an {Email} fehlgeschlagen: {Message}", p.Email, x.Message); }
        }
        if (Notify.TeamsUrl(db, cfg) is { } teams)
        {
            var live = db.Query("SELECT name FROM releases WHERE planned=$a AND archived_at=''", r => r.GetString(0), day);
            var text = (live.Count > 0 ? "Heute live: " + string.Join(", ", live) + ". " : "Heute ist kein Go-Live geplant. ")
                + (waiting > 0 ? "Offene Prüfungen (über alle Personen gezählt): " + waiting + "." : "Keine Einträge warten auf Prüfung.");
            await PostTeams(teams, Notify.TeamsCard("Release Master: Tagesüberblick", text, baseUrl.Length > 0 ? baseUrl + "/" : null));
        }
        if (sent > 0) db.Write(tx => { tx.Audit("System (Benachrichtigungen)", "Tageszusammenfassung verschickt", $"{sent} E-Mails"); return 0; });
        return sent;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var worker = Task.Run(async () =>
        {
            await foreach (var job in queue.Reader.ReadAllAsync(stop))
            {
                try { await job(); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Benachrichtigung fehlgeschlagen"); }
            }
        }, stop);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try { await DigestIfDue(AppClock.Now); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Tageszusammenfassung fehlgeschlagen"); }
        } while (await timer.WaitForNextTickAsync(stop));
        await worker;
    }
}
