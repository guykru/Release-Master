using System.IO.Compression;
using System.Xml.Linq;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace ReleaseMaster.Domain;

/// <summary>Filter der Seite «Applikationen»: Suche, Kunde und ob Applikationen ausser Betrieb mitkommen.</summary>
public sealed record AppFilter(string Q, string Customer, bool Retired)
{
    /// <summary>Gleiche Regeln wie die Liste in der Oberfläche (wwwroot/js/09-applikationen.js, appsPage).</summary>
    public List<AppRecord> Apply(IEnumerable<AppRecord> all)
    {
        var q = Q.Trim().ToLowerInvariant();
        return all.Where(a => (Retired || a.F["status"] == "Aktiv")
            && (Customer.Length == 0 || a.Customer == Customer)
            && (q.Length == 0 || new[] { a.Name, a.F["owner"], a.Customer, a.F["vendor"], a.F["version"] }.Concat(a.Extra.Values)
                .Any(v => v.ToLowerInvariant().Contains(q)))).ToList();
    }

    /// <summary>Kurzbeschreibung für Kopfzeile und Audit, z. B. «Kunde Musterbank AG, Suche «crm»».</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Customer.Length > 0) parts.Add("Kunde " + Customer);
        if (Q.Trim().Length > 0) parts.Add($"Suche «{Q.Trim()}»");
        parts.Add(Retired ? "mit ausser Betrieb" : "nur in Betrieb");
        return string.Join(", ", parts);
    }
}

