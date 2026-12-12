using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Domain;

/// <summary>Eine Beispieldatei der Demo: Dateiname im ZIP, was drin ist, wohin sie geht.</summary>
public sealed record DemoFile(string Prefix, string Label, string Content, string Target);

/// <summary>Was die Demo-Datenbank enthält, für Anzeige und Audit-Trail.</summary>
public sealed record DemoSummary(int Apps, int Customers, int Contacts, int Changes, int Incidents, int Problems, int Releases, bool SecondStand)
{
    public string Text => $"{Apps} Applikationen, {Customers} Kunden mit {Contacts} Kontakten, {Changes} Changes, {Incidents} Incidents, {Problems} Problems, {Releases} Releases";
}

/// <summary>
/// Füllt eine neue Demo-Datenbank mit den erfundenen Beispieldaten aus tools/beispiele/ReleaseMaster-Testdaten.zip (ins Programm
/// eingebettet). Alle Dateien gehen durch dieselben Importe wie im Alltag (Applikationen, Kunden, Heat-Export), danach entstehen
/// drei Releases in verschiedenen Phasen. Die Benutzer werden aus der echten Datenbank übernommen, damit alle sich wie gewohnt
/// anmelden; dazu kommen drei erfundene Personen, die als Autorin, Prüfer und Freigeber in den Beispieldaten stehen.
/// </summary>
public static class DemoSeed
{
    public const string Resource = "ReleaseMaster.Demo.Testdaten.zip";

    /// <summary>Change-Export Stand 2 (Nachimport) kommt erst auf Knopfdruck, damit sich der Abgleich vorführen lässt.</summary>
    public const string SecondStandMeta = "demo_stand2";

    public static readonly DemoFile[] Files =
    [
        new("Applikationsliste-Testdaten", "Applikationsliste", "35 Applikationen, 5 Kunden", "Applikationen, Kundenkartei"),
        new("Testkunden", "Testkunden", "8 Kunden, 20 Kontakte", "Kunden-Import: Kundenkartei und Zielgruppen"),
        new("Customer Export", "Customer Export (Heat)", "20 Kontaktpersonen", "Kunden-Import, Organization = Kunde"),
        new("Change Export to Excel - All Columns, inkl. Technology (Testdaten Stand 1)", "Change Export, Stand 1", "36 Changes", "Ticket-Import (Ivanti)"),
        new("Incident Export", "Incident Export", "40 Incidents", "Ticket-Import (Ivanti)"),
        new("Problem Export", "Problem Export", "21 Problems", "Ticket-Import (Ivanti)"),
        new("Change Export to Excel - All Columns, inkl. Technology (Testdaten Stand 2)", "Change Export, Stand 2", "Nachimport: Statuswechsel, neue und fehlende Changes", "Ticket-Import (Ivanti), auf Knopfdruck"),
    ];

    /// <summary>Erfundene Personen der Beispieldaten. Sie können sich nicht anmelden (gesperrt, ohne Passwort).</summary>
    public static readonly (string Login, string Display, string Roles)[] People =
    [
        ("demo.musterfrau", "Sandra Musterfrau", Roles.Author),
        ("demo.testmann", "Peter Testmann", Roles.Author + "," + Roles.Reviewer),
        ("demo.versuch", "Yannick Versuch", Roles.Reviewer + "," + Roles.Approver),
    ];
    private const string Author = "demo.musterfrau", Reviewer = "demo.testmann", Approver = "demo.versuch";

