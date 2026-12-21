using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// Dokumente als Testnachweis an einem Eintrag: hochladen, auflisten, herunterladen, entfernen. Hochladen und Entfernen
/// zählen wie eine Änderung am Eintrag (neue Revision, eine Freigabe wird aufgehoben, Momentaufnahme, Audit mit Prüfsumme).
/// Archivierte Releases sperrt <see cref="ArchiveGuard"/> (Pfad /api/entries/…). Die Dateien erscheinen nie in der
/// Kundenansicht, auf Empfängerlinks, in Prüfer-Links oder in Daten für die KI.
/// </summary>
public static class EntryFileApi
{
    private static readonly string[] Cols = ["id", "name", "kind", "size", "sha256", "uploaded_by", "uploaded_at"];

    public static object Row(System.Data.Common.DbDataReader r) => new
    {
        id = r.GetInt64(0), name = r.GetString(1), kind = r.GetString(2), size = r.GetInt64(3), sha256 = r.GetString(4),
        uploadedBy = r.GetString(5), uploadedAt = r.GetString(6),
    };

    public static List<object> List(Db db, long entryId) =>
        db.Query($"SELECT {string.Join(", ", Cols)} FROM entry_files WHERE entry_id=$a ORDER BY id", Row, entryId);

    /// <summary>Wie beim Speichern im Formular: neue Revision, eine Freigabe wird aufgehoben, Momentaufnahme, Release wieder offen.</summary>
    private static (long Rev, string Status) Touch(Db.Tx tx, Entry cur, string user)
    {
        tx.Exec("UPDATE entries SET rev=rev+1, status=CASE WHEN status=$a THEN $b ELSE status END WHERE id=$c", Statuses.Approved, Statuses.Review, cur.Id);
        tx.InsertIgnore("authors", ["release_id", "entry_id", "user"], ["release_id", "entry_id", "user"], cur.ReleaseId, cur.Id, user);
        EntryApi.Snapshot(tx, cur.Id, user);
        EntryApi.Reopen(tx, cur.ReleaseId, user);
        return (cur.Rev + 1, cur.Status == Statuses.Approved ? Statuses.Review : cur.Status);
    }

