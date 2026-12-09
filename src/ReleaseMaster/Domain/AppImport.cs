using System.Text.Json;

namespace ReleaseMaster.Domain;

/// <summary>
/// Ein Import der Applikationsliste: die gelesene Tabelle, die Zuordnung je Spalte (Feldbezeichnung aus
/// <see cref="AppImport.Choices"/>) und die Übersetzung von Werten der Kritikalität.
/// </summary>
public sealed record ImportRequest(string File, string Table, string[] Header, List<string[]> Rows, int[] Lines, string[] Mapping,
    string DefaultCustomer, Dictionary<string, string>? Values, bool RetireMissing, string FileHash, bool SaveTemplate, int Cleaned = 0);

public sealed record ImportRow(int Line, string Status, string Name, string Customer, string[] Changes, string Message);
public sealed record CriticalityValue(string Raw, string Suggested, int Count);
public sealed record ImportPreview(List<ImportRow> Rows, int New, int Changed, int Unchanged, int Errors, List<string> Missing,
    List<CriticalityValue> CriticalityValues, int Retired = 0);

/// <summary>Zuordnung, Vorschau und Speichern für den Import der Applikationsliste.</summary>
public static class AppImport
{
    public const string Extra = "Weitere Angaben", Skip = "Nicht übernehmen";
    public const string StatusNew = "Neu", StatusChanged = "Geändert", StatusSame = "Unverändert", StatusError = "Fehler";

    /// <summary>Alle Wahlmöglichkeiten je Spalte, in der Reihenfolge der Oberfläche.</summary>
    public static readonly string[] Choices = Apps.Fields.Select(f => f.Label).Concat([Extra, Skip]).ToArray();

    // Reihenfolge zählt: «App-Owner» soll Verantwortlich werden, nicht Name; «Kundenname» Kunde.
    private static readonly (string Field, string[] Words)[] Keywords =
    [
        ("Verantwortlich", ["verantwortlich", "verantwortung", "owner", "zuständig", "ansprechpartner", "ansprechperson", "responsible", "betreuer", "kontakt", "app-owner", "applikationsverantwortlich"]),
        ("Kunde", ["kunde", "mandant", "customer", "client", "organisation", "firma", "auftraggeber"]),
        ("Version", ["version", "release", "versionsstand", "stand"]),
        ("Kritikalität", ["kritikalität", "kritikalitaet", "criticality", "kritisch", "schutzbedarf", "stufe", "priorität", "prioritaet", "tier"]),
        ("Status", ["status", "zustand", "lifecycle", "lebenszyklus"]),
        ("Lieferant", ["lieferant", "hersteller", "vendor", "anbieter", "supplier", "manufacturer", "produzent"]),
        ("Datenklasse", ["datenklasse", "datenklassifikation", "klassifikation", "klassifizierung", "classification", "schutzklasse", "vertraulichkeit"]),
        ("Betriebszeit", ["betriebszeit", "betriebszeiten", "servicezeit", "servicezeiten", "verfügbarkeit", "sla", "betriebsfenster", "operating hours"]),
        ("Beschreibung", ["beschreibung", "description", "zweck", "funktion", "verwendung"]),
        ("Name", ["name", "applikation", "anwendung", "application", "app", "system", "bezeichnung", "software", "applikationsname", "produkt"]),
    ];

    private static string Norm(string s) => s.Trim().ToLowerInvariant();

    /// <summary>Wie <see cref="TableReader.OneLine"/>, aber Zeilenumbrüche bleiben; leere Zeilen fallen weg.</summary>
    private static string Lines(string s) => string.Join('\n', s.Replace("\r", "").Split('\n').Select(TableReader.OneLine).Where(l => l.Length > 0));

    /// <summary>Schlägt je Spaltenkopf ein Feld vor. Sicher heisst: der Kopf ist genau ein Stichwort.</summary>
    public static (string Field, bool Sure)[] Suggest(string[] header)
    {
        var used = new HashSet<string>();
        return header.Select(h =>
        {
            var n = Norm(h);
            foreach (var (field, words) in Keywords)
            {
                if (used.Contains(field)) continue;
                var exact = n == Norm(field) || words.Contains(n);
                if (exact || words.Any(w => w.Length > 3 && n.Contains(w)))
                {
                    used.Add(field);
                    return (field, exact);
                }
            }
            return (Extra, false);
        }).ToArray();
    }

