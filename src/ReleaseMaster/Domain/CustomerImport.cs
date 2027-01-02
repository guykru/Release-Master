using System.Net.Mail;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

public sealed record CustomerImportTable(string Name, string[] Header, List<string[]> Rows, int[] Lines, string[] Mapping);
public sealed record CustomerImportRequest(string File, List<CustomerImportTable> Tables, string? DefaultAudience);
public sealed record CustomerImportRow(string Table, int Line, string Kind, string Status, string Customer, string Name, string Email, string[] Changes, string Message);
public sealed record CustomerImportPreview(List<CustomerImportRow> Rows, int NewCustomers, int ChangedCustomers, int NewContacts, int ChangedContacts, int Unchanged, int Errors);

/// <summary>
/// Import von Kunden und Kontakten aus Excel/CSV: eigene Vorlage (Blätter «Kunden» und «Kontakte») und Heat-Export
/// «Customer Export» (eine Zeile pro Person, Spalte Organization = Kunde). Jede Tabelle wird über ihre Spaltenköpfe zugeordnet;
/// eine Zeile mit Kunde legt die Karte an oder ergänzt sie, eine Zeile mit E-Mail ausserdem den Kontakt.
/// Es wird nie etwas gelöscht oder überschrieben, was die Datei leer lässt.
/// </summary>
public static class CustomerImport
{
    public const string Skip = "Nicht übernehmen";
    public const string FCustomer = "Kunde", FShort = "Kurzname", FHeat = "Name im Ticket-System", FNotes = "Notizen", FName = "Kontakt: Name",
        FFirst = "Kontakt: Vorname", FLast = "Kontakt: Nachname", FEmail = "E-Mail", FAudience = "Zielgruppe", FRole = "Rolle";
    public static readonly string[] Choices = [FCustomer, FShort, FHeat, FNotes, FName, FFirst, FLast, FEmail, FAudience, FRole, Skip];

    private static string Norm(string s) => s.Trim().ToLowerInvariant();

    private static readonly (string Field, string[] Words)[] Keywords =
    [
        (FHeat, ["name im ticket-system", "name in heat", "heat-name", "heat name", "heat", "ticket-system"]),
        (FShort, ["kurzname", "kürzel", "kuerzel", "short name", "shortname", "abkürzung"]),
        (FNotes, ["notiz", "notizen", "bemerkung", "bemerkungen", "notes", "note", "kommentar"]),
        (FEmail, ["e-mail", "email", "mail", "e-mail-adresse", "emailadresse"]),
        (FAudience, ["zielgruppe", "audience"]),
        (FRole, ["rolle", "role", "title", "funktion", "position", "jobtitel"]),
        (FFirst, ["first name", "firstname", "vorname"]),
        (FLast, ["last name", "lastname", "nachname", "familienname", "surname"]),
        (FCustomer, ["kunde", "organization", "organisation", "firma", "company", "mandant", "customer", "client"]),
        (FName, ["name", "kontakt", "kontaktperson", "ansprechpartner", "ansprechperson", "contact", "full name"]),
    ];

    /// <summary>Schlägt je Spalte ein Feld vor; jedes Feld nur einmal. Im Heat-Export ist «Customer» die Person, «Organization» der Kunde.</summary>
    public static (string Field, bool Sure)[] Suggest(string[] header)
    {
        var norm = header.Select(Norm).ToArray();
        var hasOrg = norm.Any(n => n is "organization" or "organisation" or "firma" or "company");
        var hasFirstLast = norm.Any(n => n is "first name" or "firstname" or "vorname");
        var used = new HashSet<string>();
        var result = new (string, bool)[header.Length];
        for (var i = 0; i < header.Length; i++)
        {
            result[i] = (Skip, false);
            var n = norm[i];
            if (n.Length == 0) continue;
            string? hit = null;
            foreach (var (field, words) in Keywords)
            {
                if (!words.Contains(n) || used.Contains(field)) continue;
                hit = field;
                break;
            }
            if (hit == FCustomer && n == "customer" && hasOrg) hit = hasFirstLast ? null : (used.Contains(FName) ? null : FName);
            if (hit is null) continue;
            used.Add(hit);
            result[i] = (hit, true);
        }
        return result;
    }