    private static Entry? Get(Db db, long id) => db.Query($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).FirstOrDefault();

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/entries/{id:long}/files", (long id, Db d) =>
            Get(d, id) is null ? Results.NotFound() : Results.Ok(List(d, id)));

        // Die Datei kommt als Rohdaten, der Name im Kopf X-File-Name (URL-kodiert, damit Umlaute ankommen).
        app.MapPost("/api/entries/{id:long}/files", async (long id, HttpContext ctx, ClaimsPrincipal u, Db d, Notifier notifier, IConfiguration cfg) =>
        {
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = EvidenceFiles.MaxBytes + 64 * 1024;
            if (ctx.Request.ContentLength > EvidenceFiles.MaxBytes)
                return Http.Fail(413, $"Die Datei ist grösser als {EvidenceFiles.MaxBytes / 1024 / 1024} MB.");
            byte[] content;
            try
            {
                using var ms = new MemoryStream();
                var buffer = new byte[81920];
                int n;
                while ((n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
                {
                    if (ms.Length + n > EvidenceFiles.MaxBytes) return Http.Fail(413, $"Die Datei ist grösser als {EvidenceFiles.MaxBytes / 1024 / 1024} MB.");
                    ms.Write(buffer, 0, n);
                }
                content = ms.ToArray();
            }
            catch (BadHttpRequestException) { return Http.Fail(413, $"Die Datei ist grösser als {EvidenceFiles.MaxBytes / 1024 / 1024} MB."); }

            string rawName;
            try { rawName = Uri.UnescapeDataString(ctx.Request.Headers["X-File-Name"].ToString()); }
            catch (UriFormatException) { return Results.BadRequest("Der Dateiname ist ungültig."); }
            var (file, error) = EvidenceFiles.Check(rawName, content);
            if (file is null) return Results.BadRequest(error);
            var hash = Convert.ToHexString(SHA256.HashData(content));
            var user = u.Login();
            var reopened = false;
            var result = d.Write(tx =>
            {
                var cur = Get(d, id);
                if (cur is null) return Results.NotFound();
                if (cur.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{cur.LockedBy} bearbeitet diesen Eintrag gerade.");
                var count = Convert.ToInt64(tx.Scalar("SELECT COUNT(*) FROM entry_files WHERE entry_id=$a", id));
                if (count >= EvidenceFiles.MaxPerEntry)
                    return Http.Fail(409, $"Ein Eintrag hat höchstens {EvidenceFiles.MaxPerEntry} Dokumente. Bitte zuerst eines entfernen.");
                var now = AppClock.UtcNow.ToString("o");
                var fid = tx.Insert("""
                    INSERT INTO entry_files(entry_id, release_id, name, kind, content_type, size, sha256, uploaded_by, uploaded_at, content)
                    VALUES($a,$b,$c,$d,$e,$f,$g,$h,$i,$j)
                    """, id, cur.ReleaseId, file.Name, file.Kind, file.ContentType, (long)content.Length, hash, user, now, content);
                var (rev, status) = Touch(tx, cur, user);
                var back = cur.Status == Statuses.Approved;
                reopened = back;
                tx.Audit(user, "Testnachweis hochgeladen", $"Eintrag #{id}, Release #{cur.ReleaseId}, Dokument #{fid} «{file.Name}», {EvidenceFiles.Size(content.Length)}, SHA-256 {hash}"
                    + (back ? $", Freigabe aufgehoben: {Statuses.Approved} → {Statuses.Review}" : ""));
                return Results.Ok(new
                {
                    file = new { id = fid, name = file.Name, kind = file.Kind, size = (long)content.Length, sha256 = hash, uploadedBy = user, uploadedAt = now },
                    rev, status,
                });
            });
            if (reopened) EntryApi.ReviewAgain(notifier, d, cfg, ctx, u, [id]);
            return result;
        }).RequireAuthorization(Roles.Author);

        // Immer als Anhang mit festem Inhaltstyp: Der Browser zeigt oder führt nichts aus der Datei selbst aus.
        app.MapGet("/api/entries/{id:long}/files/{fid:long}", (long id, long fid, ClaimsPrincipal u, Db d, HttpContext ctx) =>
        {
            // Der Download schreibt ins Audit: Eine fremde Seite (Bild-Link, Windows-Anmeldung geht mit) soll keine Einträge erzeugen.
            if (ctx.Request.Headers["Sec-Fetch-Site"].ToString() is { Length: > 0 } site && site is not ("same-origin" or "none"))
                return Results.StatusCode(403);
            var row = d.Query("SELECT name, content_type, sha256, release_id, content FROM entry_files WHERE id=$a AND entry_id=$b",
                r => (Name: r.GetString(0), Type: r.GetString(1), Hash: r.GetString(2), Rid: r.GetInt64(3), Content: (byte[])r.GetValue(4)), fid, id).FirstOrDefault();
            if (row.Name is null) return Results.NotFound();
            d.Write(tx => { tx.Audit(u.Login(), "Testnachweis heruntergeladen", $"Eintrag #{id}, Release #{row.Rid}, Dokument #{fid} «{row.Name}», SHA-256 {row.Hash}"); return 0; });
            return Results.File(row.Content, row.Type, row.Name);
        });

        app.MapDelete("/api/entries/{id:long}/files/{fid:long}", (long id, long fid, ClaimsPrincipal u, Db d, Notifier notifier, IConfiguration cfg, HttpContext ctx) =>
        {
            var user = u.Login();
            var reopened = false;
            var result = d.Write(tx =>
            {
                var cur = Get(d, id);
                if (cur is null) return Results.NotFound();
                if (cur.LockedFor(user, AppClock.UtcNow)) return Http.Fail(423, $"{cur.LockedBy} bearbeitet diesen Eintrag gerade.");
                var row = tx.Read("SELECT name, sha256 FROM entry_files WHERE id=$a AND entry_id=$b", r => (Name: r.GetString(0), Hash: r.GetString(1)), fid, id).FirstOrDefault();
                if (row.Name is null) return Results.NotFound();
                tx.Exec("DELETE FROM entry_files WHERE id=$a", fid);
                var (rev, status) = Touch(tx, cur, user);
                var back = cur.Status == Statuses.Approved;
                reopened = back;
                tx.Audit(user, "Testnachweis entfernt", $"Eintrag #{id}, Release #{cur.ReleaseId}, Dokument #{fid} «{row.Name}», SHA-256 {row.Hash}"
                    + (back ? $", Freigabe aufgehoben: {Statuses.Approved} → {Statuses.Review}" : ""));
                return Results.Ok(new { rev, status });
            });
            if (reopened) EntryApi.ReviewAgain(notifier, d, cfg, ctx, u, [id]);
            return result;
        }).RequireAuthorization(Roles.Author);
    }
}