/// <summary>
/// Export der Applikationsliste als Excel und PDF. Die Excel-Datei hat dieselben Spaltentitel wie die Felder, damit der
/// Import sie beim Wiedereinlesen von selbst zuordnet; jede «Weitere Angabe» wird eine eigene Spalte.
/// </summary>
public static class AppExport
{
    /// <summary>Spaltentitel: feste Felder in der Reihenfolge von <see cref="Apps.Fields"/>, danach die weiteren Angaben.</summary>
    public static (string[] Header, List<string[]> Rows) Table(IReadOnlyList<AppRecord> apps)
    {
        var fixedLabels = Apps.Fields.Select(f => f.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Reihenfolge des ersten Auftretens; ein Schlüssel, der wie ein festes Feld heisst, bekäme sonst eine doppelte Spalte.
        var extraKeys = apps.SelectMany(a => a.Extra.Keys).Where(k => !fixedLabels.Contains(k)).Distinct(StringComparer.Ordinal).ToList();
        var header = Apps.Fields.Select(f => f.Label).Concat(extraKeys).ToArray();
        var rows = apps.Select(a => Apps.Fields.Select(f => a.F[f.Column]).Concat(extraKeys.Select(k => a.Extra.GetValueOrDefault(k, ""))).ToArray()).ToList();
        return (header, rows);
    }

    public static string FileName(AppFilter filter, string extension)
    {
        var name = "Applikationsliste" + (filter.Customer.Length > 0 ? "-" + filter.Customer : "") + "-" + AppClock.TodayIso;
        return string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_')) + "." + extension;
    }

    // ---------- Excel ----------
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pk = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Ct = "http://schemas.openxmlformats.org/package/2006/content-types";

    public const string SheetName = "Applikationen";

    public static byte[] Xlsx(IReadOnlyList<AppRecord> apps)
    {
        var (header, rows) = Table(apps);
        return Xlsx(SheetName, header, rows);
    }

    /// <summary>Eine Tabelle als Excel-Datei: Kopfzeile fixiert und mit Filter, alle Zellen als Text. Auch für die Kennzahlen.</summary>
    public static byte[] Xlsx(string sheetName, string[] header, List<string[]> rows)
    {
        var lastCol = Column(header.Length - 1);
        var lastRow = rows.Count + 1;

        XElement Cell(int col, int row, string value, int style)
        {
            var c = new XElement(S + "c", new XAttribute("r", Column(col) + row));
            if (style > 0) c.Add(new XAttribute("s", style));
            // Immer Text, nie Formel: ein Wert wie «=HYPERLINK(...)» bleibt so lesbar, wie er erfasst wurde.
            c.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(value))));
            return c;
        }

        // Breite je Spalte nach dem längsten Wert, begrenzt; Beschreibung breiter und umbrochen.
        var widths = header.Select((h, i) => Math.Clamp(Math.Max(h.Length, rows.Count == 0 ? 0 : rows.Max(r => FirstLine(r[i]).Length)) + 2, 10, 60)).ToArray();
        var descCol = Array.IndexOf(header, "Beschreibung");

        var sheet = new XDocument(new XElement(S + "worksheet", new XAttribute(XNamespace.Xmlns + "r", R),
            new XElement(S + "dimension", new XAttribute("ref", $"A1:{lastCol}{lastRow}")),
            new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("tabSelected", 1), new XAttribute("workbookViewId", 0),
                new XElement(S + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")),
                new XElement(S + "selection", new XAttribute("pane", "bottomLeft"), new XAttribute("activeCell", "A2"), new XAttribute("sqref", "A2")))),
            new XElement(S + "sheetFormatPr", new XAttribute("defaultRowHeight", 15)),
            new XElement(S + "cols", widths.Select((w, i) => new XElement(S + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1),
                new XAttribute("width", i == descCol ? 60 : w), new XAttribute("customWidth", 1)))),
            new XElement(S + "sheetData",
                new XElement(S + "row", new XAttribute("r", 1), header.Select((h, i) => Cell(i, 1, h, 1))),
                rows.Select((r, ri) => new XElement(S + "row", new XAttribute("r", ri + 2),
                    r.Select((v, ci) => (v, ci)).Where(x => x.v.Length > 0).Select(x => Cell(x.ci, ri + 2, x.v, 2))))),
            new XElement(S + "autoFilter", new XAttribute("ref", $"A1:{lastCol}{lastRow}")),
            new XElement(S + "pageMargins", new XAttribute("left", 0.5), new XAttribute("right", 0.5), new XAttribute("top", 0.6),
                new XAttribute("bottom", 0.6), new XAttribute("header", 0.3), new XAttribute("footer", 0.3)),
            new XElement(S + "pageSetup", new XAttribute("orientation", "landscape"), new XAttribute("paperSize", 9))));

        var workbook = new XDocument(new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R),
            new XElement(S + "sheets", new XElement(S + "sheet", new XAttribute("name", sheetName), new XAttribute("sheetId", 1), new XAttribute(R + "id", "rId1"))),
            new XElement(S + "definedNames", new XElement(S + "definedName", new XAttribute("name", "_xlnm._FilterDatabase"),
                new XAttribute("localSheetId", 0), new XAttribute("hidden", 1), $"'{sheetName}'!$A$1:${lastCol}${lastRow}"),
                new XElement(S + "definedName", new XAttribute("name", "_xlnm.Print_Titles"), new XAttribute("localSheetId", 0), $"'{sheetName}'!$1:$1"))));

        var styles = new XDocument(new XElement(S + "styleSheet",
            new XElement(S + "fonts", new XAttribute("count", 2),
                new XElement(S + "font", new XElement(S + "sz", new XAttribute("val", 11)), new XElement(S + "name", new XAttribute("val", "Calibri"))),
                new XElement(S + "font", new XElement(S + "b"), new XElement(S + "sz", new XAttribute("val", 11)), new XElement(S + "name", new XAttribute("val", "Calibri")))),
            new XElement(S + "fills", new XAttribute("count", 3),
                new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "gray125"))),
                new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "solid"),
                    new XElement(S + "fgColor", new XAttribute("rgb", "FFE8EEF5")), new XElement(S + "bgColor", new XAttribute("indexed", 64))))),
            new XElement(S + "borders", new XAttribute("count", 2),
                new XElement(S + "border", new XElement(S + "left"), new XElement(S + "right"), new XElement(S + "top"), new XElement(S + "bottom"), new XElement(S + "diagonal")),
                new XElement(S + "border", new XElement(S + "left"), new XElement(S + "right"), new XElement(S + "top"),
                    new XElement(S + "bottom", new XAttribute("style", "thin"), new XElement(S + "color", new XAttribute("rgb", "FF9AA8B8"))), new XElement(S + "diagonal"))),
            new XElement(S + "cellStyleXfs", new XAttribute("count", 1), new XElement(S + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0))),
            new XElement(S + "cellXfs", new XAttribute("count", 3),
                new XElement(S + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("xfId", 0)),
                new XElement(S + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 1), new XAttribute("fillId", 2), new XAttribute("borderId", 1), new XAttribute("xfId", 0),
                    new XAttribute("applyFont", 1), new XAttribute("applyFill", 1), new XAttribute("applyBorder", 1)),
                // Text (Format «@»), oben ausgerichtet und umbrochen: Versionen wie «1.10» bleiben so, wie sie sind.
                new XElement(S + "xf", new XAttribute("numFmtId", 49), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("xfId", 0),
                    new XAttribute("applyNumberFormat", 1), new XAttribute("applyAlignment", 1),
                    new XElement(S + "alignment", new XAttribute("vertical", "top"), new XAttribute("wrapText", 1)))),
            new XElement(S + "cellStyles", new XAttribute("count", 1), new XElement(S + "cellStyle", new XAttribute("name", "Standard"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0)))));

        const string ws = "application/vnd.openxmlformats-officedocument.spreadsheetml";
        var types = new XDocument(new XElement(Ct + "Types",
            new XElement(Ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(Ct + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", ws + ".sheet.main+xml")),
            new XElement(Ct + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"), new XAttribute("ContentType", ws + ".worksheet+xml")),
            new XElement(Ct + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", ws + ".styles+xml"))));

        static XDocument Rels(params (string Id, string Type, string Target)[] rels) => new(new XElement(Pk + "Relationships",
            rels.Select(r => new XElement(Pk + "Relationship", new XAttribute("Id", r.Id), new XAttribute("Type", r.Type), new XAttribute("Target", r.Target)))));
        const string od = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Put(string path, XDocument doc)
            {
                using var s = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
                doc.Declaration = new XDeclaration("1.0", "UTF-8", "yes");
                doc.Save(s, SaveOptions.DisableFormatting);
            }
            Put("[Content_Types].xml", types);
            Put("_rels/.rels", Rels(("rId1", od + "officeDocument", "xl/workbook.xml")));
            Put("xl/workbook.xml", workbook);
            Put("xl/_rels/workbook.xml.rels", Rels(("rId1", od + "worksheet", "worksheets/sheet1.xml"), ("rId2", od + "styles", "styles.xml")));
            Put("xl/styles.xml", styles);
            Put("xl/worksheets/sheet1.xml", sheet);
        }
        return ms.ToArray();
    }

    /// <summary>Spaltenbuchstaben: 0 → A, 25 → Z, 26 → AA.</summary>
    public static string Column(int index)
    {
        var s = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s;
        return s;
    }

    /// <summary>Zeichen, die in XML nicht erlaubt sind (Steuerzeichen aus kopiertem Text), fallen weg.</summary>
    private static string Clean(string s) => s.Any(c => c < 0x20 && c is not '\t' and not '\n' and not '\r' || char.IsSurrogate(c))
        ? new string(s.Where((c, i) => !(c < 0x20 && c is not '\t' and not '\n' and not '\r')
            && (!char.IsSurrogate(c) || (char.IsHighSurrogate(c) ? i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) : i > 0 && char.IsHighSurrogate(s[i - 1])))).ToArray())
        : s;

    private static string FirstLine(string s) { var i = s.IndexOf('\n'); return i < 0 ? s : s[..i]; }

    // ---------- PDF ----------
    private const double PageW = 842, PageH = 595, Margin = 36, Width = PageW - 2 * Margin, Bottom = PageH - 40;

    /// <summary>Spalten der Tabelle im PDF mit relativer Breite. Beschreibung und weitere Angaben folgen unter jeder Zeile.</summary>
    private static readonly (string Label, string Column, double Share)[] PdfColumns =
    [
        ("Name", "name", 15), ("Version", "version", 7), ("Kunde", "customer", 12), ("Verantwortlich", "owner", 12), ("Kritikalität", "criticality", 7.5),
        ("Status", "status", 8), ("Lieferant", "vendor", 11), ("Datenklasse", "data_class", 9), ("Betriebszeit", "operating_hours", 10),
    ];

    public static byte[] Pdf(IReadOnlyList<AppRecord> apps, AppFilter filter, string by)
    {
        PdfArchive.EnsureFonts();
        var stand = AppClock.Now.ToString("dd.MM.yyyy HH:mm");
        var doc = new PdfDocument();
        doc.Info.Title = "Applikationsliste";
        doc.Info.Author = by;
        doc.Info.Subject = $"{apps.Count} Applikationen, {filter.Describe()}, Stand {stand}";
        doc.Info.Creator = "Release Master";

        var title = new XFont(PdfArchive.Family, 16, XFontStyleEx.Bold);
        var bold = new XFont(PdfArchive.Family, 8, XFontStyleEx.Bold);
        var body = new XFont(PdfArchive.Family, 8, XFontStyleEx.Regular);
        var small = new XFont(PdfArchive.Family, 7, XFontStyleEx.Regular);
        var smallBold = new XFont(PdfArchive.Family, 7, XFontStyleEx.Bold);
        var grey = new XSolidBrush(XColor.FromArgb(0x55, 0x60, 0x6E));
        var headFill = new XSolidBrush(XColor.FromArgb(0xE8, 0xEE, 0xF5));
        var rule = new XPen(XColor.FromArgb(0xD5, 0xDB, 0xE3), 0.5);
        const double Pad = 3, Indent = 10;

        var total = PdfColumns.Sum(c => c.Share);
        var widths = PdfColumns.Select(c => c.Share / total * Width).ToArray();
        var lefts = widths.Select((_, i) => Margin + widths.Take(i).Sum()).ToArray();

        XGraphics g = null!;
        double y = 0;
        void Header()
        {
            var lh = bold.Size * 1.3;
            g.DrawRectangle(headFill, Margin, y, Width, lh + 2 * Pad);
            for (var i = 0; i < PdfColumns.Length; i++)
                g.DrawString(PdfColumns[i].Label, bold, XBrushes.Black, new XRect(lefts[i] + Pad, y + Pad, widths[i] - 2 * Pad, lh), XStringFormats.TopLeft);
            y += lh + 2 * Pad + 2;
        }
        void NewPage(bool withHeader)
        {
            g?.Dispose();
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(PageW);
            page.Height = XUnit.FromPoint(PageH);
            g = XGraphics.FromPdfPage(page);
            y = Margin;
            if (withHeader) Header();
        }

        NewPage(false);
        g.DrawString("Applikationsliste", title, XBrushes.Black, new XRect(Margin, y, Width, 20), XStringFormats.TopLeft);
        y += 24;
        g.DrawString($"{apps.Count} {(apps.Count == 1 ? "Applikation" : "Applikationen")} · {filter.Describe()} · Stand {stand} · erstellt von {by}",
            body, grey, new XRect(Margin, y, Width, 12), XStringFormats.TopLeft);
        y += 18;
        Header();
        if (apps.Count == 0)
            g.DrawString("Keine Applikation passt zum Filter.", body, grey, new XRect(Margin + Pad, y + Pad, Width, 12), XStringFormats.TopLeft);

        foreach (var a in apps)
        {
            var cells = PdfColumns.Select((c, i) => PdfArchive.Wrap(g, Or(a.F[c.Column]), i == 0 ? bold : body, widths[i] - 2 * Pad)).ToArray();
            var lh = body.Size * 1.3;
            var rowH = cells.Max(c => c.Count) * lh + 2 * Pad;
            var details = new List<(string Label, string Text)>();
            if (a.F["description"].Length > 0) details.Add(("Beschreibung: ", a.F["description"]));
            if (a.VersionFrom.Length > 0) details.Add(("Version aus: ", a.VersionFrom + (DateTime.TryParse(a.VersionAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? ", " + AppClock.ToLocal(at).ToString("dd.MM.yyyy") : "")));
            details.AddRange(a.Extra.Select(e => (e.Key + ": ", e.Value)));
            var dh = small.Size * 1.3;
            // Zeile und wenigstens die erste Detailzeile bleiben zusammen.
            if (y + rowH + (details.Count > 0 ? dh : 0) > Bottom) NewPage(true);
            for (var i = 0; i < cells.Length; i++)
                for (var l = 0; l < cells[i].Count; l++)
                    g.DrawString(cells[i][l], i == 0 ? bold : body, XBrushes.Black, new XRect(lefts[i] + Pad, y + Pad + l * lh, widths[i] - 2 * Pad, lh), XStringFormats.TopLeft);
            y += rowH;
            foreach (var (label, text) in details)
            {
                var labelW = g.MeasureString(label, smallBold).Width;
                var lines = PdfArchive.Wrap(g, text, small, Width - Indent - labelW - Pad);
                for (var l = 0; l < lines.Count; l++)
                {
                    if (y + dh > Bottom) NewPage(true);
                    if (l == 0) g.DrawString(label, smallBold, grey, new XRect(Margin + Indent, y, labelW, dh), XStringFormats.TopLeft);
                    g.DrawString(lines[l], small, grey, new XRect(Margin + Indent + labelW, y, Width - Indent - labelW, dh), XStringFormats.TopLeft);
                    y += dh;
                }
            }
            if (details.Count > 0) y += Pad;
            g.DrawLine(rule, Margin, y, Margin + Width, y);
            y += 1;
        }
        g.Dispose();

        // Fusszeile erst am Schluss, wenn die Seitenzahl feststeht.
        for (var p = 0; p < doc.PageCount; p++)
        {
            using var fg = XGraphics.FromPdfPage(doc.Pages[p], XGraphicsPdfPageOptions.Append);
            fg.DrawString($"Release Master · Applikationsliste · Stand {stand}", small, grey, new XRect(Margin, PageH - 28, Width, 10), XStringFormats.TopLeft);
            fg.DrawString($"Seite {p + 1} von {doc.PageCount}", small, grey, new XRect(Margin, PageH - 28, Width, 10), XStringFormats.TopRight);
        }

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    private static string Or(string s) => string.IsNullOrWhiteSpace(s) ? "–" : s;
}