    /// <summary>
    /// Vorschlag, wohin eine Tabelle gehört: «app», wenn sie wie eine Applikationsliste aussieht (Name und mindestens
    /// zwei weitere Felder erkannt), «form» bei nur einer Zeile, sonst «list».
    /// </summary>
    public static string Guess(SourceTable t)
    {
        if (t.Rows.Count == 0) return "form";
        var s = Suggest(t.Header);
        // Nur sichere Treffer zählen: eine Serverliste mit «Hostname» und «Applikation» ist keine Applikationsliste.
        var sure = s.Where(x => x.Sure && x.Field is not Extra and not Skip).Select(x => x.Field).ToList();
        return sure.Contains("Name") && sure.Count >= 3 && s.Count(x => x.Field == "Name") == 1 ? "app" : "list";
    }

    private static readonly (string Value, string[] Words)[] CriticalityWords =
    [
        ("sehr hoch", ["1", "stufe 1", "a", "sehr hoch", "kritisch", "hochkritisch", "critical", "very high", "tier 1", "p1"]),
        ("hoch", ["2", "stufe 2", "b", "hoch", "high", "wichtig", "tier 2", "p2"]),
        ("mittel", ["3", "stufe 3", "c", "mittel", "medium", "normal", "tier 3", "p3"]),
        ("tief", ["4", "stufe 4", "d", "tief", "niedrig", "gering", "low", "tier 4", "p4"]),
    ];

    /// <summary>Übersetzt einen Wert der Kritikalität. Leer bleibt leer, Unbekanntes gibt null.</summary>
    public static string? Criticality(string raw)
    {
        var n = Norm(raw);
        if (n.Length == 0) return "";
        return CriticalityWords.FirstOrDefault(c => c.Words.Contains(n)).Value;
    }

    public static string? Status(string raw) => Norm(raw) switch
    {
        "" => "",
        "aktiv" or "active" or "in betrieb" or "produktiv" or "prod" or "live" => "Aktiv",
        "ausser betrieb" or "außer betrieb" or "inaktiv" or "inactive" or "abgeschaltet" or "stillgelegt" or "retired" or "abgelöst" => "Ausser Betrieb",
        _ => null,
    };

    private sealed record Planned(ImportRow Row, AppRecord? Existing, Dictionary<string, string> F, Dictionary<string, string> Extra, string Origin);

