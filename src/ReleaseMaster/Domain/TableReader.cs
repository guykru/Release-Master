using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ReleaseMaster.Domain;

/// <summary>Eine Tabelle aus einer Datei. <c>Lines</c> nennt zu jeder Zeile ihre Zeilennummer in der Quelle (ab 1).
/// <c>HeaderCells</c> ist die Kopfzeile wie gelesen (leere Zellen leer), für Formulare, deren einzige Zeile Daten trägt.
/// Zellen aus Word behalten Absätze als Zeilenumbruch.</summary>
public sealed record SourceTable(string Name, string[] Header, List<string[]> Rows, int[] Lines, string[] HeaderCells);

/// <summary>
/// Liest Tabellen aus Excel (jedes Blatt), Word (jede Tabelle) und CSV. Für Listen wie die Applikationsliste;
/// der <see cref="Importer"/> für Release-Einträge bleibt davon getrennt.
/// </summary>
public static class TableReader
{
    public const int MaxRows = 5000;
    public const int MaxCols = 1000, MaxSheets = 100;
    public const int MaxMerges = 10000;

    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static List<SourceTable> Read(string fileName, Stream content)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        List<SourceTable> tables;
        try
        {
            tables = ext switch
            {
                ".xlsx" => Xlsx(content),
                ".docx" => Docx(content),
                ".csv" or ".txt" => Csv(content),
                _ => throw new ImportException("Dateityp wird nicht unterstützt. Möglich sind .xlsx, .docx und .csv."),
            };
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or IOException or KeyNotFoundException)
        {
            throw new ImportException($"Die Datei {fileName} liess sich nicht lesen. Ist sie beschädigt oder ein anderes Format?");
        }
        if (tables.Count == 0)
            throw new ImportException(ext == ".docx"
                ? "Im Word-Dokument wurde keine Tabelle gefunden. Die Applikationen müssen in einer Tabelle stehen."
                : "In der Datei wurde keine Tabelle mit Inhalt gefunden.");
        return tables;
    }

    /// <summary>Macht aus rohen Zeilen eine Tabelle: erste nicht leere Zeile ist die Kopfzeile, leere Zeilen fallen weg.</summary>
    private static SourceTable? Build(string name, List<(int Line, string[] Cells)> raw, ref long total)
    {
        var rows = raw.Select(r => (r.Line, Cells: r.Cells.Select(c => (c ?? "").Trim()).ToArray()))
            .Where(r => r.Cells.Any(c => c.Length > 0)).ToList();
        if (rows.Count == 0) return null;
        if (rows.Count - 1 > MaxRows)
            throw new ImportException($"«{name}» hat mehr als {MaxRows} Zeilen. Bitte die Liste aufteilen.");
        var width = rows.Max(r => r.Cells.Length);
        // Jede Zeile wird auf die volle Breite aufgefüllt: eine einzige überbreite Zeile vervielfacht sonst den Speicherbedarf.
        if (width > MaxCols) throw new ImportException($"«{name}» hat mehr als {MaxCols} Spalten.");
        if ((long)width * rows.Count > OfficeXml.MaxCells) throw OfficeXml.TooLarge();
        // Die Grenze gilt für die ganze Datei: sonst ergeben 100 Blätter oder viele Word-Tabellen je knapp unter der Grenze ein Vielfaches im Speicher.
        total += (long)width * rows.Count;
        if (total > OfficeXml.MaxCells) throw OfficeXml.TooLarge();
        var headerCells = Enumerable.Range(0, width).Select(i => i < rows[0].Cells.Length ? rows[0].Cells[i] : "").ToArray();
        var header = headerCells.Select((h, i) => h.Length > 0 ? OneLine(h) : $"Spalte {i + 1}").ToArray();
        var data = rows.Skip(1).ToList();
        return new SourceTable(name, header, data.Select(r => r.Cells.Concat(Enumerable.Repeat("", width - r.Cells.Length)).ToArray()).ToList(),
            data.Select(r => r.Line).ToArray(), headerCells);
    }

    /// <summary>Zeilenumbrüche und doppelte Leerzeichen zu einem Leerzeichen.</summary>
    public static string OneLine(string s) => string.Join(' ', s.Split((char[])['\n', '\r', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));

    // ---------- Excel ----------
    private static List<SourceTable> Xlsx(Stream content)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read);
        XDocument Load(string path) => OfficeXml.Load(zip.GetEntry(path)!);

        var shared = zip.GetEntry("xl/sharedStrings.xml") is null ? new List<string>()
            : Load("xl/sharedStrings.xml").Descendants(S + "si").Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList();

        var styles = XlsxStyles.Load(zip);
        var sheets = new List<(string Name, string Path)>();
        if (zip.GetEntry("xl/workbook.xml") is not null && zip.GetEntry("xl/_rels/workbook.xml.rels") is not null)
        {
            // Fehlerhafte Verweise (doppelte oder fehlende Id/Target) überspringen statt mit Fehler 500 abzubrechen.
            var rels = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in Load("xl/_rels/workbook.xml.rels").Descendants(P + "Relationship"))
                if ((string?)r.Attribute("Id") is { Length: > 0 } rid && (string?)r.Attribute("Target") is { Length: > 0 } tg) rels.TryAdd(rid, tg);
            foreach (var sh in Load("xl/workbook.xml").Descendants(S + "sheet"))
                if (rels.TryGetValue((string?)sh.Attribute(R + "id") ?? "", out var target))
                    sheets.Add(((string?)sh.Attribute("name") ?? "", target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target));
        }
        if (sheets.Count == 0)
            sheets = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal))
                .OrderBy(e => e.FullName).Select((e, i) => ($"{i + 1}", e.FullName)).ToList();
        if (sheets.Count == 0) throw new ImportException("Keine Excel-Datei: kein Tabellenblatt gefunden.");
        // Dasselbe Blatt mehrfach genannt oder sehr viele Blätter: jedes würde neu gelesen und angehängt.
        sheets = sheets.DistinctBy(s => s.Path).ToList();
        if (sheets.Count > MaxSheets) throw OfficeXml.TooLarge();

        var result = new List<SourceTable>();
        long total = 0, read = 0;
        foreach (var (name, path) in sheets)
        {
            if (zip.GetEntry(path) is null) continue;
            var doc = Load(path);
            var cells = new Dictionary<(int Row, int Col), string>();
            var rowNo = 0;
            foreach (var row in doc.Descendants(S + "row"))
            {
                rowNo = int.TryParse((string?)row.Attribute("r"), out var rn) ? rn : rowNo + 1;
                var col = -1;
                foreach (var c in row.Elements(S + "c"))
                {
                    var idx = Importer.ColumnIndex((string?)c.Attribute("r") ?? "");
                    col = idx >= 0 ? idx : col + 1;
                    var v = CellValue(c, shared, styles);
                    cells[(rowNo, col)] = v;
                    // Je Zelle und über alle Blätter prüfen: Zellen ohne «r» machen eine einzelne Zeile sonst beliebig breit.
                    if (++read > OfficeXml.MaxCells) throw OfficeXml.TooLarge();
                }
            }
            // Verbundene Zellen: der Wert oben links gilt für den ganzen Bereich.
            // Obergrenzen: sonst beschäftigt eine kleine Datei mit Millionen überlappender Bereiche den Server stundenlang.
            var merges = 0; long mergedCells = 0;
            foreach (var m in doc.Descendants(S + "mergeCell"))
            {
                if (++merges > MaxMerges) throw OfficeXml.TooLarge();
                var parts = ((string?)m.Attribute("ref") ?? "").Split(':');
                if (parts.Length != 2) continue;
                var (r1, c1) = Ref(parts[0]); var (r2, c2) = Ref(parts[1]);
                if (r1 < 1 || c1 < 0 || c2 < 0 || r2 - r1 > MaxRows || c2 - c1 > 200) continue;
                if (cells.Count > OfficeXml.MaxCells) throw OfficeXml.TooLarge();
                if (r2 < r1 || c2 < c1) continue;
                mergedCells += (long)(r2 - r1 + 1) * (c2 - c1 + 1);
                if (mergedCells > OfficeXml.MaxCells) throw OfficeXml.TooLarge();
                var value = cells.GetValueOrDefault((r1, c1), "");
                for (var r = r1; r <= r2; r++)
                    for (var c = c1; c <= c2; c++)
                        cells[(r, c)] = value;
            }
            if (cells.Count == 0) continue;
            var width = cells.Keys.Max(k => k.Col) + 1;
            if ((long)width * cells.Keys.Select(k => k.Row).Distinct().Count() > OfficeXml.MaxCells) throw OfficeXml.TooLarge();
            var raw = cells.Keys.Select(k => k.Row).Distinct().Order()
                .Select(r => (r, Enumerable.Range(0, width).Select(c => cells.GetValueOrDefault((r, c), "")).ToArray())).ToList();
            if (Build($"Blatt «{name}»", raw, ref total) is { } t) result.Add(t);
        }
        return result;
    }

    private static (int Row, int Col) Ref(string cellRef)
    {
        var digits = new string(cellRef.SkipWhile(char.IsLetter).ToArray());
        return (int.TryParse(digits, out var r) ? r : -1, Importer.ColumnIndex(cellRef));
    }

    // ---------- Word ----------
    private static List<SourceTable> Docx(Stream content)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read);
        var part = zip.GetEntry("word/document.xml") ?? throw new ImportException("Keine Word-Datei: word/document.xml fehlt.");
        var doc = OfficeXml.Load(part);
        var body = doc.Root?.Element(W + "body");
        if (body is null) return [];

        var result = new List<SourceTable>();
        long total = 0, read = 0;
        var heading = "";
        var n = 0;
        foreach (var el in body.Elements())
        {
            if (el.Name == W + "p")
            {
                if (Importer.HeadingLevel(el.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val")?.Value) > 0)
                    heading = Text(el);
                continue;
            }
            if (el.Name != W + "tbl") continue;
            n++;
            var raw = new List<(int, string[])>();
            var above = new Dictionary<int, string>();
            var line = 0;
            foreach (var tr in el.Elements(W + "tr"))
            {
                line++;
                var cells = new List<string>();
                foreach (var tc in tr.Elements(W + "tc"))
                {
                    var pr = tc.Element(W + "tcPr");
                    var span = int.TryParse(pr?.Element(W + "gridSpan")?.Attribute(W + "val")?.Value, out var g) ? Math.Clamp(g, 1, 50) : 1;
                    var vm = pr?.Element(W + "vMerge");
                    var col = cells.Count;
                    var text = vm is not null && (string?)vm.Attribute(W + "val") != "restart"
                        ? above.GetValueOrDefault(col, "")
                        : string.Join('\n', tc.Elements(W + "p").Select(Text).Where(t => t.Length > 0));
                    read += span;
                    if (read > OfficeXml.MaxCells) throw OfficeXml.TooLarge();
                    for (var i = 0; i < span; i++) { cells.Add(text); above[col + i] = text; }
                }
                raw.Add((line, cells.ToArray()));
            }
            var name = heading.Length > 0 ? $"Tabelle {n} · {heading}" : $"Tabelle {n}";
            if (Build(name, raw, ref total) is { } t) result.Add(t);
        }
        return result;
    }

    /// <summary>Text eines Absatzes oder einer Zelle. Ein weicher Zeilenumbruch bleibt ein Umbruch, ein Tabulator wird ein
    /// Leerzeichen: Sonst klebten «SAP ERP» und «Produktion» aus zwei Zeilen zu «SAP ERPProduktion» zusammen.</summary>
    internal static string Text(XElement p) => string.Concat(p.Descendants().Select(x =>
        x.Name == W + "t" ? x.Value : x.Name == W + "br" || x.Name == W + "cr" ? "\n" : x.Name == W + "tab" ? " " : "")).Trim();

    // ---------- CSV ----------
    private static List<SourceTable> Csv(Stream content)
    {
        long total = 0;
        return Build("Tabelle", ParseCsv(DecodeText(content)), ref total) is { } t ? [t] : [];
    }

    /// <summary>
    /// Text aus einer CSV-Datei. Excel speichert «CSV (Trennzeichen-getrennt)» in Windows-1252; als UTF-8 gelesen
    /// würden Umlaute zu Fragezeichen. Deshalb: UTF-8 (oder UTF-16 mit Kennung), und nur wenn das nicht aufgeht, Windows-1252.
    /// </summary>
    internal static string DecodeText(Stream content)
    {
        using var ms = new MemoryStream();
        content.CopyTo(ms);
        var bytes = ms.ToArray();
        if (bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF))
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.Unicode, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        try
        {
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
            return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);
        }
    }

    /// <summary>
    /// Zerlegt CSV in Zeilen und Zellen. Ein Zeilenumbruch innerhalb von Anführungszeichen gehört zur Zelle;
    /// die Zeilennummer ist die, in der die Zeile in der Datei beginnt.
    /// </summary>
    internal static List<(int Line, string[] Cells)> ParseCsv(string text)
    {
        var first = text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? "";
        var sep = first.Count(c => c == ';') >= first.Count(c => c == ',') ? ';' : ',';
        var rows = new List<(int, string[])>();
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        int line = 1, start = 1;
        void EndRow() { cells.Add(sb.ToString()); sb.Clear(); rows.Add((start, cells.ToArray())); cells.Clear(); }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (c == sep && !quoted) { cells.Add(sb.ToString()); sb.Clear(); }
            else if (c == '\n' && !quoted) { EndRow(); line++; start = line; }
            else if (c == '\r' && !quoted) { /* gehört zum Zeilenende */ }
            else { if (c == '\n') line++; sb.Append(c); }
        }
        if (sb.Length > 0 || cells.Count > 0) EndRow();
        return rows;
    }

    /// <summary>Angezeigter Text einer einfachen Formel: =HYPERLINK("url";"Text") gibt «Text» (ohne zweites Argument die
    /// Adresse), ="Text" gibt «Text», eine reine Zahl die Zahl. Andere Formeln: null.</summary>
    public static string? FormulaText(string f)
    {
        f = f.Trim();
        if (f.StartsWith('=')) f = f[1..].TrimStart();
        if (f.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase)) f = f[6..];
        if (f.StartsWith("HYPERLINK(", StringComparison.OrdinalIgnoreCase) && f.EndsWith(')'))
        {
            var args = SplitArgs(f[10..^1]);
            if (args is null || args.Count is 0 or > 2) return null;
            return Literal(args[^1]);
        }
        return Literal(f);
    }

    private static string? Literal(string a)
    {
        a = a.Trim();
        if (a.Length >= 2 && a[0] == '"' && a[^1] == '"' && !a[1..^1].Replace("\"\"", "").Contains('"')) return a[1..^1].Replace("\"\"", "\"");
        return a.Length > 0 && a.Length <= 20 && double.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? a : null;
    }

    private static List<string>? SplitArgs(string s)
    {
        var args = new List<string>(); var start = 0; var quoted = false; var depth = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch == '"') quoted = !quoted;
            else if (quoted) continue;
            else if (ch == '(') depth++;
            else if (ch == ')') { if (--depth < 0) return null; }
            else if ((ch == ',' || ch == ';') && depth == 0) { args.Add(s[start..i]); start = i + 1; }
        }
        if (quoted || depth != 0) return null;
        args.Add(s[start..]);
        return args;
    }

    /// <summary>Wert einer Excel-Zelle als Text. Ein Datum steht in der Datei als Zahl und wird hier lesbar gemacht.</summary>
    internal static string CellValue(XElement c, List<string> shared, XlsxStyles styles)
    {
        var v = c.Element(S + "v")?.Value ?? string.Concat(c.Descendants(S + "t").Select(t => t.Value));
        var type = (string?)c.Attribute("t");
        // Formel ohne brauchbaren gespeicherten Wert (z. B. Exporte aus Ivanti/Heat mit =HYPERLINK(...), die Excel nie
        // neu berechnet hat: dort steht «0» oder nichts). Dann zählt der angezeigte Text aus der Formel.
        if (c.Element(S + "f")?.Value is { Length: > 0 } formula && (v.Length == 0 || v == "0") && FormulaText(formula) is { } shown)
            return shown;
        if (type == "s" && int.TryParse(v, out var si)) return si >= 0 && si < shared.Count ? shared[si] : "";
        // Fehlerwert einer Formel (#N/A, #REF!): kein Inhalt.
        if (type == "e") return "";
        if (type is null or "n" && styles.IsDate((string?)c.Attribute("s"))
            && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var serial)
            && serial is >= 0 and < 2957000)
        {
            // Ältere Mac-Dateien zählen ab 1904: vier Jahre und ein Tag später.
            var d = DateTime.FromOADate(serial + (styles.Date1904 ? 1462 : 0));
            return serial < 1 ? d.ToString("HH:mm") : d.TimeOfDay == TimeSpan.Zero ? d.ToString("dd.MM.yyyy") : d.ToString("dd.MM.yyyy HH:mm");
        }
        // Excel speichert 2.3 als 2.2999999999999998 und 0.012 als 1.2E-2: so zeigen, wie Excel es zeigt.
        // Ganze Zahlen bleiben, wie sie sind (lange Nummern verlören sonst Stellen).
        if (type is null or "n" && v.IndexOfAny(['.', 'E', 'e']) >= 0
            && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            var plain = number.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return plain.Contains('E') && Math.Abs(number) is > 1e-20 and < 1e20 ? ((decimal)number).ToString(System.Globalization.CultureInfo.InvariantCulture) : plain;
        }
        return v;
    }
}

