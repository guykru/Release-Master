using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

/// <summary>
/// Import einer Tabelle als eigene Liste. <c>Kind</c> ist «Tabelle» oder «Formular». Bei einem Formular enthält
/// <c>Rows</c> auch die erste Zeile der Datei (<see cref="SourceTable.HeaderCells"/>), weil dort schon Daten stehen.
/// <c>Key</c> ist die Schlüsselspalte; leer heisst: der Inhalt der Liste wird ersetzt.
/// </summary>
public sealed record ListImportRequest(string File, string Table, string Name, string Kind, string[] Header, List<string[]> Rows,
    int[] Lines, string Key, string FileHash);

public sealed record FormPair(string Field, string Value);
public sealed record ListPreview(string Name, string Kind, bool Exists, int New, int Updated, int Unchanged, int Skipped,
    string[] Columns, List<FormPair> Pairs, string Message);

/// <summary>Eigene Listen: jede importierte Tabelle mit allen Spalten, Zeilen als Spalte → Wert.</summary>
public static partial class Lists
{
    public const string Table = "Tabelle", Form = "Formular";
    public const int MaxColumns = 200, MaxCell = 4000, MaxName = 200;

    [GeneratedRegex(@"^Spalte \d+$")]
    private static partial Regex Placeholder();

    /// <summary>
    /// Feld und Wert aus einem Formular. Zwei Spalten mit mehreren Zeilen und einzeiligen Feldnamen: links Feld, rechts Wert.
    /// Sonst ist jede Zelle ein Eintrag: erste Zeile der Zelle der Wert (z. B. ein Name), der Rest das Feld
    /// (z. B. die Funktion unter der Unterschriftslinie). Einzeilige Zellen heissen «Feld N».
    /// </summary>
    public static List<FormPair> FormPairs(List<string[]> rows)
    {
        var cells = rows.Select(r => r.Select(c => (c ?? "").Trim()).ToArray()).Where(r => r.Any(c => c.Length > 0)).ToList();
        var result = new List<FormPair>();
        if (cells.Count > 1 && cells.All(r => r.Length == 2 && !r[0].Contains('\n')))
        {
            foreach (var r in cells)
                if (r[0].Length > 0 || r[1].Length > 0) result.Add(new(TableReader.OneLine(r[0]), r[1]));
            return result;
        }
        var n = 0;
        foreach (var c in cells.SelectMany(r => r).Where(c => c.Length > 0))
        {
            n++;
            var lines = c.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            result.Add(lines.Length >= 2 ? new(string.Join(' ', lines.Skip(1)), lines[0]) : new($"Feld {n}", lines[0]));
        }
        return result;
    }

    private sealed record Existing(long Id, string[] Columns, string Key, List<(long Id, Dictionary<string, string> Cells)> Rows);

    private static Existing? Load(Db.Tx tx, string name)
    {
        var head = tx.Read("SELECT id, columns, key_column FROM lists WHERE name=$a", r => (r.GetInt64(0), r.GetString(1), r.GetString(2)), name).FirstOrDefault();
        if (head.Item1 == 0) return null;
        var rows = tx.Read("SELECT id, cells FROM list_rows WHERE list_id=$a ORDER BY position", r => (r.GetInt64(0), Cells(r.GetString(1))), head.Item1);
        return new Existing(head.Item1, JsonSerializer.Deserialize<string[]>(head.Item2) ?? [], head.Item3, rows);
    }

