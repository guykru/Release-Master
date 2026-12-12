using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>Nachweis-Paket für die Revision: versiegelter Stand, Fassungen je Zielgruppe, Audit-Trail, Freigaben, Kenntnisnahmen, Prüfsummen.</summary>
public static class EvidencePack
{
    private static string Csv(IEnumerable<string[]> rows, bool defuse = true) =>
        string.Join("\r\n", rows.Select(r => string.Join(";", r.Select(v => Field(defuse ? Defuse(v) : v))))) + "\r\n";

    /// <summary>Audit-Detail bezieht sich auf dieses Release («Release #12», nicht «Release #123»).</summary>
    public static bool MentionsRelease(string detail, long releaseId) =>
        System.Text.RegularExpressions.Regex.IsMatch(detail, $@"Release #{releaseId}(?!\d)");

    private static string CsvRaw(IEnumerable<string[]> rows) => Csv(rows, defuse: false);

    /// <summary>Werte, die Excel als Formel lesen würde (= + - @ Tab CR), bekommen ein Hochkomma vorne.</summary>
    private static string Defuse(string v) => v.Length > 0 && "=+-@\t\r".Contains(v[0]) ? "'" + v : v;

    private static string Field(string v) => v.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;

    private static string E(string v) => WebUtility.HtmlEncode(v);

    public static string Html(SealedRelease s, string audience, string hash)
    {
        var label = DistributionApi.Audiences[audience];
        var view = DistributionApi.AudienceView(s, audience);
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>{E(s.Name)} {E(s.Version)} · {E(label)}</title></head><body>");
        sb.Append($"<h1>Release Notes {E(s.Name)} {E(s.Version)}</h1><p>Fassung für {E(label)} · Kunde: {E(s.Customer)} · Einführung: {E(s.Planned)}</p>");
        sb.Append($"<p>{E(s.ByLine)} am {E(s.Ts)} · Autoren: {E(string.Join(", ", s.Authors))}</p>");
        foreach (var item in view.Items)
        {
            var j = JsonSerializer.SerializeToElement(item);
            sb.Append($"<h2>{E(j.GetProperty("title").GetString()!)}</h2><p>{E(j.GetProperty("text").GetString()!)}</p>");
            if (j.GetProperty("tech").GetString() is { Length: > 0 } t) sb.Append($"<p>{E(t)}</p>");
            if (j.GetProperty("risk").GetString() is { Length: > 0 } r) sb.Append($"<p>Risiko: {E(r)}</p>");
        }
        sb.Append($"<hr><p>Prüfwert der versiegelten Fassung (SHA-256): {E(hash)}</p></body></html>");
        return sb.ToString();
    }