    /// <summary>Eine Tabelle ist eine Kundenliste, wenn sie eine Spalte Kunde hat (oder Kontakt-Spalten mit Firma).</summary>
    public static bool IsCustomerTable(string[] header) => Suggest(header).Any(s => s.Field == FCustomer);

    /// <summary>Sieht die Tabelle nach Kontakten statt nach Release-Einträgen aus? Dann bekommt der Eintrags-Import einen Hinweis.</summary>
    public static bool LooksLikeContacts(string[] header)
    {
        var s = Suggest(header).Select(x => x.Field).ToHashSet();
        var entry = header.Select(Norm).Any(n => n is "titel" or "beschreibung" or "description" or "summary" or "zusammenfassung" or "ticket");
        return s.Contains(FEmail) && (s.Contains(FName) || s.Contains(FFirst) || s.Contains(FLast)) && !entry;
    }

    private sealed class Cust
    {
        public long Id; public string Name = "", Short = "", Heat = "", Notes = ""; public bool IsNew, Dirty;
        public List<string> Changes = [];
        public bool Seen;
        public Cust Clone() => (Cust)MemberwiseClone();
        public string[] Aliases() => Heat.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Name).Append(Short).Where(x => x.Length > 0).ToArray();
    }

    private sealed class Contact { public long Id; public string Name = "", Email = "", Audience = "", Role = ""; public Cust Owner = null!; }

    public static CustomerImportPreview Preview(Db db, CustomerImportRequest r) => db.Write(tx => Run(tx, r, null));

    public static CustomerImportPreview Commit(Db db, CustomerImportRequest r, string user) => db.Write(tx => Run(tx, r, user));

    /// <summary>Fehlende Teile der Anfrage (null aus dem Browser) gelten als leer.</summary>
    private static CustomerImportRequest Clean(CustomerImportRequest r) => r with
    {
        File = r.File ?? "",
        Tables = (r.Tables ?? []).Where(t => t is not null).Select(t => t with
        {
            Name = t.Name ?? "", Header = (t.Header ?? []).Select(x => x ?? "").ToArray(), Lines = t.Lines ?? [],
            Rows = (t.Rows ?? []).Select(x => (x ?? []).Select(v => v ?? "").ToArray()).ToList(),
            Mapping = (t.Mapping ?? []).Select(x => x ?? "").ToArray(),
        }).ToList(),
    };

    private static CustomerImportPreview Run(Db.Tx tx, CustomerImportRequest r, string? user)
    {
        r = Clean(r);
        var apply = user is not null;
        var defaultAudience = r.DefaultAudience is { } da && DistributionApi.Audiences.ContainsKey(da) ? da : "it";
        var custs = tx.Read("SELECT id, name, short_name, heat_names, notes FROM customers",
            x => new Cust { Id = x.GetInt64(0), Name = x.GetString(1), Short = x.GetString(2), Heat = x.GetString(3), Notes = x.GetString(4) }).ToList();
        var byId = custs.ToDictionary(c => c.Id);
        var contacts = tx.Read("SELECT id, customer_id, name, email, audience, role FROM customer_contacts",
            x => new Contact { Id = x.GetInt64(0), Owner = byId.GetValueOrDefault(x.GetInt64(1))!, Name = x.GetString(2), Email = x.GetString(3), Audience = x.GetString(4), Role = x.GetString(5) })
            .Where(c => c.Owner is not null).ToList();
        var rows = new List<CustomerImportRow>();
        var newContacts = new List<(Contact C, Cust Owner)>();
        var changedContacts = new HashSet<Contact>();
        var order = new List<Cust>();

        Cust? Find(string name) => custs.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? custs.FirstOrDefault(c => c.Aliases().Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)));

        int errors = 0, unchangedContacts = 0;
        foreach (var t in r.Tables)
        {
            if (t.Mapping.Length != t.Header.Length) throw new ImportException($"Die Zuordnung passt nicht zu den Spalten von «{t.Name}».");
            if (t.Mapping.Any(m => !Choices.Contains(m))) throw new ImportException("Unbekanntes Feld in der Zuordnung.");
            int Col(string f) => Array.IndexOf(t.Mapping, f);
            string Cell(string[] row, string f) { var i = Col(f); return i >= 0 && i < row.Length ? (row[i] ?? "").Trim() : ""; }
            if (Col(FCustomer) < 0) continue;
            for (var n = 0; n < t.Rows.Count; n++)
            {
                var row = t.Rows[n];
                var line = n < t.Lines.Length ? t.Lines[n] : n + 2;
                string Err(string kind, string msg, string who = "", string mail = "") { errors++; rows.Add(new(t.Name, line, kind, "Fehler", Cell(row, FCustomer), who, mail, [], msg)); return msg; }
                var cname = Cell(row, FCustomer);
                if (cname.Length == 0) { if (row.Any(x => !string.IsNullOrWhiteSpace(x))) Err("Kunde", "Kunde fehlt."); continue; }
                if (cname.Length > Limits.Name) { Err("Kunde", "Kundenname ist zu lang."); continue; }
                var shortName = Cell(row, FShort); var heat = Cell(row, FHeat); var notes = Cell(row, FNotes);
                if (shortName.Length > Limits.Name || heat.Length > Limits.Text || notes.Length > Limits.Text) { Err("Kunde", "Kurzname, Namen im Ticket-System oder Notizen sind zu lang."); continue; }
                var c = Find(cname);
                if (c is null) { c = new Cust { Name = cname, IsNew = true, Dirty = true }; custs.Add(c); }
                if (!c.Seen) { c.Seen = true; order.Add(c); }
                if (shortName.Length > 0 && shortName != c.Short) { c.Changes.Add($"Kurzname «{c.Short}» → «{shortName}»"); c.Short = shortName; c.Dirty = true; }
                if (heat.Length > 0)
                {
                    var have = c.Aliases().Select(a => a.ToLowerInvariant()).ToHashSet();
                    var add = heat.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(a => !have.Contains(a.ToLowerInvariant())).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (add.Count > 0) { c.Heat = string.Join(", ", new[] { c.Heat }.Where(x => x.Length > 0).Concat(add)); c.Changes.Add("Namen im Ticket-System: " + string.Join(", ", add)); c.Dirty = true; }
                }
                if (notes.Length > 0 && notes != c.Notes) { c.Changes.Add("Notizen"); c.Notes = notes; c.Dirty = true; }

                var email = Cell(row, FEmail);
                var name = Cell(row, FName);
                if (name.Length == 0) name = string.Join(' ', new[] { Cell(row, FFirst), Cell(row, FLast) }.Where(x => x.Length > 0));
                if (email.Length == 0 && name.Length == 0) continue;
                if (email.Length == 0) { Err("Kontakt", "E-Mail fehlt.", name); continue; }
                if (email.Length > Limits.Name || !MailAddress.TryCreate(email, out _) || email.Contains(' ')) { Err("Kontakt", "Ungültige E-Mail-Adresse.", name, email); continue; }
                if (name.Length == 0) name = email;
                if (name.Length > Limits.Name) { Err("Kontakt", "Name ist zu lang.", name, email); continue; }
                var role = Cell(row, FRole);
                if (role.Length > Limits.Name) { Err("Kontakt", "Rolle ist zu lang.", name, email); continue; }
                var aud = Cell(row, FAudience);
                if (aud.Length == 0) aud = defaultAudience;
                else
                {
                    var key = DistributionApi.Audiences.FirstOrDefault(a => string.Equals(a.Key, aud, StringComparison.OrdinalIgnoreCase) || string.Equals(a.Value, aud, StringComparison.OrdinalIgnoreCase)).Key;
                    if (key is null) { Err("Kontakt", "Zielgruppe muss it, fach oder mgmt sein (oder IT-Betrieb, Fachbereich, Management).", name, email); continue; }
                    aud = key;
                }
                var ex = contacts.FirstOrDefault(k => ReferenceEquals(k.Owner, c) && string.Equals(k.Email, email, StringComparison.OrdinalIgnoreCase) && k.Audience == aud);
                if (ex is null)
                {
                    var nc = new Contact { Name = name, Email = email, Audience = aud, Role = role, Owner = c };
                    contacts.Add(nc); newContacts.Add((nc, c));
                    rows.Add(new(t.Name, line, "Kontakt", "Neu", c.Name, name, email, [DistributionApi.Audiences[aud] + (role.Length > 0 ? ", " + role : "")], ""));
                }
                else
                {
                    var ch = new List<string>();
                    if (name != ex.Name && name != email) { ch.Add($"Name «{ex.Name}» → «{name}»"); ex.Name = name; }
                    if (role.Length > 0 && role != ex.Role) { ch.Add($"Rolle «{ex.Role}» → «{role}»"); ex.Role = role; }
                    if (ch.Count > 0) { changedContacts.Add(ex); rows.Add(new(t.Name, line, "Kontakt", "Geändert", c.Name, ex.Name, email, ch.ToArray(), "")); }
                    else { unchangedContacts++; rows.Add(new(t.Name, line, "Kontakt", "Unverändert", c.Name, ex.Name, email, [], "")); }
                }
            }
        }

        // Kundenzeilen vorn einfügen: erst die Karten, dann die Kontakte.
        var custRows = new List<CustomerImportRow>();
        int newC = 0, changedC = 0, sameC = 0;
        foreach (var c in order)
        {
            if (c.IsNew) { newC++; custRows.Add(new("", 0, "Kunde", "Neu", c.Name, "", "", c.Changes.ToArray(), "")); }
            else if (c.Dirty) { changedC++; custRows.Add(new("", 0, "Kunde", "Geändert", c.Name, "", "", c.Changes.ToArray(), "")); }
            else { sameC++; custRows.Add(new("", 0, "Kunde", "Unverändert", c.Name, "", "", [], "")); }
        }
        var all = custRows.Concat(rows).ToList();
        var preview = new CustomerImportPreview(all, newC, changedC, newContacts.Count, changedContacts.Count, sameC + unchangedContacts, errors);
        if (!apply) return preview;

        foreach (var c in order.Where(x => x.Dirty))
        {
            if (c.IsNew) { Customers.Ensure(tx, c.Name); c.Id = (long)tx.Scalar("SELECT id FROM customers WHERE name=$a", c.Name)!; }
            tx.Exec("UPDATE customers SET short_name=$a, heat_names=$b, notes=$c, updated_at=$d, updated_by=$e WHERE id=$f", c.Short, c.Heat, c.Notes, AppClock.UtcNow.ToString("o"), user!, c.Id);
        }
        foreach (var (k, owner) in newContacts)
            tx.Insert("INSERT INTO customer_contacts(customer_id, name, email, audience, role) VALUES($a,$b,$c,$d,$e)", owner.Id, k.Name, k.Email, k.Audience, k.Role);
        foreach (var k in changedContacts)
            tx.Exec("UPDATE customer_contacts SET name=$a, role=$b WHERE id=$c", k.Name, k.Role, k.Id);
        if (newC + changedC + newContacts.Count + changedContacts.Count > 0)
            tx.Audit(user!, "Kunden importiert", $"{Path.GetFileName(r.File)}: {newC} neue Kunden, {changedC} geändert, {newContacts.Count} neue Kontakte, {changedContacts.Count} Kontakte geändert, {errors} Fehler");
        return preview;
    }
}