    public static Dictionary<string, string> Cells(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private sealed record Plan(ListPreview Preview, string[] Columns, List<(Dictionary<string, string> Cells, int Line, long? ReplaceId)> Write, bool ReplaceAll);

    private static Plan Compute(Db.Tx tx, ListImportRequest r)
    {
        var name = TableReader.OneLine(r.Name ?? "");
        if (name.Length == 0) throw new ImportException("Bitte der Liste einen Namen geben.");
        if (name.Length > MaxName) throw new ImportException($"Der Name der Liste ist länger als {MaxName} Zeichen.");
        if (r.Kind is not (Table or Form)) throw new ImportException("Unbekannte Art der Liste.");
        if (r.Rows.Count > TableReader.MaxRows) throw new ImportException($"Höchstens {TableReader.MaxRows} Zeilen je Liste.");
        var old = Load(tx, name);

        if (r.Kind == Form)
        {
            var pairs = FormPairs(r.Rows);
            if (pairs.Count == 0) throw new ImportException($"«{name}» enthält keine Angaben.");
            if (pairs.Any(p => p.Field.Length > MaxCell || p.Value.Length > MaxCell)) throw new ImportException($"Ein Feld in «{name}» ist länger als {MaxCell} Zeichen.");
            var rows = pairs.Select((p, i) => (new Dictionary<string, string> { ["Feld"] = p.Field, ["Wert"] = p.Value }, i + 1, (long?)null)).ToList();
            var same = old is not null && old.Rows.Count == rows.Count && old.Rows.Zip(rows).All(x => x.First.Cells.GetValueOrDefault("Feld") == x.Second.Item1["Feld"] && x.First.Cells.GetValueOrDefault("Wert") == x.Second.Item1["Wert"]);
            return new Plan(new ListPreview(name, Form, old is not null, old is null ? rows.Count : 0, old is not null && !same ? rows.Count : 0, same ? rows.Count : 0, 0,
                ["Feld", "Wert"], pairs, old is not null && !same ? "Das Formular wird durch den neuen Stand ersetzt." : ""), ["Feld", "Wert"], rows, true);
        }

        var header = r.Header.Select(h => TableReader.OneLine(h ?? "")).ToArray();
        if (header.Length == 0) throw new ImportException($"«{name}» hat keine Spalten.");
        if (header.Length > MaxColumns) throw new ImportException($"«{name}» hat mehr als {MaxColumns} Spalten.");
        if (header.Distinct(StringComparer.OrdinalIgnoreCase).Count() != header.Length) throw new ImportException($"«{name}» hat zwei Spalten mit demselben Namen.");
        var key = (r.Key ?? "").Trim();
        if (key.Length > 0 && !header.Contains(key)) throw new ImportException($"Die Schlüsselspalte «{key}» gibt es in «{name}» nicht.");
        var columns = (old?.Columns ?? []).Concat(header.Where(h => !(old?.Columns ?? []).Contains(h, StringComparer.OrdinalIgnoreCase))).ToArray();
        if (columns.Length > MaxColumns) throw new ImportException($"«{name}» hätte mehr als {MaxColumns} Spalten.");

        var byKey = new Dictionary<string, (long Id, Dictionary<string, string> Cells)>(StringComparer.OrdinalIgnoreCase);
        if (key.Length > 0 && old is not null)
            foreach (var row in old.Rows)
                if (row.Cells.GetValueOrDefault(key, "") is { Length: > 0 } k) byKey.TryAdd(k, row);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var write = new List<(Dictionary<string, string>, int, long?)>();
        int nNew = 0, nUpd = 0, nSame = 0, skipped = 0;
        for (var i = 0; i < r.Rows.Count; i++)
        {
            var src = r.Rows[i];
            var cells = new Dictionary<string, string>();
            for (var c = 0; c < header.Length; c++)
            {
                var v = c < src.Length ? (src[c] ?? "").Trim() : "";
                if (v.Length > MaxCell) throw new ImportException($"Eine Zelle in «{name}» ist länger als {MaxCell} Zeichen.");
                if (v.Length > 0) cells[header[c]] = v;
            }
            if (cells.Count == 0) continue;
            var line = i < r.Lines.Length ? r.Lines[i] : i + 2;
            if (key.Length == 0) { write.Add((cells, line, null)); nNew++; continue; }
            var k = cells.GetValueOrDefault(key, "");
            if (k.Length == 0 || !seen.Add(k)) { skipped++; continue; }
            if (byKey.TryGetValue(k, out var hit))
            {
                // Leere Zellen lassen den vorhandenen Wert stehen, wie bei der Applikationsliste.
                var merged = new Dictionary<string, string>(hit.Cells);
                foreach (var (col, v) in cells) merged[col] = v;
                if (merged.Count == hit.Cells.Count && merged.All(x => hit.Cells.GetValueOrDefault(x.Key) == x.Value)) nSame++;
                else { write.Add((merged, line, hit.Id)); nUpd++; }
            }
            else { write.Add((cells, line, null)); nNew++; }
        }
        var replaceAll = key.Length == 0 && old is not null;
        var msg = replaceAll ? $"Ohne Schlüsselspalte ersetzt der Import die {old!.Rows.Count} vorhandenen Zeilen." : skipped > 0 ? $"{skipped} Zeilen ohne oder mit doppeltem Schlüssel werden übersprungen." : "";
        return new Plan(new ListPreview(name, Table, old is not null, nNew, nUpd, nSame, skipped, columns, [], msg), columns, write, replaceAll);
    }

    public static ListPreview Preview(Db db, ListImportRequest r) => db.Write(tx => Compute(tx, r).Preview);

    /// <summary>Speichert eine Liste innerhalb einer laufenden Änderung, mit Audit-Eintrag.</summary>
    public static ListPreview Commit(Db.Tx tx, ListImportRequest r, string user)
    {
        var plan = Compute(tx, r);
        var p = plan.Preview;
        var now = DateTime.UtcNow.ToString("o");
        var origin = $"{r.File}, {r.Table} · importiert am {DateTime.Now:dd.MM.yyyy}";
        var key = r.Kind == Form ? "Feld" : (r.Key ?? "").Trim();
        var id = tx.Scalar("SELECT id FROM lists WHERE name=$a", p.Name) is long found ? found : 0;
        if (id == 0)
            id = tx.Insert("INSERT INTO lists(name, kind, columns, key_column, origin, updated_at, updated_by) VALUES($a,$b,$c,$d,$e,$f,$g)",
                p.Name, r.Kind, JsonSerializer.Serialize(plan.Columns), key, origin, now, user);
        else
            tx.Exec("UPDATE lists SET kind=$a, columns=$b, key_column=$c, origin=$d, updated_at=$e, updated_by=$f WHERE id=$g",
                r.Kind, JsonSerializer.Serialize(plan.Columns), key, origin, now, user, id);
        if (plan.ReplaceAll) tx.Exec("DELETE FROM list_rows WHERE list_id=$a", id);
        var pos = (long)(tx.Scalar("SELECT COALESCE(MAX(position), 0) FROM list_rows WHERE list_id=$a", id) ?? 0L);
        foreach (var (cells, line, replace) in plan.Write)
        {
            var json = JsonSerializer.Serialize(cells);
            var rowOrigin = $"{r.File}, {r.Table}, Zeile {line}";
            if (replace is { } rid) tx.Exec("UPDATE list_rows SET cells=$a, origin=$b WHERE id=$c", json, rowOrigin, rid);
            else tx.Exec("INSERT INTO list_rows(list_id, position, cells, origin) VALUES($a,$b,$c,$d)", id, ++pos, json, rowOrigin);
        }
        tx.Audit(user, "Liste importiert", $"«{p.Name}» ({r.Kind}) aus {r.File}, {r.Table}: {p.New} neu, {p.Updated} geändert, {p.Skipped} übersprungen. SHA-256 {r.FileHash}");
        return p;
    }
}