    /// <summary>Baut das ZIP. Null, wenn das Release noch keine versiegelte Fassung hat.</summary>
    /// <param name="scoped">Für externe Prüfer: im Audit-Trail nur die Zeilen zu diesem Release, damit kein anderer Kunde sichtbar wird.</param>
    public static byte[]? Build(Db db, long releaseId, bool scoped = false)
    {
        var seal = db.Query("SELECT content, hash FROM seals WHERE release_id=$a ORDER BY id DESC LIMIT 1", r => (Content: r.GetString(0), Hash: r.GetString(1)), releaseId).FirstOrDefault();
        if (seal.Content is null) return null;
        var s = Seal.Parse(seal.Content);
        var files = new List<(string Name, byte[] Data)>
        {
            ("release.json", Encoding.UTF8.GetBytes(seal.Content)),
            ("release-notes-it.html", Encoding.UTF8.GetBytes(Html(s, "it", seal.Hash))),
            ("release-notes-fach.html", Encoding.UTF8.GetBytes(Html(s, "fach", seal.Hash))),
            ("release-notes-management.html", Encoding.UTF8.GetBytes(Html(s, "mgmt", seal.Hash))),
            ("audit-trail.csv", Encoding.UTF8.GetBytes(CsvRaw(new[] { new[] { "id", "zeit", "benutzer", "ereignis", "detail", "vorheriger_pruefwert", "pruefwert" } }.Concat(
                db.Query("SELECT id, ts, user, action, detail, COALESCE(LAG(hash) OVER (ORDER BY id), ''), hash FROM audit ORDER BY id",
                    r => new[] { r.GetInt64(0).ToString(CultureInfo.InvariantCulture), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6) })
                .Where(row => !scoped || MentionsRelease(row[4], releaseId)))))),
            ("freigaben.csv", Encoding.UTF8.GetBytes(Csv(new[] { new[] { "fassung", "version", "zeit", "freigegeben_von", "pruefwert", "vorheriger_pruefwert" } }.Concat(
                db.Query("SELECT id, version, ts, approved_by, hash, prev_hash FROM seals WHERE release_id=$a ORDER BY id",
                    r => new[] { r.GetInt64(0).ToString(CultureInfo.InvariantCulture), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5) }, releaseId))))),
            ("kenntnisnahmen.csv", Encoding.UTF8.GetBytes(Csv(new[] { new[] { "name", "email", "zielgruppe", "verteilt", "geoeffnet", "bestaetigt", "frage" } }.Concat(
                db.Query("SELECT name, email, audience, sent_at, opened_at, ack_at, question FROM recipients WHERE release_id=$a ORDER BY audience, name",
                    r => new[] { r.GetString(0), r.GetString(1), DistributionApi.Audiences[r.GetString(2)], r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6) }, releaseId))))),
            ("verlauf.csv", Encoding.UTF8.GetBytes(Csv(new[] { new[] { "zeit", "benutzer", "eintrag", "entfernt", "stand" } }.Concat(
                db.Query("SELECT ts, user, entry_id, deleted, content FROM entry_history WHERE release_id=$a AND ts<=$b ORDER BY id",
                    r => new[] { r.GetString(0), r.GetString(1), r.GetInt64(2).ToString(CultureInfo.InvariantCulture), r.GetInt64(3) == 1 ? "ja" : "nein", r.GetString(4) },
                    releaseId, scoped ? s.Ts : "9999"))))),
            ("LIESMICH.txt", Encoding.UTF8.GetBytes(
                $"Nachweis-Paket Release Master\r\nRelease: {s.Name} {s.Version} · Kunde: {s.Customer}\r\nErstellt: {DateTime.UtcNow:o}\r\n\r\n" +
                "Inhalt\r\n- release.json: versiegelter Stand, so wie er beim Go eingefroren wurde.\r\n" +
                "- release-notes-*.html: Fassungen für IT-Betrieb, Fachbereich und Management.\r\n" +
                (scoped
                    ? "- audit-trail.csv: nur die Einträge zu diesem Release (Zugang für externe Prüfer). Jede Zeile lässt sich mit ihrem vorherigen Prüfwert einzeln nachrechnen; die ganze Kette prüft «Siegel und Kette prüfen».\r\n"
                    : "- audit-trail.csv: ganzer Audit-Trail.\r\n") +
                "  Jeder Prüfwert ist SHA-256 über Länge:Wert von vorherigem Prüfwert, Zeit, Benutzer, Ereignis und Detail.\r\n" +
                "  Die Werte stehen unverändert darin, damit sie nachrechenbar bleiben. In Excel nur als Text importieren.\r\n" +
                "- freigaben.csv: versiegelte Fassungen. Prüfwert = SHA-256(vorheriger Prüfwert + Zeilenumbruch + Inhalt von release.json).\r\n" +
                "- Übrige CSV-Dateien: Werte, die mit = + - @ beginnen, tragen ein Hochkomma vorne (Schutz vor Formeln in Excel).\r\n" +
                "- kenntnisnahmen.csv: Empfänger und ihre Bestätigungen.\r\n- verlauf.csv: " + (scoped ? "jede Änderung an Einträgen dieses Release bis zur versiegelten Fassung" : "jede Änderung an Einträgen dieses Release") + ".\r\n\r\n" +
                "Prüfen: sha256sum -c SHA256SUMS.txt (Linux, macOS) oder Get-FileHash in PowerShell.\r\n")),
        };
        // Soll/Ist nach dem Go-Live, wenn als Nachweis versiegelt.
        var checks = db.Query("SELECT id, ts, user, content, hash, prev_hash FROM release_checks WHERE release_id=$a ORDER BY id",
            r => (Id: r.GetInt64(0), Ts: r.GetString(1), User: r.GetString(2), Content: r.GetString(3), Hash: r.GetString(4), Prev: r.GetString(5)), releaseId);
        foreach (var c in checks)
            files.Add(($"soll-ist-{c.Id}.json", Encoding.UTF8.GetBytes(c.Content)));
        if (checks.Count > 0)
            files.Add(("soll-ist.csv", Encoding.UTF8.GetBytes(Csv(new[] { new[] { "abgleich", "zeit", "benutzer", "pruefwert", "vorheriger_pruefwert" } }.Concat(
                checks.Select(c => new[] { c.Id.ToString(CultureInfo.InvariantCulture), c.Ts, c.User, c.Hash, c.Prev }))))));
        var sums = string.Join("\n", files.Select(f => Convert.ToHexString(SHA256.HashData(f.Data)).ToLowerInvariant() + "  " + f.Name)) + "\n";
        files.Add(("SHA256SUMS.txt", Encoding.UTF8.GetBytes(sums)));
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, data) in files)
            {
                using var w = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                w.Write(data);
            }
        return ms.ToArray();
    }

    /// <summary>Prüft die Kette aller versiegelten Fassungen.</summary>
    public static List<(long Id, bool Ok)> VerifySeals(Db db)
    {
        var prev = "";
        var list = new List<(long, bool)>();
        // Platzhalter gelöschter Fassungen zählen als Glied der Kette, erscheinen aber nicht in der Liste.
        foreach (var (id, content, hash, prevHash) in db.Query(Seal.ChainSql,
                     r => (r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetString(3))))
        {
            if (content is not null || prevHash != prev) list.Add((id, Seal.LinkOk(prev, content, hash, prevHash)));
            prev = hash;
        }
        return list;
    }

    /// <summary>Stand eines Release zu einem Zeitpunkt, aus dem Verlauf der Einträge.</summary>
    /// <param name="until">Für externe Prüfer: nichts nach diesem Zeitpunkt zeigen (die letzte versiegelte Fassung).</param>
    public static object At(Db db, long releaseId, DateTime when, string? until = null)
    {
        var ts = when.ToUniversalTime().ToString("o");
        if (until is not null && string.CompareOrdinal(ts, until) > 0) ts = until;
        var rows = db.Query("""
            SELECT h.entry_id, h.deleted, h.content, h.ts, h.user FROM entry_history h
            WHERE h.release_id=$a AND h.ts<=$b AND h.id = (SELECT MAX(id) FROM entry_history x WHERE x.entry_id=h.entry_id AND x.release_id=$a AND x.ts<=$b)
            ORDER BY h.entry_id
            """, r => (Id: r.GetInt64(0), Deleted: r.GetInt64(1) == 1, Content: r.GetString(2), Ts: r.GetString(3), User: r.GetString(4)), releaseId, ts);
        var entries = rows.Where(r => !r.Deleted).Select(r =>
        {
            var j = JsonDocument.Parse(r.Content).RootElement;
            var e = j.GetProperty("entry");
            return new
            {
                id = r.Id, status = j.GetProperty("status").GetString(), title = e.GetProperty("title").GetString(), category = e.GetProperty("category").GetString(),
                risk = e.GetProperty("risk").GetString(), changedAt = r.Ts, changedBy = r.User,
            };
        }).ToList();
        var seals = db.Query("SELECT version, ts, approved_by FROM seals WHERE release_id=$a AND ts<=$b ORDER BY id", r => new { version = r.GetString(0), ts = r.GetString(1), approvedBy = r.GetString(2) }, releaseId, ts);
        var acks = db.Query("SELECT COUNT(*) FROM recipients WHERE release_id=$a AND ack_at<>'' AND ack_at<=$b", r => r.GetInt32(0), releaseId, ts).Single();
        var marks = db.Query("SELECT ts FROM entry_history WHERE release_id=$a UNION SELECT ts FROM seals WHERE release_id=$a ORDER BY 1", r => r.GetString(0), releaseId)
            .Where(m => until is null || string.CompareOrdinal(m, until) <= 0).ToList();
        return new
        {
            ts, entries, seals, acks, marks,
            approved = entries.Count(e => e.status == Statuses.Approved),
            risk = Risk.Max(entries.Select(e => e.risk ?? "Offen")),
        };
    }
}
