using System.Net.Mail;
using System.Security.Claims;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record CustomerNewIn(string? Name);
public sealed record CustomerIn(string? ShortName, string? HeatNames, string? Notes, int? RhythmNth, int? RhythmWeekday, int? RhythmLead, int[]? Announce,
    // Stempel des Stands, der bearbeitet wurde (siehe EditStamp). null: ohne Prüfung.
    string? Stamp = null);
public sealed record CustomerNameIn(string? Name);
public sealed record CustomerLogoIn(string? Logo);
public sealed record ContactIn(string? Name, string? Email, string? Audience, string? Role);

/// <summary>Kundenkartei: alles zu einem Kunden auf einer Karte. Lesen für alle, Ändern für Autoren, Umbenennen und Löschen für Administratoren.</summary>
public static class CustomerApi
{
    private static object Summary(Db db, Customer c, DateOnly today)
    {
        var next = Customers.NextDate(c, today);
        long N(string sql) => db.Query(sql, r => r.GetInt64(0), c.Name).First();
        return new
        {
            c.Id, c.Name, c.ShortName, c.HasLogo, rhythm = Customers.RhythmText(c), hasRhythm = c.HasRhythm,
            next = next?.ToString("yyyy-MM-dd") ?? "", createOn = next?.AddDays(-c.RhythmLead).ToString("yyyy-MM-dd") ?? "",
            releases = N("SELECT COUNT(*) FROM releases WHERE customer=$a COLLATE NOCASE"),
            open = N("SELECT COUNT(*) FROM releases WHERE customer=$a COLLATE NOCASE AND archived_at=''"),
            apps = N("SELECT COUNT(*) FROM applications WHERE customer=$a AND status<>'Ausser Betrieb'"),
            recurring = N("SELECT COUNT(*) FROM applications WHERE customer=$a AND recurring=1 AND status<>'Ausser Betrieb'"),
            contacts = db.Query("SELECT COUNT(*) FROM customer_contacts WHERE customer_id=$a", r => r.GetInt64(0), c.Id).First(),
            freezes = N("SELECT COUNT(*) FROM freeze_windows WHERE customer=$a COLLATE NOCASE"),
            links = db.Query("SELECT COUNT(*) FROM auditor_links WHERE customer=$a COLLATE NOCASE AND revoked_at='' AND expires>$b", r => r.GetInt64(0), c.Name, AppClock.UtcNow.ToString("o")).First(),
            snapshots = N("SELECT COUNT(*) FROM inventory_snapshots WHERE customer=$a"),
        };
    }

    public sealed record CustomerUsage(long Releases, long Apps, long Links, long Snapshots)
    {
        public long Total => Releases + Apps + Links + Snapshots;
        public string Text => string.Join(", ", new[] { Releases > 0 ? Releases + " Releases" : "", Apps > 0 ? Apps + " Applikationen" : "", Links > 0 ? Links + " Prüfer-Links" : "", Snapshots > 0 ? Snapshots + " Inventare" : "" }.Where(x => x.Length > 0));
    }

    /// <summary>Was an einer Karte hängt und das Löschen verhindert (alle Releases und Applikationen, auch archivierte und ausser Betrieb).</summary>
    private static CustomerUsage Usage(Db db, string name) => Usage(sql => db.Query(sql, r => r.GetInt64(0), name).First());

    private static CustomerUsage Usage(Db.Tx tx, string name) => Usage(sql => (long)tx.Scalar(sql, name)!);

    private static CustomerUsage Usage(Func<string, long> N)
    {
        return new(N("SELECT COUNT(*) FROM releases WHERE trim(customer)=$a COLLATE NOCASE"), N("SELECT COUNT(*) FROM applications WHERE trim(customer)=$a COLLATE NOCASE"),
            N("SELECT COUNT(*) FROM auditor_links WHERE trim(customer)=$a COLLATE NOCASE"), N("SELECT COUNT(*) FROM inventory_snapshots WHERE trim(customer)=$a COLLATE NOCASE"));
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/customers", (Db db) =>
        {
            Customers.Sync(db);
            var today = AppClock.Today;
            return Customers.All(db).Select(c => Summary(db, c, today));
        });