    private static (List<Planned> Plan, ImportPreview Preview, List<AppRecord> Missing) Compute(List<AppRecord> existing, ImportRequest r)
    {
        if (r.Mapping.Length != r.Header.Length) throw new ImportException("Die Zuordnung passt nicht zu den Spalten der Tabelle.");
        if (r.Mapping.Any(m => !Choices.Contains(m))) throw new ImportException("Unbekanntes Feld in der Zuordnung.");
        var doubled = r.Mapping.Where(m => m is not Extra and not Skip).GroupBy(m => m).FirstOrDefault(g => g.Count() > 1);
        if (doubled is not null) throw new ImportException($"Das Feld «{doubled.Key}» ist mehreren Spalten zugeordnet.");
        if (!r.Mapping.Contains("Name")) throw new ImportException("Bitte eine Spalte dem Feld «Name» zuordnen.");
        if (r.Rows.Count > TableReader.MaxRows) throw new ImportException($"Höchstens {TableReader.MaxRows} Zeilen je Import.");
        var defaultCustomer = (r.DefaultCustomer ?? "").Trim();
        if (defaultCustomer.Length > 200) throw new ImportException("Der Kunde ist länger als 200 Zeichen.");

        var byKey = existing.ToDictionary(a => a.Key);
        var seen = new Dictionary<string, int>();
        var named = new HashSet<string>();
        var plan = new List<Planned>();
        var crit = new Dictionary<string, int>();
        var customers = new HashSet<string>();
        var today = DateTime.Now.ToString("dd.MM.yyyy");

        for (var i = 0; i < r.Rows.Count; i++)
        {
            var row = r.Rows[i];
            var line = i < r.Lines.Length ? r.Lines[i] : i + 2;
            string Cell(int c) => c < row.Length ? TableReader.OneLine(row[c] ?? "") : "";
            var f = new Dictionary<string, string>();
            var extra = new Dictionary<string, string>();
            for (var c = 0; c < r.Mapping.Length; c++)
            {
                var m = r.Mapping[c];
                if (m == Skip) continue;
                var v = Cell(c);
                if (m == Extra) { if (v.Length > 0) extra[r.Header[c].Trim()] = v; continue; }
                var column = Apps.Fields.First(x => x.Label == m).Column;
                // Die Beschreibung behält ihre Zeilen, sonst gälte eine exportierte und wieder importierte Liste als geändert.
                f[column] = column == "description" ? Lines(c < row.Length ? row[c] ?? "" : "") : v;
            }
            var name = f.GetValueOrDefault("name", "");
            var customer = f.GetValueOrDefault("customer", "") is { Length: > 0 } cu ? cu : defaultCustomer;
            f["customer"] = customer;

            string? error = null;
            if (name.Length == 0) error = "Name fehlt, die Zeile wird übersprungen.";
            if (f.GetValueOrDefault("criticality", "") is { Length: > 0 } rawCrit)
            {
                crit[rawCrit] = crit.GetValueOrDefault(rawCrit) + 1;
                var mapped = r.Values?.GetValueOrDefault(rawCrit) is { Length: > 0 } own && Apps.Criticalities.Contains(own) ? own : Criticality(rawCrit);
                if (mapped is null) error ??= $"Kritikalität «{rawCrit}» ist unbekannt. Bitte unter «Werte übersetzen» zuordnen.";
                else f["criticality"] = mapped;
            }
            if (f.GetValueOrDefault("status", "") is { Length: > 0 } rawStatus)
            {
                if (Status(rawStatus) is { } st) f["status"] = st;
                else error ??= $"Status «{rawStatus}» ist unbekannt. Möglich sind Aktiv und Ausser Betrieb.";
            }
            var key = Apps.Key(name, customer);
            // Auch eine Zeile mit Fehler nennt die Applikation: sie «fehlt» dann nicht in der Datei.
            if (name.Length > 0) named.Add(key);
            if (error is null && seen.TryGetValue(key, out var first)) error = $"Diese Applikation steht doppelt in der Datei (zuerst in Zeile {first}).";
            if (error is null && Apps.Check(new Dictionary<string, string>(f) { ["status"] = f.GetValueOrDefault("status") is { Length: > 0 } s ? s : "Aktiv" }, extra) is { } bad)
                error = bad + ".";
            if (error is not null)
            {
                plan.Add(new(new ImportRow(line, StatusError, name.Length > 0 ? name : "(leer)", customer, [], error), null, f, extra, ""));
                continue;
            }
            seen[key] = line;
            customers.Add(customer.ToLowerInvariant());
            var origin = $"{r.File}, {r.Table}, Zeile {line} · importiert am {today}";

            if (!byKey.TryGetValue(key, out var old))
            {
                var what = new List<string>();
                if (f.GetValueOrDefault("criticality", "") is { Length: > 0 } k) what.Add("Kritikalität " + k);
                if (f.GetValueOrDefault("version", "") is { Length: > 0 } ver) what.Add("Version " + ver);
                plan.Add(new(new ImportRow(line, StatusNew, name, customer, what.ToArray(), ""), null, f, extra, origin));
                continue;
            }
            // Leere Zellen lassen den vorhandenen Wert stehen. Name und Kunde behalten ihre Schreibweise.
            var merged = new Dictionary<string, string>(old.F);
            var changes = new List<string>();
            foreach (var (label, column, _) in Apps.Fields)
            {
                if (column is "name" or "customer") continue;
                if (f.GetValueOrDefault(column, "") is { Length: > 0 } nv && nv != old.F[column])
                {
                    changes.Add($"{label}: {(old.F[column].Length > 0 ? old.F[column] : "leer")} → {nv}");
                    merged[column] = nv;
                }
            }
            var mergedExtra = new Dictionary<string, string>(old.Extra);
            foreach (var (k, v) in extra)
                if (mergedExtra.GetValueOrDefault(k) != v)
                {
                    changes.Add($"{k}: {(mergedExtra.TryGetValue(k, out var ov) ? ov : "leer")} → {v}");
                    mergedExtra[k] = v;
                }
            plan.Add(new(new ImportRow(line, changes.Count > 0 ? StatusChanged : StatusSame, old.Name, old.Customer, changes.ToArray(), ""),
                old, merged, mergedExtra, changes.Count > 0 ? origin : old.Origin));
        }

        // Fehlende nur bei den Kunden, die in der Datei vorkommen: eine Liste des einen Kunden setzt keine Applikationen anderer ausser Betrieb.
        var missing = existing.Where(a => customers.Contains(a.Customer.ToLowerInvariant()) && !named.Contains(a.Key) && a.F["status"] == "Aktiv").ToList();
        var rows = plan.Select(p => p.Row).ToList();
        var preview = new ImportPreview(rows, rows.Count(x => x.Status == StatusNew), rows.Count(x => x.Status == StatusChanged),
            rows.Count(x => x.Status == StatusSame), rows.Count(x => x.Status == StatusError), missing.Select(a => a.Name).ToList(),
            crit.Select(c => new CriticalityValue(c.Key, Criticality(c.Key) ?? "", c.Value)).ToList());
        return (plan, preview, missing);
    }

