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
        catch (Exception e) when (e is InvalidDataException or XmlException or IOException or KeyNotFoundException or ArgumentException)
        {
            throw new ImportException($"Die Datei {fileName} liess sich nicht lesen. Ist sie beschädigt oder ein anderes Format?");
        }
        if (tables.Count == 0)
            throw new ImportException(ext == ".docx"
                ? "Im Word-Dokument wurde keine Tabelle gefunden. Die Applikationen müssen in einer Tabelle stehen."
                : "In der Datei wurde keine Tabelle mit Inhalt gefunden.");
        return tables;
    }

    /// <summary>Grenzen gegen präparierte Dateien, die entpackt oder als Tabelle aufgespannt den Speicher füllen würden.</summary>
    public const int MaxCols = 500, MaxCells = 1_000_000;
    public const long MaxPartBytes = 50L * 1024 * 1024;

    /// <summary>Liest einen XML-Teil aus einer Office-Datei: begrenzte Grösse, keine DTD, keine externen Verweise.</summary>
    internal static XDocument LoadXml(ZipArchiveEntry entry)
    {
        using var s = new LimitedStream(entry.Open(), MaxPartBytes);
        using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    /// <summary>Spalte einer Zelle prüfen: leere Zellen weit rechts werden übergangen (false), gefüllte sind ein Fehler.</summary>
    internal static bool ColumnAllowed(int col, string value)
    {
        if (col < MaxCols) return true;
        if (value.Length == 0) return false;
        throw new ImportException($"Die Tabelle hat mehr als {MaxCols} Spalten. Bitte nur den benötigten Bereich importieren.");
    }

    private static ImportException TooLarge() => new($"Die Tabelle ist zu gross (mehr als {MaxCells} Zellen). Bitte die Liste aufteilen.");

    private sealed class LimitedStream(Stream inner, long max) : Stream
    {
        private long _read;
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            if ((_read += n) > max)
                throw new ImportException($"Die Datei ist entpackt grösser als {max / 1024 / 1024} MB und wird nicht gelesen.");
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>Macht aus rohen Zeilen eine Tabelle: erste nicht leere Zeile ist die Kopfzeile, leere Zeilen fallen weg.</summary>
    private static SourceTable? Build(string name, List<(int Line, string[] Cells)> raw)
    {
        var rows = raw.Select(r => (r.Line, Cells: r.Cells.Select(c => (c ?? "").Trim()).ToArray()))
            .Where(r => r.Cells.Any(c => c.Length > 0)).ToList();
        if (rows.Count == 0) return null;
        if (rows.Count - 1 > MaxRows)
            throw new ImportException($"«{name}» hat mehr als {MaxRows} Zeilen. Bitte die Liste aufteilen.");
        var width = rows.Max(r => r.Cells.Length);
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
        XDocument Load(string path) => LoadXml(zip.GetEntry(path)!);

        var shared = zip.GetEntry("xl/sharedStrings.xml") is null ? new List<string>()
            : Load("xl/sharedStrings.xml").Descendants(S + "si").Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList();

        var sheets = new List<(string Name, string Path)>();
        if (zip.GetEntry("xl/workbook.xml") is not null && zip.GetEntry("xl/_rels/workbook.xml.rels") is not null)
        {
            var rels = new Dictionary<string, string>();
            foreach (var r in Load("xl/_rels/workbook.xml.rels").Descendants(P + "Relationship"))
                if ((string?)r.Attribute("Id") is { } relId && (string?)r.Attribute("Target") is { } relTarget) rels[relId] = relTarget;
            foreach (var sh in Load("xl/workbook.xml").Descendants(S + "sheet"))
                if (rels.TryGetValue((string?)sh.Attribute(R + "id") ?? "", out var target))
                    sheets.Add(((string?)sh.Attribute("name") ?? "", target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target));
        }
        if (sheets.Count == 0)
            sheets = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal))
                .OrderBy(e => e.FullName).Select((e, i) => ($"{i + 1}", e.FullName)).ToList();
        if (sheets.Count == 0) throw new ImportException("Keine Excel-Datei: kein Tabellenblatt gefunden.");

        var result = new List<SourceTable>();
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
                    var v = c.Element(S + "v")?.Value ?? string.Concat(c.Descendants(S + "t").Select(t => t.Value));
                    if ((string?)c.Attribute("t") == "s" && int.TryParse(v, out var si)) v = si >= 0 && si < shared.Count ? shared[si] : "";
                    if (!ColumnAllowed(col, v)) continue;
                    cells[(rowNo, col)] = v;
                    if (cells.Count > MaxCells) throw TooLarge();
                }
            }
            // Verbundene Zellen: der Wert oben links gilt für den ganzen Bereich.
            foreach (var m in doc.Descendants(S + "mergeCell"))
            {
                var parts = ((string?)m.Attribute("ref") ?? "").Split(':');
                if (parts.Length != 2) continue;
                var (r1, c1) = Ref(parts[0]); var (r2, c2) = Ref(parts[1]);
                if (r1 < 1 || c1 < 0 || r2 < r1 || c2 < c1 || r2 - r1 > MaxRows || c2 - c1 > 200 || c2 >= MaxCols) continue;
                if (cells.Count + (long)(r2 - r1 + 1) * (c2 - c1 + 1) > MaxCells) throw TooLarge();
                var value = cells.GetValueOrDefault((r1, c1), "");
                for (var r = r1; r <= r2; r++)
                    for (var c = c1; c <= c2; c++)
                        cells[(r, c)] = value;
            }
            if (cells.Count == 0) continue;
            var width = cells.Keys.Max(k => k.Col) + 1;
            // Zeilen nur mit leeren Zellen zählen nicht; sonst würde jede davon auf volle Breite aufgespannt.
            var filled = cells.Where(c => c.Value.Trim().Length > 0).Select(c => c.Key.Row).ToHashSet();
            if ((long)filled.Count * width > MaxCells) throw TooLarge();
            var raw = filled.Order()
                .Select(r => (r, Enumerable.Range(0, width).Select(c => cells.GetValueOrDefault((r, c), "")).ToArray())).ToList();
            if (Build($"Blatt «{name}»", raw) is { } t) result.Add(t);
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
        var doc = LoadXml(part);
        var body = doc.Root?.Element(W + "body");
        if (body is null) return [];

        var result = new List<SourceTable>();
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
                    for (var i = 0; i < span; i++) { cells.Add(text); above[col + i] = text; }
                }
                raw.Add((line, cells.ToArray()));
            }
            var name = heading.Length > 0 ? $"Tabelle {n} · {heading}" : $"Tabelle {n}";
            if (Build(name, raw) is { } t) result.Add(t);
        }
        return result;
    }

    private static string Text(XElement p) => string.Concat(p.Descendants(W + "t").Select(t => t.Value)).Trim();

    // ---------- CSV ----------
    private static List<SourceTable> Csv(Stream content)
    {
        using var reader = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var first = lines.FirstOrDefault(l => l.Length > 0) ?? "";
        var sep = first.Count(c => c == ';') >= first.Count(c => c == ',') ? ';' : ',';
        var raw = lines.Select((l, i) => (i + 1, Importer.SplitCsv(l, sep))).ToList();
        return Build("Tabelle", raw) is { } t ? [t] : [];
    }
}