/// <summary>Welche Zellformate einer Excel-Datei ein Datum oder eine Uhrzeit anzeigen.</summary>
public sealed class XlsxStyles
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly List<bool> _date = [];

    /// <summary>Die Mappe zählt Datumswerte ab 1904 (ältere Mac-Dateien).</summary>
    public bool Date1904 { get; private set; }

    public static XlsxStyles Load(ZipArchive zip)
    {
        var result = new XlsxStyles();
        if (zip.GetEntry("xl/workbook.xml") is { } book
            && (string?)OfficeXml.Load(book).Descendants(S + "workbookPr").FirstOrDefault()?.Attribute("date1904") is "1" or "true") result.Date1904 = true;
        if (zip.GetEntry("xl/styles.xml") is not { } entry) return result;
        var doc = OfficeXml.Load(entry);
        var custom = new Dictionary<int, string>();
        foreach (var f in doc.Descendants(S + "numFmt"))
            if (int.TryParse((string?)f.Attribute("numFmtId"), out var id)) custom[id] = (string?)f.Attribute("formatCode") ?? "";
        foreach (var xf in doc.Descendants(S + "cellXfs").Elements(S + "xf"))
        {
            var id = int.TryParse((string?)xf.Attribute("numFmtId"), out var n) ? n : 0;
            _ = custom.TryGetValue(id, out var code);
            result._date.Add(code is not null ? LooksLikeDate(code) : id is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58);
        }
        return result;
    }

    public bool IsDate(string? styleIndex) => int.TryParse(styleIndex, out var i) && i >= 0 && i < _date.Count && _date[i];

    /// <summary>Eigenes Format wie «TT.MM.JJJJ»: Datumszeichen ausserhalb von Text in Anführungszeichen und eckigen Klammern.</summary>
    public static bool LooksLikeDate(string code)
    {
        // Dauer wie [h]:mm (26:30 Stunden) ist kein Datum.
        if (System.Text.RegularExpressions.Regex.IsMatch(code, @"\[(h+|m+|s+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
        var plain = System.Text.RegularExpressions.Regex.Replace(code, @"""[^""]*""|\[[^\]]*\]|\\.", "");
        return !plain.Contains("General", StringComparison.OrdinalIgnoreCase) && plain.IndexOfAny(['d', 'D', 'm', 'M', 'y', 'Y', 'h', 'H', 's', 'S']) >= 0;
    }
}
