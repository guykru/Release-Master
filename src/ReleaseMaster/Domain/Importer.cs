using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ReleaseMaster.Domain;

public sealed record ImportCandidate(string Category, string Title, string Description, string Reference, string Source, int Confidence)
{
    /// <summary>Ampel für die Sicherheit der Erkennung: über 90 sicher, 60 bis 90 prüfen, darunter unsicher.</summary>
    public string Level => Confidence > 90 ? "Sicher" : Confidence >= 60 ? "Prüfen" : "Unsicher";
}

public sealed class ImportException(string message) : Exception(message);

/// <summary>Liest Word (.docx), Excel (.xlsx) und CSV lokal aus und schlägt Einträge vor.</summary>
public static partial class Importer
{
    [GeneratedRegex(@"\b(CHG|INC|PRB|REQ|REL)-?\d{3,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex TicketPattern();

    private static readonly (string Category, string[] Words)[] Keywords =
    [
        ("Breaking Change", ["breaking", "entfällt", "abgelöst", "nicht mehr", "abgekündigt", "inkompatibel"]),
        ("Sicherheit", ["sicherheit", "security", "cve", "tls", "verschlüsselung", "schwachstelle", "zertifikat"]),
        ("Fehlerbehebung", ["fehler", "bug", "fix", "behoben", "korrigiert", "korrektur", "problem"]),
        ("Neu", ["neu", "new", "feature", "erweiterung", "erweitert", "funktion", "verbesserung"]),
    ];

    public static List<ImportCandidate> Read(string fileName, Stream content)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        try
        {
            return ext switch
            {
                ".docx" => Docx(fileName, content),
                ".xlsx" => Xlsx(fileName, content),
                ".csv" or ".txt" => Csv(fileName, content),
                _ => throw new ImportException("Dateityp wird nicht unterstützt. Möglich sind .docx, .xlsx und .csv."),
            };
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or IOException or KeyNotFoundException or ArgumentException)
        {
            throw new ImportException($"Die Datei {fileName} liess sich nicht lesen. Ist sie beschädigt oder ein anderes Format?");
        }
    }

    /// <summary>Kategorie aus Stichworten. Zweiter Wert: ob ein Stichwort gefunden wurde.</summary>
    public static (string Category, bool Sure) Classify(params string[] texts)
    {
        var all = string.Join(' ', texts).ToLowerInvariant();
        foreach (var (cat, words) in Keywords)
            if (words.Any(w => Regex.IsMatch(all, $@"(^|\W){Regex.Escape(w)}")))
                return (cat, true);
        return ("Neu", false);
    }

    private static string Ticket(string text) => TicketPattern().Match(text) is { Success: true } m ? m.Value.ToUpperInvariant() : "";

    private static int Score(bool categorySure, bool hasDescription, bool hasTicket, int start = 55) =>
        Math.Min(99, start + (categorySure ? 25 : 0) + (hasDescription ? 10 : 0) + (hasTicket ? 10 : 0));

    // ---------- Word ----------
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static List<ImportCandidate> Docx(string fileName, Stream content)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read);
        var part = zip.GetEntry("word/document.xml") ?? throw new ImportException("Keine Word-Datei: word/document.xml fehlt.");
        var doc = TableReader.LoadXml(part);
        var paragraphs = doc.Descendants(W + "p").Select(p => (
            Level: HeadingLevel(p.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val")?.Value),
            Text: string.Concat(p.Descendants(W + "t").Select(t => t.Value)).Trim()))
            .Where(p => p.Text.Length > 0).ToList();

        var result = new List<ImportCandidate>();
        var section = "";
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var (level, text) = paragraphs[i];
            if (level == 0) continue;
            var body = new List<string>();
            var j = i + 1;
            for (; j < paragraphs.Count && paragraphs[j].Level == 0; j++) body.Add(paragraphs[j].Text);
            // Folgt direkt eine tiefere Überschrift, ist das hier ein Abschnitt wie «Neue Funktionen».
            if (body.Count == 0 && j < paragraphs.Count && paragraphs[j].Level > level) { section = text; continue; }
            var desc = string.Join(' ', body);
            var (cat, sure) = Classify(text, section);
            if (!sure) cat = Classify(desc).Category;
            var ticket = Ticket(text + " " + desc);
            result.Add(new(cat, Trim(text, 300), Trim(desc, 4000), ticket, $"{fileName}, Abschnitt «{Trim(section.Length > 0 ? section : text, 60)}»",
                Score(sure, desc.Length > 0, ticket.Length > 0)));
        }
        if (result.Count == 0) throw new ImportException("In der Word-Datei wurden keine Überschriften gefunden. Einträge werden an Überschriften erkannt.");
        return result;
    }

    internal static int HeadingLevel(string? style)
    {
        if (style is null) return 0;
        var m = Regex.Match(style, @"^(Heading|berschrift|Überschrift|Titre|Titolo)\s*(\d)$", RegexOptions.IgnoreCase);
        if (m.Success) return int.Parse(m.Groups[2].Value);
        m = Regex.Match(style, @"(\d)$");
        return style.Contains("eading", StringComparison.OrdinalIgnoreCase) || style.Contains("berschrift", StringComparison.OrdinalIgnoreCase)
            ? (m.Success ? int.Parse(m.Value) : 1) : 0;
    }

    // ---------- Excel und CSV ----------
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static List<ImportCandidate> Xlsx(string fileName, Stream content)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read);
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
        {
            shared = TableReader.LoadXml(ss).Descendants(S + "si").Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList();
        }
        var sheet = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)).OrderBy(e => e.FullName).FirstOrDefault()
            ?? throw new ImportException("Keine Excel-Datei: kein Tabellenblatt gefunden.");
        var rows = new List<string[]>();
        long total = 0;
        foreach (var row in TableReader.LoadXml(sheet).Descendants(S + "row"))
        {
            var cells = new SortedDictionary<int, string>();
            foreach (var c in row.Elements(S + "c"))
            {
                var col = ColumnIndex(c.Attribute("r")?.Value ?? "");
                var v = c.Element(S + "v")?.Value ?? string.Concat(c.Descendants(S + "t").Select(t => t.Value));
                if (c.Attribute("t")?.Value == "s" && int.TryParse(v, out var idx)) v = idx >= 0 && idx < shared.Count ? shared[idx] : "";
                if (col < 0) col = cells.Count;
                if (!TableReader.ColumnAllowed(col, v)) continue;
                cells[col] = v;
            }
            var arr = new string[cells.Count == 0 ? 0 : cells.Keys.Max() + 1];
            if ((total += arr.Length) > TableReader.MaxCells)
                throw new ImportException($"Die Tabelle ist zu gross (mehr als {TableReader.MaxCells} Zellen). Bitte die Liste aufteilen.");
            foreach (var (k, v) in cells) arr[k] = v;
            rows.Add(arr.Select(x => x ?? "").ToArray());
        }
        return Table(fileName, rows, "Zeile");
    }

    internal static int ColumnIndex(string cellRef)
    {
        var n = 0; var any = false;
        foreach (var ch in cellRef.TakeWhile(char.IsLetter)) { n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1); any = true; }
        return any ? n - 1 : -1;
    }

    private static List<ImportCandidate> Csv(string fileName, Stream content)
    {
        using var reader = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) throw new ImportException("Die CSV-Datei ist leer.");
        var sep = lines[0].Count(c => c == ';') >= lines[0].Count(c => c == ',') ? ';' : ',';
        return Table(fileName, lines.Select(l => SplitCsv(l, sep)).ToList(), "Zeile");
    }

    internal static string[] SplitCsv(string line, char sep)
    {
        var res = new List<string>(); var sb = new StringBuilder(); var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else quoted = !quoted; }
            else if (c == sep && !quoted) { res.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        res.Add(sb.ToString());
        return res.ToArray();
    }

    /// <summary>Erste Zeile sind Spaltenköpfe. Spalten werden über ihren Namen zugeordnet.</summary>
    private static List<ImportCandidate> Table(string fileName, List<string[]> rows, string unit)
    {
        if (rows.Count < 2) throw new ImportException("Die Tabelle braucht eine Kopfzeile und mindestens eine Datenzeile.");
        var head = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToArray();
        int Col(params string[] names) => Array.FindIndex(head, h => names.Any(h.Contains));
        var title = Col("titel", "title", "bezeichnung", "änderung", "change", "kurz");
        var desc = Col("beschreibung", "description", "details", "text");
        var cat = Col("kategorie", "category", "typ", "type", "art");
        var reference = Col("ticket", "heat", "referenz", "reference", "id", "nr");
        var titleSure = title >= 0;
        if (title < 0) title = 0;

        var result = new List<ImportCandidate>();
        for (var i = 1; i < rows.Count; i++)
        {
            var r = rows[i];
            string At(int c) => c >= 0 && c < r.Length ? r[c].Trim() : "";
            var t = At(title);
            if (t.Length == 0) continue;
            var d = At(desc);
            var given = At(cat);
            var known = Limits.Categories.FirstOrDefault(c => c.Equals(given, StringComparison.OrdinalIgnoreCase));
            var (category, sure) = known is not null ? (known, true) : Classify(given, t, d);
            var ticket = At(reference) is { Length: > 0 } rf ? rf : Ticket(t + " " + d);
            var score = Score(sure, d.Length > 0, ticket.Length > 0, titleSure ? 55 : 30) + (known is not null ? 5 : 0);
            result.Add(new(category, Trim(t, 300), Trim(d, 4000), Trim(ticket, 200), $"{fileName}, {unit} {i + 1}", Math.Min(99, score)));
        }
        return result;
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}