    /// <summary>Das eingebettete ZIP mit den sieben Beispieldateien.</summary>
    public static byte[] Zip()
    {
        using var s = typeof(DemoSeed).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException("Die Beispieldaten fehlen im Programm.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Datei aus dem ZIP, deren Name mit <paramref name="prefix"/> beginnt (ohne die Hilfsdateien von macOS).</summary>
    public static (string Name, byte[] Bytes) Read(string prefix)
    {
        using var zip = new ZipArchive(new MemoryStream(Zip()), ZipArchiveMode.Read);
        var e = zip.Entries.FirstOrDefault(x => !x.FullName.StartsWith("__MACOSX", StringComparison.Ordinal)
            && x.Name.StartsWith(prefix, StringComparison.Ordinal) && x.Name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Beispieldatei «{prefix}» fehlt.");
        using var s = e.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return (e.Name, ms.ToArray());
    }

    public static DemoSummary Summary(Db demo)
    {
        long N(string sql) => demo.Query(sql, r => r.GetInt64(0)).First();
        return new((int)N("SELECT COUNT(*) FROM applications"), (int)N("SELECT COUNT(*) FROM customers"), (int)N("SELECT COUNT(*) FROM customer_contacts"),
            (int)N("SELECT COUNT(*) FROM heat_changes"), (int)N("SELECT COUNT(*) FROM heat_incidents"), (int)N("SELECT COUNT(*) FROM heat_problems"),
            (int)N("SELECT COUNT(*) FROM releases"), N("SELECT COUNT(*) FROM meta WHERE key='" + SecondStandMeta + "'") > 0);
    }

    public static void Run(Db demo, Db real, string starter)
    {
        CopyUsers(real, demo, starter);
        foreach (var (login, display, roles) in People)
            demo.Write(tx =>
            {
                if (tx.InsertIgnore("users", ["login"], ["login", "display", "roles", "active"], login, display, roles, 0L) > 0)
                    tx.Audit(starter, "Benutzer angelegt", $"{login} (erfundene Person der Demo, ohne Anmeldung), Rollen: {roles}");
                return 0;
            });

        ImportApps(demo);
        ImportCustomers(demo, "Testkunden");
        ImportCustomers(demo, "Customer Export");
        ImportHeat(demo, Files[3].Prefix);
        ImportHeat(demo, "Incident Export");
        ImportHeat(demo, "Problem Export");
        var dates = Dates(DateOnly.FromDateTime(DateTime.Now));
        Prepare(demo, dates);
        Releases(demo, dates);
    }

    /// <summary>Einführungen der drei Releases, immer an einem Samstag (Vorgabe für Wartungstage): vor etwa zwei Wochen,
    /// in etwa zehn Tagen, in etwa einem Monat.</summary>
    private static (DateOnly Sealed, DateOnly Review, DateOnly Draft) Dates(DateOnly today)
    {
        static DateOnly Sat(DateOnly d) => d.AddDays(((int)DayOfWeek.Saturday - (int)d.DayOfWeek + 7) % 7);
        return (Sat(today.AddDays(-16)), Sat(today.AddDays(7)), Sat(today.AddDays(28)));
    }

    /// <summary>Spielt den Change-Export Stand 2 ein (Nachimport), wie über Einstellungen › Heat-Anbindung.</summary>
    public static (int Count, int Changed, int Removed) SecondStand(Db demo, string user)
    {
        if (!demo.IsDemo) throw new InvalidOperationException("Nur in der Demo-Datenbank.");
        var (kind, changes, file, sha) = ReadHeat(Files[6].Prefix);
        var (changed, removed) = HeatImport.Commit(demo, kind, changes, file, sha, user);
        demo.Write(tx => { tx.SetMeta(SecondStandMeta, DateTime.UtcNow.ToString("o")); return 0; });
        return (changes.Count, changed, removed);
    }

    /// <summary>Übernimmt die Benutzer mit Rollen, Passwort und Sitzungsstempel: Alle melden sich in der Demo an wie gewohnt,
    /// laufende Sitzungen bleiben gültig. Wer die Demo einschaltet, hat in ihr alle Rollen, um jeden Schritt zu zeigen.</summary>
    private static void CopyUsers(Db real, Db demo, string starter)
    {
        var columns = demo.Query("SELECT name FROM pragma_table_info('users')", r => r.GetString(0));
        var list = string.Join(", ", columns);
        var rows = real.Query($"SELECT {list} FROM users ORDER BY id", r =>
        {
            var v = new object[r.FieldCount];
            for (var i = 0; i < v.Length; i++) v[i] = r.IsDBNull(i) ? "" : r.GetValue(i);
            return v;
        });
        var everything = Roles.Join([Roles.Author, Roles.Reviewer, Roles.Approver, Roles.Admin]);
        var roleCol = columns.IndexOf("roles");
        var loginCol = columns.IndexOf("login");
        demo.Write(tx =>
        {
            foreach (var row in rows)
            {
                if (string.Equals(row[loginCol] as string, starter, StringComparison.OrdinalIgnoreCase)) row[roleCol] = everything;
                tx.Exec($"INSERT INTO users({list}) VALUES({string.Join(", ", columns.Select((_, i) => "$" + (char)('a' + i)))})", row);
            }
            tx.Audit(starter, "Demo-Daten angelegt", $"{rows.Count} Benutzer übernommen; {starter} hat in der Demo alle Rollen. Alle Namen, Firmen und Nummern der Beispieldaten sind erfunden.");
            return 0;
        });
    }

    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    private static void ImportApps(Db demo)
    {
        var (file, bytes) = Read(Files[0].Prefix);
        var t = TableReader.Read(file, new MemoryStream(bytes)).First();
        var mapping = AppImport.Suggest(t.Header).Select(s => s.Field).ToArray();
        var r = new ImportRequest(file, t.Name, t.Header, t.Rows, t.Lines, mapping, "", null, false, Sha(bytes), false);
        var preview = AppImport.Preview(demo, r);
        var values = preview.CriticalityValues.Where(c => c.Suggested.Length > 0).ToDictionary(c => c.Raw, c => c.Suggested);
        AppImport.Commit(demo, r with { Values = values }, Author);
    }

    private static void ImportCustomers(Db demo, string prefix)
    {
        var (file, bytes) = Read(prefix);
        var tables = TableReader.Read(file, new MemoryStream(bytes))
            .Where(t => CustomerImport.IsCustomerTable(t.Header))
            .Select(t => new CustomerImportTable(t.Name, t.Header, t.Rows, t.Lines, CustomerImport.Suggest(t.Header).Select(s => s.Field).ToArray()))
            .ToList();
        CustomerImport.Commit(demo, new CustomerImportRequest(file, tables, null), Author);
    }

    private static (string Kind, List<HeatChange> Changes, string File, string Sha) ReadHeat(string prefix)
    {
        var (file, bytes) = Read(prefix);
        var (kind, changes) = HeatImport.ReadAny(TableReader.Read(file, new MemoryStream(bytes)), null, new HeatReadInfo(), file);
        return (kind, changes, file, Sha(bytes).ToLowerInvariant());
    }

    private static void ImportHeat(Db demo, string prefix)
    {
        var (kind, changes, file, sha) = ReadHeat(prefix);
        HeatImport.Commit(demo, kind, changes, file, sha, Author);
    }

    /// <summary>Ticket aus dem Import: Nummer, Status, Betreff und Kunde (Spalte Organization).</summary>
    private sealed record Ticket(string Number, string Status, string Subject, string Customer);

    private static List<Ticket> Tickets(Db demo, string table) =>
        demo.Query($"SELECT number, status, subject, extra FROM {table} ORDER BY number", r =>
        {
            var extra = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(3)) ?? [];
            return new Ticket(r.GetString(0), r.GetString(1), r.GetString(2), HeatChangesApi.Pick(extra, ["organization", "organisation", "kunde"]));
        });

    /// <summary>Bis zu <paramref name="n"/> Tickets eines Kunden, bevorzugt in der Reihenfolge der genannten Status.</summary>
    private static string[] Pick(List<Ticket> all, string customer, string[] statuses, int n, ISet<string> used) =>
        all.Where(t => t.Customer == customer && !used.Contains(t.Number))
            .OrderBy(t => Array.IndexOf(statuses, t.Status) is var i && i >= 0 ? i : statuses.Length)
            .ThenBy(t => t.Number, StringComparer.Ordinal)
            .Take(n).Select(t => { used.Add(t.Number); return t.Number; }).ToArray();

    /// <summary>Kurznamen, «Immer dabei», ein Freeze-Fenster: was eine Person im Alltag einrichten würde.</summary>
    private static void Prepare(Db demo, (DateOnly Sealed, DateOnly Review, DateOnly Draft) dates)
    {
        demo.Write(tx =>
        {
            // «Immer dabei»: die ersten zwei aktiven Applikationen von zwei Kunden.
            foreach (var customer in new[] { "Beispielbank Testtal", "Musterwerke AG" })
            {
                var ids = tx.Read("SELECT id, name FROM applications WHERE customer=$a AND status='Aktiv' ORDER BY name LIMIT 2", r => (r.GetInt64(0), r.GetString(1)), customer);
                foreach (var (id, name) in ids)
                {
                    tx.Exec("UPDATE applications SET recurring=1 WHERE id=$a", id);
                    tx.Audit(Author, "Applikation geändert", $"{name} ({customer}): Immer dabei");
                }
            }
            // Zwischen dem Release in Prüfung und dem Entwurf: sichtbar im Kalender, ohne eines der beiden zu sperren.
            tx.Insert("INSERT INTO freeze_windows(name, start_date, end_date, customer) VALUES($a,$b,$c,'')",
                "Freeze Jahresabschluss (Beispiel)", dates.Review.AddDays(3).ToString("yyyy-MM-dd"), dates.Review.AddDays(12).ToString("yyyy-MM-dd"));
            tx.Audit(Author, "Freeze-Fenster angelegt", "Freeze Jahresabschluss (Beispiel)");
            return 0;
        });
        // Bestätigte Kurznamen für drei Changes: zeigen, wie aus dem Heat-Betreff ein lesbarer Titel wird.
        var changes = Tickets(demo, "heat_changes");
        var shorts = changes.Where(c => c.Customer is "Musterwerke AG" or "Beispielbank Testtal").Take(3).ToList();
        demo.Write(tx =>
        {
            foreach (var c in shorts)
            {
                var app = c.Subject.Contains(" - ", StringComparison.Ordinal) ? c.Subject[(c.Subject.LastIndexOf(" - ", StringComparison.Ordinal) + 3)..].Trim() : "";
                var what = c.Subject.Contains(" - ", StringComparison.Ordinal) ? c.Subject[..c.Subject.LastIndexOf(" - ", StringComparison.Ordinal)].Trim() : c.Subject;
                var title = app.Length > 0 ? $"{app}: {what}" : what;
                tx.Exec("UPDATE heat_changes SET short_title=$a, short_by=$b, short_at=$c WHERE number=$d", title, Reviewer, DateTime.UtcNow.ToString("o"), c.Number);
                tx.Audit(Reviewer, "Kurzname gesetzt", $"Change {c.Number}: «{title}», Betreff im Ticket-System «{c.Subject}»");
            }
            return 0;
        });
    }

    private static void Releases(Db demo, (DateOnly Sealed, DateOnly Review, DateOnly Draft) dates)
    {
        var changes = Tickets(demo, "heat_changes");
        var incidents = Tickets(demo, "heat_incidents");
        var problems = Tickets(demo, "heat_problems");
        var used = new HashSet<string>();
        static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

        // 1. Versiegelt: vor gut zwei Wochen eingeführt, alle Einträge geprüft und freigegeben.
        {
            const string customer = "Musterwerke AG";
            var rid = NewRelease(demo, $"Musterwerke {dates.Sealed:yyyy.MM}", customer, D(dates.Sealed));
            var ids = Attach(demo, rid, Pick(changes, customer, ["Implemented", "Approved"], 2, used),
                Pick(incidents, customer, ["Waiting for Release", "Verification"], 1, used), []);
            LinkApps(demo, rid, customer, ids);
            foreach (var id in ids) { Complete(demo, id, rollback: Risk.Rollbacks[0]); Move(demo, id, Statuses.Review, Author); Move(demo, id, Statuses.Approved, Reviewer); }
            demo.Write(tx =>
            {
                var r = ReleaseApi.Get(demo, rid)!;
                var (sid, version, hash) = ReleaseApi.WriteSeal(tx, demo, r, ReleaseApi.Entries(demo, rid), Approver, null, null);
                tx.Audit(Approver, "Release freigegeben und versiegelt", $"Release #{rid} {version}, Fassung #{sid}, Prüfwert {hash}");
                return 0;
            });
        }

        // 2. In Prüfung: in gut einer Woche geplant. Einiges ist geprüft, ein Eintrag hat noch Lücken, einer ist speziell zu testen.
        {
            const string customer = "Beispielbank Testtal";
            var rid = NewRelease(demo, $"Beispielbank Testtal {dates.Review:yyyy.MM}", customer, D(dates.Review));
            var ch = Pick(changes, customer, ["Ready for Implementation", "Implemented", "Pending Approval", "Active"], 3, used);
            var ids = Attach(demo, rid, ch, Pick(incidents, customer, ["Verification", "Waiting for Release", "Active"], 2, used),
                Pick(problems, customer, ["Waiting for Release", "Active"], 1, used));
            LinkApps(demo, rid, customer, ids);
            if (ch.Length > 0)
                demo.Write(tx =>
                {
                    var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE release_id=$a AND reference=$b", Entry.Read, rid, ch[0]).First();
                    EntryApi.SetSpecialTest(tx, e.Id, false, "", true, "Anmeldung mit Hardware-Token und Zahlungsfreigabe im Testsystem durchspielen.");
                    EntryApi.Snapshot(tx, e.Id, Author);
                    tx.Audit(Author, "Eintrag geändert", $"Eintrag #{e.Id}: speziell zu testen");
                    return 0;
                });
            for (var i = 0; i < ids.Count; i++)
            {
                if (i == ids.Count - 1) { Complete(demo, ids[i], rollback: "", test: ""); continue; }  // bleibt Entwurf mit Lücken
                Complete(demo, ids[i], rollback: i % 2 == 0 ? Risk.Rollbacks[0] : Risk.Rollbacks[1]);
                Move(demo, ids[i], Statuses.Review, Author);
                if (i < 2) Move(demo, ids[i], Statuses.Approved, Reviewer);
            }
        }

        // 3. Entwurf: in einem Monat geplant, gerade erst angelegt.
        {
            const string customer = "Testversicherung Nirgendwo";
            var rid = NewRelease(demo, $"Testversicherung {dates.Draft:yyyy.MM}", customer, D(dates.Draft));
            var ids = Attach(demo, rid, Pick(changes, customer, ["Planning", "Initialized", "Approved"], 2, used),
                Pick(incidents, customer, ["Waiting for Release", "Assigned"], 1, used), []);
            LinkApps(demo, rid, customer, ids);
        }
    }

    private static long NewRelease(Db demo, string name, string customer, string planned) =>
        demo.Write(tx => ReleaseApi.Create(tx, name, customer, planned, null, Author));

    private static List<long> Attach(Db demo, long rid, string[] changes, string[] incidents, string[] problems)
    {
        var ids = new List<long>();
        if (changes.Length > 0) ids.AddRange(HeatChangesApi.AttachTickets(demo, "changes", rid, changes, Author));
        if (incidents.Length > 0) ids.AddRange(HeatChangesApi.AttachTickets(demo, "incidents", rid, incidents, Author));
        if (problems.Length > 0) ids.AddRange(HeatChangesApi.AttachTickets(demo, "problems", rid, problems, Author));
        return ids;
    }

    /// <summary>Verknüpft die Applikationen des Kunden, deren Name in einem der Einträge vorkommt (zusätzlich zu «Immer dabei»).</summary>
    private static void LinkApps(Db demo, long rid, string customer, List<long> entryIds) => demo.Write(tx =>
    {
        var titles = tx.Read("SELECT title FROM entries WHERE release_id=$a", r => r.GetString(0), rid);
        var apps = tx.Read("SELECT id, name FROM applications WHERE customer=$a AND status='Aktiv'", r => (r.GetInt64(0), r.GetString(1)), customer);
        var linked = tx.Read("SELECT app_id FROM release_apps WHERE release_id=$a", r => r.GetInt64(0), rid).ToHashSet();
        var added = new List<string>();
        foreach (var (id, name) in apps)
            if (!linked.Contains(id) && titles.Any(t => t.Contains(name, StringComparison.OrdinalIgnoreCase)))
            {
                tx.Exec("INSERT INTO release_apps(release_id, app_id) VALUES($a,$b)", rid, id);
                added.Add("+ " + name);
            }
        if (added.Count > 0) tx.Audit(Author, "Applikationen verknüpft", $"Release #{rid}: " + string.Join("; ", added));
        return 0;
    });

    /// <summary>Füllt, was die Autorin im Formular ergänzen würde. Leere Angaben bleiben leer (Lücken zum Vorführen).</summary>
    private static void Complete(Db demo, long id, string rollback, string? test = null) => demo.Write(tx =>
    {
        var e = tx.Read($"SELECT {Entry.Columns} FROM entries WHERE id=$a", Entry.Read, id).First();
        var owner = e.Owner.Length > 0 ? e.Owner : "Sandra Musterfrau";
        var evidence = test ?? $"Abnahmetest auf der Testumgebung bestanden, Protokoll im Ticket {e.Reference}.";
        var minor = e.Category == "Fehlerbehebung";
        tx.Exec("""
            UPDATE entries SET owner=$a, test_evidence=$b, rollback=$c, impact_level=$d, downtime=$e, impact=$f,
              text_business=$g, rev=rev+1 WHERE id=$h
            """, owner, evidence, rollback, minor ? Risk.ImpactLevels[0] : Risk.ImpactLevels[1], minor ? Risk.Downtimes[0] : Risk.Downtimes[1],
            "Alle Mitarbeitenden, die die Applikation nutzen",
            minor ? "Ein Fehler ist behoben. Für Sie ändert sich nichts an der Bedienung." : "Die Applikation wird aktualisiert. Während des Wartungsfensters ist sie kurz nicht erreichbar.",
            id);
        EntryApi.Snapshot(tx, id, Author);
        tx.Audit(Author, "Eintrag geändert", $"Eintrag #{id}, Revision {e.Rev + 1}");
        return 0;
    });

    private static void Move(Db demo, long id, string status, string user) => demo.Write(tx =>
    {
        var from = (string)tx.Scalar("SELECT status FROM entries WHERE id=$a", id)!;
        tx.Exec("UPDATE entries SET status=$a, rev=rev+1 WHERE id=$b", status, id);
        EntryApi.Snapshot(tx, id, user);
        tx.Audit(user, "Eintrag verschoben", $"Eintrag #{id}: {from} → {status}");
        return 0;
    });
}