        app.MapGet("/api/customers/{id:long}", (long id, ClaimsPrincipal u, Db db) =>
        {
            // Kontakte (E-Mail) sehen nur, wer am Release arbeitet; Prüfer-Links nur Administratoren (wie bei Empfängern und /api/auditor-links).
            var work = u.IsInRole(Roles.Author) || u.IsInRole(Roles.Reviewer) || u.IsInRole(Roles.Approver) || u.IsInRole(Roles.Admin);
            var admin = u.IsInRole(Roles.Admin);
            var c = Customers.Get(db, id);
            if (c is null) return Results.NotFound();
            var now = AppClock.UtcNow.ToString("o");
            var today = AppClock.Today;
            var upcoming = new List<string>();
            for (DateOnly? d = Customers.NextDate(c, today); d is { } x && upcoming.Count < 3; d = Customers.NextDate(c, x.AddDays(1))) upcoming.Add(x.ToString("yyyy-MM-dd"));
            return Results.Ok(new
            {
                summary = Summary(db, c, today), usage = Usage(db, c.Name), c.HeatNames, c.Notes, c.RhythmNth, c.RhythmWeekday, c.RhythmLead, announce = Announce.ParseDays(c.Announce),
                announceChoices = Announce.Choices, upcoming, c.UpdatedAt, c.UpdatedBy, stamp = EditStamp.Of(c),
                logo = db.Query("SELECT logo FROM customers WHERE id=$a", r => r.GetString(0), id).First(),
                contacts = !work ? [] : db.Query("SELECT id, name, email, audience, role FROM customer_contacts WHERE customer_id=$a ORDER BY audience, name",
                    r => new { id = r.GetInt64(0), name = r.GetString(1), email = r.GetString(2), audience = r.GetString(3), r = r.GetString(4) }, id)
                    .Select(x => new { x.id, x.name, x.email, x.audience, audienceLabel = DistributionApi.Audiences.GetValueOrDefault(x.audience, x.audience), role = x.r }),
                freezes = db.Query("SELECT id, name, start_date, end_date, customer FROM freeze_windows WHERE customer='' OR customer=$a COLLATE NOCASE ORDER BY start_date",
                    r => new { id = r.GetInt64(0), name = r.GetString(1), start = r.GetString(2), end = r.GetString(3), own = r.GetString(4).Length > 0 }, c.Name),
                apps = db.Query("SELECT id, name, version, recurring, status FROM applications WHERE customer=$a ORDER BY recurring DESC, name",
                    r => new { id = r.GetInt64(0), name = r.GetString(1), version = r.GetString(2), recurring = r.GetInt64(3) != 0, status = r.GetString(4) }, c.Name),
                links = !admin ? [] : db.Query("SELECT id, name, expires, revoked_at FROM auditor_links WHERE customer=$a COLLATE NOCASE ORDER BY id DESC",
                    r => new { id = r.GetInt64(0), name = r.GetString(1), expires = r.GetString(2), active = r.GetString(3).Length == 0 && string.CompareOrdinal(r.GetString(2), now) > 0 }, c.Name),
                releases = db.Query("SELECT id, name, planned, status, archived_at FROM releases WHERE customer=$a COLLATE NOCASE ORDER BY planned DESC, id DESC LIMIT 8",
                    r => new { id = r.GetInt64(0), name = r.GetString(1), planned = r.GetString(2), status = r.GetString(3), archived = r.GetString(4).Length > 0 }, c.Name),
                snapshots = db.Query("SELECT id, computer, taken_at, read_at, file FROM inventory_snapshots WHERE customer=$a ORDER BY read_at DESC, id DESC LIMIT 10",
                    r => new { id = r.GetInt64(0), computer = r.GetString(1), takenAt = r.GetString(2), readAt = r.GetString(3), file = r.GetString(4) }, c.Name),
            });
        });

