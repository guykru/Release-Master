using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// Kalender-Abo (ICS) für Outlook und andere Kalender (Optimierung 4): Releases mit Einführungsdatum, Freeze-Fenster und
/// eigene Termine. Ein Kalenderprogramm kann sich nicht anmelden, darum trägt die Adresse einen persönlichen, geheimen
/// Schlüssel. Gespeichert wird nur sein SHA-256-Hash; den Link sieht die Person nur beim Erzeugen. Ein neuer Link macht den
/// alten ungültig, ein gesperrtes Konto bekommt nichts mehr.
/// </summary>
public static class CalendarFeedApi
{
    public const string PrefKey = "calendar-feed";
    /// <summary>Wie weit zurück der Kalender reicht; Zukünftiges ist immer dabei.</summary>
    public const int PastDays = 365;

    public const string InDemo = "Im Demo-Modus nicht möglich: Das Kalender-Abo gilt für die echten Daten. Bitte zuerst den Demo-Modus beenden.";

    private static long UserOf(Db db, string token) =>
        db.Query("SELECT user_id FROM assistant_tip_prefs WHERE key=$a AND value=$b", r => r.GetInt64(0), PrefKey, Hash(token.ToLowerInvariant())).FirstOrDefault();

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/calendar/feed", (ClaimsPrincipal u, Db db) =>
        {
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            var exists = db.Query("SELECT 1 FROM assistant_tip_prefs WHERE user_id=$a AND key=$b AND value<>''", r => 1, me.Id, PrefKey).Count > 0;
            return Results.Ok(new { active = exists });
        });

        // Neuer Link; ein früherer gilt ab sofort nicht mehr.
        app.MapPost("/api/calendar/feed", (ClaimsPrincipal u, Db db, IConfiguration cfg, HttpContext ctx) =>
        {
            if (db.IsDemo) return Http.Fail(409, InDemo);
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            db.Write(tx =>
            {
                TipPrefs.Set(tx, me.Id, PrefKey, Hash(token));
                tx.Audit(me.Login, "Kalender-Abo eingerichtet", "Neuer Link, ein früherer gilt nicht mehr");
                return 0;
            });
            return Results.Ok(new { url = $"{DistributionApi.BaseUrl(db, cfg, ctx)}/api/calendar/feed/{token}.ics" });
        });

        app.MapDelete("/api/calendar/feed", (ClaimsPrincipal u, Db db) =>
        {
            if (db.IsDemo) return Http.Fail(409, InDemo);
            if (Users.Find(db, u.Login()) is not { } me) return Results.Forbid();
            db.Write(tx =>
            {
                TipPrefs.Set(tx, me.Id, PrefKey, "");
                tx.Audit(me.Login, "Kalender-Abo beendet", "");
                return 0;
            });
            return Results.NoContent();
        });

        // Ohne Anmeldung, der Schlüssel in der Adresse ist die Anmeldung. Unbekannt und gesperrt sehen gleich aus (404).
        app.MapGet("/api/calendar/feed/{token}.ics", (string token, DemoMode demo, IConfiguration cfg, HttpContext ctx) =>
        {
            if (token.Length != 64 || !token.All(Uri.IsHexDigit)) return Results.NotFound();
            // Ein echter Link liefert auch während einer Demo die echten Termine (wie Verteil- und Prüfer-Links).
            var db = demo.ForLink(real => UserOf(real, token) != 0);
            var userId = UserOf(db, token);
            if (userId == 0 || Users.Get(db, userId) is not { Active: true }) return Results.NotFound();
            var ics = Build(db, DistributionApi.BaseUrl(db, cfg, ctx), AppClock.Today, AppClock.UtcNow);
            return Results.Text(ics, "text/calendar; charset=utf-8");
        }).AllowAnonymous();
    }

    /// <summary>Der Kalender als iCalendar-Text (RFC 5545), ganztägige Einträge.</summary>
    public static string Build(Db db, string baseUrl, DateOnly today, DateTime utcNow)
    {
        var from = today.AddDays(-PastDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var stamp = utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var host = Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) ? b.Host : "releasemaster";
        var sb = new StringBuilder();
        void Line(string s) => Fold(sb, s);
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//Release Master//Kalender//DE");
        Line("CALSCALE:GREGORIAN");
        Line("METHOD:PUBLISH");
        Line("X-WR-CALNAME:Release Master");
        Line("X-PUBLISHED-TTL:PT1H");
        Line("REFRESH-INTERVAL;VALUE=DURATION:PT1H");

        void Event(string uid, string start, string endInclusive, string summary, string description, string? url)
        {
            if (!DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)) return;
            if (!DateOnly.TryParseExact(endInclusive, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e) || e < s) e = s;
            Line("BEGIN:VEVENT");
            Line($"UID:{uid}@{host}");
            Line($"DTSTAMP:{stamp}");
            Line($"DTSTART;VALUE=DATE:{s:yyyyMMdd}");
            Line($"DTEND;VALUE=DATE:{e.AddDays(1):yyyyMMdd}");
            Line("SUMMARY:" + Escape(summary));
            if (description.Length > 0) Line("DESCRIPTION:" + Escape(description));
            if (url is not null) Line("URL:" + url);
            Line("TRANSP:TRANSPARENT");
            Line("END:VEVENT");
        }

        foreach (var (id, name, customer, planned, status) in db.Query(
            "SELECT id, name, customer, planned, status FROM releases WHERE planned<>'' AND planned>=$a ORDER BY planned",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)), from))
            Event($"release-{id}", planned, planned, "Release: " + name + (customer.Length > 0 ? " · " + customer : ""),
                "Status: " + status, $"{baseUrl}/#/release/{id}");

        foreach (var (id, name, start, end, customer) in db.Query(
            "SELECT id, name, start_date, end_date, customer FROM freeze_windows WHERE end_date>=$a ORDER BY start_date",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)), from))
            Event($"freeze-{id}", start, end, "Freeze: " + name + (customer.Length > 0 ? " (nur " + customer + ")" : ""),
                "Keine Einführungen in diesem Zeitraum.", null);

        foreach (var (id, date, title) in db.Query("SELECT id, date, title FROM calendar_events WHERE date>=$a ORDER BY date",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2)), from))
            Event($"termin-{id}", date, date, title, "", null);

        Line("END:VCALENDAR");
        return sb.ToString();
    }

    /// <summary>Text nach RFC 5545: Backslash, Strichpunkt, Komma und Zeilenumbruch maskieren, übrige Steuerzeichen weg.</summary>
    public static string Escape(string s)
    {
        var b = new StringBuilder(s.Length + 8);
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '\\': b.Append(@"\\"); break;
                case ';': b.Append(@"\;"); break;
                case ',': b.Append(@"\,"); break;
                case '\n': b.Append(@"\n"); break;
                case '\r': break;
                default: if (!char.IsControl(ch)) b.Append(ch); break;
            }
        }
        return b.ToString();
    }

    /// <summary>Zeilen höchstens 75 Bytes (UTF-8), Fortsetzung mit Leerzeichen; Zeilenende CRLF. Mehrbyte-Zeichen bleiben ganz.</summary>
    public static void Fold(StringBuilder sb, string line)
    {
        var bytes = 0;
        var limit = 75;
        for (var i = 0; i < line.Length; i++)
        {
            var len = char.IsHighSurrogate(line[i]) && i + 1 < line.Length ? 2 : 1;
            var n = Encoding.UTF8.GetByteCount(line.AsSpan(i, len));
            if (bytes + n > limit)
            {
                sb.Append("\r\n ");
                bytes = 1;
                limit = 75;
            }
            sb.Append(line, i, len);
            bytes += n;
            i += len - 1;
        }
        sb.Append("\r\n");
    }
}