    public static ImportPreview Preview(Db db, ImportRequest r) => Compute(Apps.All(db), r).Preview;

    /// <summary>Speichert alles in einer Transaktion mit einem Audit-Eintrag. Fehlerhafte Zeilen werden übersprungen.</summary>
    public static ImportPreview Commit(Db db, ImportRequest r, string user) => db.Write(tx => Commit(tx, r, user));

    /// <summary>Wie <see cref="Commit(Db, ImportRequest, string)"/>, innerhalb einer laufenden Änderung (mehrere Blätter in einem Schritt).</summary>
    public static ImportPreview Commit(Db.Tx tx, ImportRequest r, string user)
    {
        var (plan, preview, missing) = Compute(Apps.All(tx), r);
        foreach (var p in plan)
        {
            if (p.Row.Status == StatusNew) Apps.Insert(tx, p.F, p.Extra, p.Origin, user);
            else if (p.Row.Status == StatusChanged) Apps.Update(tx, p.Existing!.Id, p.F, p.Extra, p.Origin, user);
        }
        var retired = 0;
        if (r.RetireMissing)
            foreach (var a in missing)
            {
                var f = new Dictionary<string, string>(a.F) { ["status"] = "Ausser Betrieb" };
                Apps.Update(tx, a.Id, f, a.Extra, $"Ausser Betrieb gesetzt, fehlte in {r.File} · {DateTime.Now:dd.MM.yyyy}", user);
                retired++;
            }
        if (r.SaveTemplate)
            tx.Exec("INSERT INTO import_templates(signature, name, mapping, updated_at) VALUES($a,$b,$c,$d) ON CONFLICT(signature) DO UPDATE SET name=excluded.name, mapping=excluded.mapping, updated_at=excluded.updated_at",
                Signature(r.Header), r.File, JsonSerializer.Serialize(r.Mapping), DateTime.UtcNow.ToString("o"));
        tx.Audit(user, "Applikationen importiert",
            $"Datei {r.File}, {r.Table}: {preview.New} neu, {preview.Changed} geändert, {preview.Errors} übersprungen, {retired} ausser Betrieb" +
            (r.Cleaned > 0 ? $", {Math.Min(r.Cleaned, 100000)} Bereinigungen vor dem Import übernommen" : "") + $". SHA-256 {r.FileHash}");
        return preview with { Retired = retired };
    }

    private static string Signature(string[] header) => string.Join("\u0001", header.Select(Norm));

    /// <summary>Gemerkte Zuordnung für genau diese Spaltenköpfe, sonst null.</summary>
    public static string[]? Template(Db db, string[] header)
    {
        var json = db.Query("SELECT mapping FROM import_templates WHERE signature=$a", x => x.GetString(0), Signature(header)).FirstOrDefault();
        if (json is null) return null;
        var m = JsonSerializer.Deserialize<string[]>(json);
        return m is not null && m.Length == header.Length && m.All(Choices.Contains) ? m : null;
    }
}