        app.MapPost("/api/customers", (CustomerNewIn input, ClaimsPrincipal u, Db db) =>
        {
            var name = input.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > Limits.Name) return Http.Fail(400, "Name fehlt oder ist zu lang.");
            // Namen, die irgendwo stehen, aber noch keine Karte haben (z. B. nach einer Wiederherstellung), zuerst als Karte anlegen:
            // so fällt ein Zusammenlegen zweier Kunden unten als Konflikt auf.
            Customers.Sync(db);
            return db.Write(tx =>
            {
                if (Customers.Find(tx, name) is { } c) return Http.Fail(409, $"Den Kunden «{c.Name}» gibt es schon.");
                var id = tx.Insert("INSERT INTO customers(name, updated_at, updated_by) VALUES($a,$b,$c)", name, AppClock.UtcNow.ToString("o"), u.Login());
                tx.Audit(u.Login(), "Kunde angelegt", $"#{id} {name}");
                return Results.Ok(new { id });
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPut("/api/customers/{id:long}", (long id, CustomerIn input, ClaimsPrincipal u, Db db) =>
        {
            var shortName = input.ShortName?.Trim() ?? "";
            var heat = string.Join(", ", (input.HeatNames ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase));
            var notes = input.Notes?.Trim() ?? "";
            int nth = input.RhythmNth ?? 0, wd = input.RhythmWeekday ?? 0, lead = input.RhythmLead ?? 21;
            if (shortName.Length > 60) return Http.Fail(400, "Kurzname ist länger als 60 Zeichen.");
            if (heat.Length > 1000 || notes.Length > Limits.Text) return Http.Fail(400, "Namen im Ticket-System oder Notizen sind zu lang.");
            if (nth is < 0 or > 5 || wd is < 0 or > 7 || (nth == 0) != (wd == 0)) return Http.Fail(400, "Rhythmus: Woche (1. bis 4. oder letzte) und Wochentag zusammen wählen, oder beides leer lassen.");
            if (lead is < 1 or > Customers.MaxLead) return Http.Fail(400, $"Vorlauf muss zwischen 1 und {Customers.MaxLead} Tagen liegen.");
            var announce = Announce.JoinDays(input.Announce ?? []);
            return db.Write(tx =>
            {
                var old = tx.Read($"SELECT {Customer.Columns} FROM customers WHERE id=$a", Customer.Read, id).FirstOrDefault();
                if (old is null) return Results.NotFound();
                if (!EditStamp.Fits(input.Stamp, EditStamp.Of(old))) return EditStamp.Conflict("Die Kundenkartei", old.UpdatedBy);
                tx.Exec("UPDATE customers SET short_name=$a, heat_names=$b, notes=$c, rhythm_nth=$d, rhythm_weekday=$e, rhythm_lead=$f, announce=$g, updated_at=$h, updated_by=$i WHERE id=$j",
                    shortName, heat, notes, nth, wd, lead, announce, AppClock.UtcNow.ToString("o"), u.Login(), id);
                var now = tx.Read($"SELECT {Customer.Columns} FROM customers WHERE id=$a", Customer.Read, id).First();
                var changes = new List<string>();
                if (old.ShortName != now.ShortName) changes.Add($"Kurzname «{now.ShortName}»");
                if (old.HeatNames != now.HeatNames) changes.Add($"Namen im Ticket-System «{now.HeatNames}»");
                if (old.Notes != now.Notes) changes.Add("Notizen");
                if ((old.RhythmNth, old.RhythmWeekday, old.RhythmLead) != (now.RhythmNth, now.RhythmWeekday, now.RhythmLead)) changes.Add($"Rhythmus: {Customers.RhythmText(now)}");
                if (old.Announce != now.Announce) changes.Add($"Vorankündigung {(now.Announce.Length > 0 ? now.Announce + " Tage vorher" : "aus")}");
                if (changes.Count > 0) tx.Audit(u.Login(), "Kundenkartei geändert", $"#{id} {now.Name}: {string.Join("; ", changes)}");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        // Umbenennen ändert den Namen überall, wo er als Text steht, in einer Änderung.
        app.MapPut("/api/customers/{id:long}/name", (long id, CustomerNameIn input, ClaimsPrincipal u, Db db) =>
        {
            var name = input.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > Limits.Name) return Http.Fail(400, "Name fehlt oder ist zu lang.");
            return db.Write(tx =>
            {
                var c = tx.Read($"SELECT {Customer.Columns} FROM customers WHERE id=$a", Customer.Read, id).FirstOrDefault();
                if (c is null) return Results.NotFound();
                if (c.Name == name) return Results.Ok();
                if (Customers.Find(tx, name) is { } other && other.Id != id) return Http.Fail(409, $"Den Kunden «{other.Name}» gibt es schon.");
                var clash = tx.Read("SELECT a.name FROM applications a WHERE a.customer=$a COLLATE NOCASE AND EXISTS (SELECT 1 FROM applications b WHERE b.customer=$b COLLATE NOCASE AND b.name=a.name)",
                    r => r.GetString(0), c.Name, name);
                if (clash.Count > 0 && !c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return Http.Fail(409, $"Applikation «{clash[0]}» gibt es bei beiden Namen. Zuerst bereinigen.");
                // Verschiedene Schreibweisen (z. B. «Acme» und «ACME») waren für Prüfer-Links bisher getrennte Kunden.
                // Umbenennen würde sie zusammenlegen und damit den Zugriff der Links erweitern: erst bewusst bereinigen.
                var spellings = tx.Read("""
                    SELECT DISTINCT trim(customer) FROM releases WHERE trim(customer)=$a COLLATE NOCASE
                    UNION SELECT DISTINCT trim(customer) FROM auditor_links WHERE trim(customer)=$a COLLATE NOCASE
                    """, r => r.GetString(0), c.Name).Distinct(StringComparer.Ordinal).ToList();
                if (spellings.Count > 1) return Http.Fail(409, "Der Kunde steht in mehreren Schreibweisen in Releases oder Prüfer-Links (" + string.Join(", ", spellings.Select(x => $"«{x}»")) + "). Bitte zuerst vereinheitlichen.");
                var n = 0;
                foreach (var t in new[] { "releases", "applications", "auditor_links", "freeze_windows", "inventory_snapshots" })
                    n += tx.Exec($"UPDATE {t} SET customer=$a WHERE trim(customer)=$b COLLATE NOCASE", name, c.Name);
                // Gemerkte Zuordnungen aus dem Inventar hängen am Kundennamen.
                var prefix = InventoryReader.AliasPrefix + c.Name.Trim().ToLowerInvariant() + "|";
                var aliases = tx.Read("SELECT key, value FROM settings WHERE lower(key) LIKE lower($a) ESCAPE '!'", r => (r.GetString(0), r.GetString(1)), Data.SqlDialect.LikeLiteral(prefix) + "%")
                    .Where(x => x.Item1.StartsWith(prefix, StringComparison.Ordinal)).ToList();
                foreach (var (k, v) in aliases)
                {
                    tx.Exec("DELETE FROM settings WHERE key=$a", k);
                    var moved = InventoryReader.AliasPrefix + name.ToLowerInvariant() + "|" + k[prefix.Length..];
                    if (moved.Length <= InventoryReader.MaxAliasKey) tx.SetSetting(moved, v);
                }
                // Was der Autopilot für den Kunden gelernt hat, hängt am Prüfwert des Namens: mit umziehen.
                PilotLearn.Rename(tx, c.Name, name);
                tx.Exec("UPDATE customers SET name=$a, updated_at=$b, updated_by=$c WHERE id=$d", name, AppClock.UtcNow.ToString("o"), u.Login(), id);
                tx.Audit(u.Login(), "Kunde umbenannt", $"#{id} «{c.Name}» → «{name}», {n} Datensätze angepasst. Versiegelte Fassungen behalten den alten Namen.");
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Admin);

        app.MapDelete("/api/customers/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var c = tx.Read($"SELECT {Customer.Columns} FROM customers WHERE id=$a", Customer.Read, id).FirstOrDefault();
            if (c is null) return Results.NotFound();
            var u1 = Usage(tx, c.Name);
            if (u1.Total > 0) return Http.Fail(409, "Der Kunde hat noch " + u1.Text + " und bleibt in der Kartei.");
            var freezes = tx.Read("SELECT name || ' ' || start_date || '–' || end_date FROM freeze_windows WHERE trim(customer)=$a COLLATE NOCASE", r => r.GetString(0), c.Name);
            tx.Exec("DELETE FROM freeze_windows WHERE trim(customer)=$a COLLATE NOCASE", c.Name);
            tx.Exec("DELETE FROM customers WHERE id=$a", id);
            tx.Audit(u.Login(), "Kunde gelöscht", $"#{id} {c.Name}" + (freezes.Count > 0 ? "; mit Freeze-Fenstern: " + string.Join("; ", freezes) : ""));
            return Results.Ok();
        })).RequireAuthorization(Roles.Admin);

        // Kunden und Kontakte aus Excel/CSV: lesen (Zuordnung vorschlagen), Vorschau, speichern.
        app.MapPost("/api/customers/import/read", async (string? name, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest("Dateiname fehlt");
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = AdminApi.ImportMaxBytes;
            using var ms = new MemoryStream();
            try { await ctx.Request.Body.CopyToAsync(ms); }
            catch (BadHttpRequestException) { return Results.BadRequest("Die Datei ist grösser als 20 MB."); }
            if (ms.Length == 0) return Results.BadRequest("Die Datei ist leer.");
            ms.Position = 0;
            var file = Path.GetFileName(name);
            try
            {
                var tables = TableReader.Read(file, ms);
                return Results.Ok(new
                {
                    file, choices = CustomerImport.Choices, audiences = DistributionApi.Audiences.Select(a => new { key = a.Key, label = a.Value }),
                    tables = tables.Select(t => new
                    {
                        t.Name, t.Header, t.Rows, t.Lines, usable = CustomerImport.IsCustomerTable(t.Header), contacts = CustomerImport.LooksLikeContacts(t.Header),
                        mapping = CustomerImport.Suggest(t.Header).Select(s => new { field = s.Field, sure = s.Sure }),
                    }),
                });
            }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/customers/import/preview", (CustomerImportRequest r, Db db) =>
        {
            try { return Results.Ok(CustomerImport.Preview(db, r)); }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AdminApi.ImportMaxBytes)).RequireAuthorization(Roles.Author);

        app.MapPost("/api/customers/import/commit", (CustomerImportRequest r, ClaimsPrincipal u, Db db) =>
        {
            try { return Results.Ok(CustomerImport.Commit(db, r, u.Login())); }
            catch (ImportException e) { return Results.BadRequest(e.Message); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AdminApi.ImportMaxBytes)).RequireAuthorization(Roles.Author);

        // Vorschläge für «Verantwortliche Person» im Eintrag: erst die Kontakte des Kunden dieses Release, dann Benutzer, dann Kontakte anderer Kunden.
        app.MapGet("/api/releases/{id:long}/owner-suggestions", (long id, Db db) =>
        {
            var customer = (db.Query("SELECT customer FROM releases WHERE id=$a", r => r.GetString(0), id).FirstOrDefault() ?? "").Trim();
            var contacts = db.Query("SELECT k.name, k.role, c.name FROM customer_contacts k JOIN customers c ON c.id=k.customer_id ORDER BY k.name", r => (Name: r.GetString(0), Role: r.GetString(1), Customer: r.GetString(2)));
            var users = db.Query("SELECT display FROM users WHERE display<>'' ORDER BY display", r => r.GetString(0));
            var own = contacts.Where(k => string.Equals(k.Customer, customer, StringComparison.OrdinalIgnoreCase)).ToList();
            var list = new List<(string Name, string Detail, string Group)>();
            list.AddRange(own.Select(k => (k.Name, string.Join(" · ", new[] { k.Role, k.Customer }.Where(x => x.Length > 0)), "Kontakt " + k.Customer)));
            list.AddRange(users.Select(u => (u, "Benutzer", "Benutzer")));
            list.AddRange(contacts.Except(own).Select(k => (k.Name, string.Join(" · ", new[] { k.Role, k.Customer }.Where(x => x.Length > 0)), "Kontakt andere Kunden")));
            return list.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(300).Select(x => new { name = x.Name, detail = x.Detail, group = x.Group });
        }).RequireAuthorization(Roles.Author);

        app.MapPut("/api/customers/{id:long}/logo", (long id, CustomerLogoIn input, ClaimsPrincipal u, Db db) =>
        {
            var logo = input.Logo?.Trim() ?? "";
            byte[]? bytes = null;
            if (logo.Length > 0)
            {
                var (b, err) = Customers.ParseLogo(logo);
                if (err is not null) return Http.Fail(400, err);
                bytes = b;
            }
            return db.Write(tx =>
            {
                var name = tx.Scalar("SELECT name FROM customers WHERE id=$a", id) as string;
                if (name is null) return Results.NotFound();
                tx.Exec("UPDATE customers SET logo=$a, updated_at=$b, updated_by=$c WHERE id=$d", logo, AppClock.UtcNow.ToString("o"), u.Login(), id);
                tx.Audit(u.Login(), logo.Length > 0 ? "Kundenlogo gesetzt" : "Kundenlogo entfernt", $"#{id} {name}"
                    + (bytes is not null ? $", {bytes.Length / 1024} KB, SHA-256 {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}" : ""));
                return Results.Ok();
            });
        }).RequireAuthorization(Roles.Author);

        app.MapPost("/api/customers/{id:long}/contacts", (long id, ContactIn input, ClaimsPrincipal u, Db db) =>
        {
            var name = input.Name?.Trim() ?? "";
            var email = input.Email?.Trim() ?? "";
            var audience = input.Audience ?? "";
            var role = input.Role?.Trim() ?? "";
            if (name.Length == 0 || name.Length > Limits.Name) return Http.Fail(400, "Name fehlt oder ist zu lang.");
            if (email.Length > Limits.Name || !MailAddress.TryCreate(email, out _)) return Http.Fail(400, "Ungültige E-Mail-Adresse.");
            if (!DistributionApi.Audiences.ContainsKey(audience)) return Http.Fail(400, "Zielgruppe muss it, fach oder mgmt sein.");
            if (role.Length > Limits.Name) return Http.Fail(400, "Rolle ist zu lang.");
            return db.Write(tx =>
            {
                var cname = tx.Scalar("SELECT name FROM customers WHERE id=$a", id) as string;
                if (cname is null) return Results.NotFound();
                if (tx.Scalar("SELECT 1 FROM customer_contacts WHERE customer_id=$a AND lower(email)=lower($b) AND audience=$c", id, email, audience) is not null)
                    return Http.Fail(409, "Diese Adresse steht für diese Zielgruppe schon in der Kartei.");
                var cid = tx.Insert("INSERT INTO customer_contacts(customer_id, name, email, audience, role) VALUES($a,$b,$c,$d,$e)", id, name, email, audience, role);
                tx.Audit(u.Login(), "Kontakt in Kundenkartei", $"Kunde #{id} {cname}: {email} ({DistributionApi.Audiences[audience]})");
                return Results.Ok(new { id = cid });
            });
        }).RequireAuthorization(Roles.Author);

        app.MapDelete("/api/customer-contacts/{id:long}", (long id, ClaimsPrincipal u, Db db) => db.Write(tx =>
        {
            var email = tx.Scalar("SELECT email FROM customer_contacts WHERE id=$a", id) as string;
            if (email is null) return Results.NotFound();
            tx.Exec("DELETE FROM customer_contacts WHERE id=$a", id);
            tx.Audit(u.Login(), "Kontakt aus Kundenkartei entfernt", $"#{id} {email}");
            return Results.Ok();
        })).RequireAuthorization(Roles.Author);

        // Empfänger eines Release aus der Kartei übernehmen (fehlende Adressen pro Zielgruppe).
        app.MapPost("/api/releases/{id:long}/recipients/from-customer", (long id, ClaimsPrincipal u, Db db) =>
        {
            var r = ReleaseApi.Get(db, id);
            if (r is null) return Results.NotFound();
            var c = Customers.Find(db, r.Customer);
            if (c is null) return Http.Fail(404, "Für diesen Kunden gibt es keine Karteikarte.");
            return db.Write(tx =>
            {
                var have = tx.Read("SELECT lower(email) || '|' || audience FROM recipients WHERE release_id=$a", x => x.GetString(0), id).ToHashSet();
                var add = tx.Read("SELECT name, email, audience FROM customer_contacts WHERE customer_id=$a ORDER BY id", x => (x.GetString(0), x.GetString(1), x.GetString(2)), c.Id)
                    .Where(x => !have.Contains(x.Item2.ToLowerInvariant() + "|" + x.Item3)).ToList();
                foreach (var (n, e, a) in add) tx.Exec("INSERT INTO recipients(release_id, name, email, audience) VALUES($a,$b,$c,$d)", id, n, e, a);
                if (add.Count > 0) tx.Audit(u.Login(), "Empfänger aus Kundenkartei", $"Release #{id}: {add.Count} Empfänger von {c.Name}");
                return Results.Ok(new { added = add.Count });
            });
        }).RequireAuthorization(Roles.Author);

        // Rhythmus sofort prüfen statt auf den stündlichen Lauf zu warten.
        app.MapPost("/api/rhythms/run", (Db db, ILoggerFactory logs) =>
            // Ein Fehler bei einem Kunden hält die anderen nicht auf (wie beim stündlichen Lauf).
            Results.Ok(Autopilot.RunRhythms(db, AppClock.Today, (customer, e) => logs.CreateLogger("Rhythmus").LogError(e, "Rhythmus für {Customer} fehlgeschlagen", customer))
                .Select(x => new { customer = x.Customer, releaseId = x.ReleaseId, planned = x.Planned, entries = x.Entries })))
            .RequireAuthorization(Roles.Admin);
    }
}
