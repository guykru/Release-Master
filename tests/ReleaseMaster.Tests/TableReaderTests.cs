using System.IO.Compression;
using System.Security;
using System.Text;
using ReleaseMaster.Api;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

public sealed class TableReaderTests
{
    /// <summary>Kleine Excel-Datei. Jedes Blatt: Name und Zeilen; Zellen als Inline-Text. merges z. B. "A2:A3".</summary>
    public static byte[] Xlsx(params (string Name, string[][] Rows, string[] Merges)[] sheets)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Put(string path, string xml) { using var w = new StreamWriter(zip.CreateEntry(path).Open()); w.Write(xml); }
            const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Put("xl/workbook.xml", $"<workbook xmlns=\"{S}\" xmlns:r=\"{R}\"><sheets>" +
                string.Concat(sheets.Select((s, i) => $"<sheet name=\"{SecurityElement.Escape(s.Name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>")) + "</sheets></workbook>");
            Put("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                string.Concat(sheets.Select((s, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{R}/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>")) + "</Relationships>");
            for (var i = 0; i < sheets.Length; i++)
            {
                var rows = string.Concat(sheets[i].Rows.Select((r, ri) => $"<row r=\"{ri + 1}\">" + string.Concat(r.Select((v, ci) =>
                    v.Length == 0 ? "" : $"<c r=\"{(char)('A' + ci)}{ri + 1}\" t=\"inlineStr\"><is><t>{SecurityElement.Escape(v)}</t></is></c>")) + "</row>"));
                var merges = sheets[i].Merges.Length == 0 ? "" : "<mergeCells>" + string.Concat(sheets[i].Merges.Select(m => $"<mergeCell ref=\"{m}\"/>")) + "</mergeCells>";
                Put($"xl/worksheets/sheet{i + 1}.xml", $"<worksheet xmlns=\"{S}\"><sheetData>{rows}</sheetData>{merges}</worksheet>");
            }
        }
        return ms.ToArray();
    }

    /// <summary>Word-Datei aus Teilen: ("h", Text) Überschrift, ("p", Text) Absatz, ("t", Tabelle) mit Zellen; "^" in einer Zelle = vMerge fortsetzen, "\n" = neuer Absatz.</summary>
    public static byte[] DocxTables(params (string Kind, object Content)[] parts)
    {
        var body = new StringBuilder();
        foreach (var (kind, content) in parts)
        {
            if (kind == "t")
            {
                body.Append("<w:tbl>");
                foreach (var row in (string[][])content)
                {
                    body.Append("<w:tr>");
                    foreach (var cell in row)
                        body.Append(cell == "^" ? "<w:tc><w:tcPr><w:vMerge/></w:tcPr><w:p/></w:tc>"
                            : $"<w:tc><w:tcPr><w:vMerge w:val=\"restart\"/></w:tcPr>{string.Concat(cell.Split('\n').Select(l => $"<w:p><w:r><w:t>{SecurityElement.Escape(l)}</w:t></w:r></w:p>"))}</w:tc>");
                    body.Append("</w:tr>");
                }
                body.Append("</w:tbl>");
            }
            else
                body.Append($"<w:p>{(kind == "h" ? "<w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr>" : "")}<w:r><w:t>{SecurityElement.Escape((string)content)}</w:t></w:r></w:p>");
        }
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            w.Write($"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>");
        }
        return ms.ToArray();
    }

    [Fact]
    public void Excel_liefert_jedes_Blatt_mit_Namen_und_fuellt_verbundene_Zellen()
    {
        var file = Xlsx(
            ("Apps", [["Applikation", "Mandant"], ["Kernbanken", "Musterbank AG"], ["E-Banking", ""]], ["B2:B3"]),
            ("Legende", [["Stufe", "Bedeutung"], ["1", "sehr hoch"]], []));
        var tables = TableReader.Read("liste.xlsx", new MemoryStream(file));
        Assert.Equal(["Blatt «Apps»", "Blatt «Legende»"], tables.Select(t => t.Name));
        Assert.Equal(["Applikation", "Mandant"], tables[0].Header);
        Assert.Equal(2, tables[0].Rows.Count);
        Assert.Equal("Musterbank AG", tables[0].Rows[1][1]);
    }

    [Fact]
    public void Excel_ueberspringt_leere_Zeilen_vor_der_Kopfzeile()
    {
        var file = Xlsx(("Apps", [[""], ["Name", "Version"], ["CRM", "2.0"]], []));
        var t = Assert.Single(TableReader.Read("liste.xlsx", new MemoryStream(file)));
        Assert.Equal(["Name", "Version"], t.Header);
        Assert.Equal([3], t.Lines);
    }

    [Fact]
    public void Word_liefert_jede_Tabelle_mit_Ueberschrift_und_fuellt_vMerge()
    {
        var file = DocxTables(("p", "Einleitung"), ("t", new[] { new[] { "Version", "Autor" }, new[] { "1.0", "RM" } }),
            ("h", "Applikationen"), ("t", new[] { new[] { "System", "Kunde" }, new[] { "Citrix", "KSN" }, new[] { "Portal", "^" } }));
        var tables = TableReader.Read("system.docx", new MemoryStream(file));
        Assert.Equal(["Tabelle 1", "Tabelle 2 · Applikationen"], tables.Select(t => t.Name));
        Assert.Equal("KSN", tables[1].Rows[1][1]);
    }

    [Fact]
    public void Word_ohne_Tabelle_gibt_verstaendlichen_Fehler()
    {
        var e = Assert.Throws<ImportException>(() => TableReader.Read("text.docx", new MemoryStream(DocxTables(("p", "Nur Text")))));
        Assert.Contains("keine Tabelle", e.Message);
    }

    [Fact]
    public void Csv_wird_als_eine_Tabelle_gelesen()
    {
        var t = Assert.Single(TableReader.Read("apps.csv", new MemoryStream(Encoding.UTF8.GetBytes("Name;Kunde\nCRM;\"Muster; AG\"\n"))));
        Assert.Equal("Muster; AG", t.Rows[0][1]);
    }

    [Fact]
    public void Zu_viele_Zeilen_werden_abgelehnt()
    {
        var csv = "Name\n" + string.Concat(Enumerable.Range(0, TableReader.MaxRows + 1).Select(i => $"App {i}\n"));
        var e = Assert.Throws<ImportException>(() => TableReader.Read("gross.csv", new MemoryStream(Encoding.UTF8.GetBytes(csv))));
        Assert.Contains("5000", e.Message);
    }

    [Theory]
    [InlineData("kaputt.xlsx")]
    [InlineData("kaputt.docx")]
    [InlineData("bild.png")]
    public void Kaputte_Datei_gibt_ImportException(string name) =>
        Assert.Throws<ImportException>(() => TableReader.Read(name, new MemoryStream(Encoding.UTF8.GetBytes("kein zip"))));

    /// <summary>Wie ein Heat-Export: Spalte A mit =HYPERLINK(...) ohne berechneten Wert (gespeichert als «0»).</summary>
    private static byte[] FormulaXlsx(int rows)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var sb = new StringBuilder($"<worksheet xmlns=\"{S}\"><sheetData>");
            sb.Append("<row r=\"1\"><c r=\"A1\" t=\"str\"><f>\"Change\"</f><v>0</v></c><c r=\"B1\" t=\"inlineStr\"><is><t>Summary</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>Status</t></is></c></row>");
            for (var i = 0; i < rows; i++)
            {
                var r = i + 2; var n = 4700 + i;
                sb.Append($"<row r=\"{r}\"><c r=\"A{r}\" t=\"str\"><f>HYPERLINK(\"https://heat.example/Change/{n}?a=1,2\",\"{n}\")</f><v>0</v></c>" +
                          $"<c r=\"B{r}\" t=\"inlineStr\"><is><t>Betreff {i}</t></is></c><c r=\"C{r}\" t=\"inlineStr\"><is><t>Approved</t></is></c></row>");
            }
            sb.Append("</sheetData></worksheet>");
            using var w = new StreamWriter(zip.CreateEntry("xl/worksheets/sheet1.xml").Open());
            w.Write(sb.ToString());
        }
        return ms.ToArray();
    }

    [Fact]
    public void Hyperlink_Formel_ohne_berechneten_Wert_liefert_den_angezeigten_Text()
    {
        var t = TableReader.Read("heat.xlsx", new MemoryStream(FormulaXlsx(5)))[0];
        Assert.Equal("Change", t.Header[0]);
        Assert.Equal("4700", t.Rows[0][0]);
        var info = new HeatReadInfo();
        var (kind, list) = HeatImport.ReadAny([t], null, info);
        Assert.Equal(HeatImport.Changes, kind);
        Assert.Equal(5, list.Count);
        Assert.Equal("Change", info.NumberColumn);
    }

    [Theory]
    [InlineData("HYPERLINK(\"http://x/1\",\"4711\")", "4711")]
    [InlineData("=_xlfn.HYPERLINK(\"http://x/1\"; 4711)", "4711")]
    [InlineData("HYPERLINK(\"http://x/1\")", "http://x/1")]
    [InlineData("\"Change\"", "Change")]
    [InlineData("\"a \"\"b\"\"\"", "a \"b\"")]
    [InlineData("A1+1", null)]
    [InlineData("\"a\"&\"b\"", null)]
    [InlineData("HYPERLINK(A1,B1)", null)]
    public void Formeltext(string formula, string? expected) => Assert.Equal(expected, TableReader.FormulaText(formula));
}
