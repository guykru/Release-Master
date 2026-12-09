using System.Reflection;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.UniversalAccessibility;

namespace ReleaseMaster.Domain;

/// <summary>
/// Erzeugt aus einer versiegelten Fassung ein PDF/A mit eingebetteter Schrift (DejaVu Sans, liegt im Programm).
/// PDFsharp nennt die PDF/A-Unterstützung selbst eine Vorschau; der Bau prüft die Dateien deshalb mit veraPDF.
/// </summary>
public static class PdfArchive
{
    internal const string Family = "DejaVu Sans";
    private static readonly object Init = new();
    private static bool _ready;

    private const double Margin = 56, Width = 595 - 2 * Margin, Bottom = 842 - 56;

    public static byte[] Render(SealedRelease r, string hash)
    {
        EnsureFonts();
        var doc = new PdfDocument();
        doc.Info.Title = $"Release Notes {r.Name} {r.Version}";
        doc.Info.Author = r.ApprovedBy;
        doc.Info.Subject = $"Versiegelte Fassung, Prüfwert {hash}";
        doc.Info.Creator = "Release Master";
        doc.SetPdfA();
        var ua = UAManager.ForDocument(doc);
        var sb = ua.StructureBuilder;

        var title = new XFont(Family, 18, XFontStyleEx.Bold);
        var h2 = new XFont(Family, 12, XFontStyleEx.Bold);
        var body = new XFont(Family, 10, XFontStyleEx.Regular);
        var small = new XFont(Family, 8, XFontStyleEx.Regular);

        PdfPage page = null!;
        XGraphics g = null!;
        double y = 0;
        void NewPage()
        {
            g?.Dispose();
            page = doc.AddPage();
            page.Width = XUnit.FromPoint(595);
            page.Height = XUnit.FromPoint(842);
            g = XGraphics.FromPdfPage(page);
            y = Margin;
        }

        void Block(PdfBlockLevelElementTag tag, string text, XFont font, double after)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var lines = Wrap(g, text, font, Width);
            var lh = font.Size * 1.35;
            sb.BeginElement(tag);
            foreach (var line in lines)
            {
                if (y + lh > Bottom) { sb.End(); NewPage(); sb.BeginElement(tag); }
                g.DrawString(line, font, XBrushes.Black, new XRect(Margin, y, Width, lh), XStringFormats.TopLeft);
                y += lh;
            }
            sb.End();
            y += after;
        }

        NewPage();
        sb.BeginElement(PdfGroupingElementTag.Document);
        Block(PdfBlockLevelElementTag.Heading1, $"Release Notes {r.Name} {r.Version}", title, 6);
        Block(PdfBlockLevelElementTag.Paragraph, $"Kunde: {Or(r.Customer)} · Einführung: {Or(DateCh(r.Planned))}", body, 2);
        Block(PdfBlockLevelElementTag.Paragraph, $"{r.ByLine} am {TimeCh(r.Ts)} · Autoren: {string.Join(", ", r.Authors)}", body, r.Simple ? 2 : 14);
        if (r.Simple)
            Block(PdfBlockLevelElementTag.Paragraph, "Im einfachen Modus ohne Prüfung veröffentlicht.", body, 14);
        if (!string.IsNullOrEmpty(r.AuthorException))
            Block(PdfBlockLevelElementTag.Paragraph, $"Ausnahme vom Vier-Augen-Prinzip: {r.AuthorException}", h2, 14);
        foreach (var e in r.Entries)
        {
            if (y + 60 > Bottom) NewPage();
            Block(PdfBlockLevelElementTag.Heading2, $"{e.Category}: {e.Title}", h2, 4);
            Block(PdfBlockLevelElementTag.Paragraph, e.Description, body, 3);
            Block(PdfBlockLevelElementTag.Paragraph, e.TextBusiness.Length > 0 ? "Fachtext: " + e.TextBusiness : "", body, 3);
            Block(PdfBlockLevelElementTag.Paragraph, e.TextTech.Length > 0 ? "Technik: " + e.TextTech : "", body, 3);
            if (r.Simple)
            {
                if (e.Reference.Length > 0) Block(PdfBlockLevelElementTag.Paragraph, "Ticket: " + e.Reference, small, 12);
                else y += 9;
            }
            else Block(PdfBlockLevelElementTag.Paragraph,
                $"Heat: {Or(e.Reference)} · Risiko: {e.Risk} · Verantwortlich: {Or(e.Owner)} · Betroffen: {Or(e.Impact)} · Test: {Or(e.TestEvidence)} · Rollback: {Or(e.Rollback)}"
                + (e.CabException is { Length: > 0 } cab ? $" · Ohne CAB-Freigabe: {cab}" : ""),
                small, 12);
        }
        if (y + 40 > Bottom) NewPage();
        Block(PdfBlockLevelElementTag.Paragraph, $"Prüfwert der versiegelten Fassung (SHA-256): {hash}", small, 0);
        sb.End();
        g.Dispose();

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    private static string DateCh(string iso) => DateOnly.TryParseExact(iso, "yyyy-MM-dd", out var d) ? d.ToString("dd.MM.yyyy") : iso;
    private static string TimeCh(string iso) => DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
        ? t.ToUniversalTime().ToString("dd.MM.yyyy HH:mm") + " UTC" : iso;

    private static string Or(string s) => string.IsNullOrWhiteSpace(s) ? "–" : s;

    /// <summary>Bricht Text an Wortgrenzen um; überlange Wörter werden hart getrennt.</summary>
    internal static List<string> Wrap(XGraphics g, string text, XFont font, double width)
    {
        var result = new List<string>();
        foreach (var para in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in para.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var w = word;
                while (g.MeasureString(w, font).Width > width && w.Length > 1)
                {
                    // Längstes Stück, das in die Zeile passt. Halbieren statt Zeichen für Zeichen: sehr lange Wörter kosten sonst Minuten.
                    int cut = 1, hi = w.Length - 1;
                    while (cut < hi)
                    {
                        var mid = (cut + hi + 1) / 2;
                        if (g.MeasureString(w[..mid], font).Width > width) hi = mid - 1; else cut = mid;
                    }
                    if (line.Length > 0) { result.Add(line); line = ""; }
                    result.Add(w[..cut]);
                    w = w[cut..];
                }
                var candidate = line.Length == 0 ? w : line + " " + w;
                if (g.MeasureString(candidate, font).Width > width) { result.Add(line); line = w; }
                else line = candidate;
            }
            result.Add(line);
        }
        return result;
    }

    internal static void EnsureFonts()
    {
        lock (Init)
        {
            if (_ready) return;
            GlobalFontSettings.FontResolver ??= new EmbeddedFonts();
            _ready = true;
        }
    }

    /// <summary>Liefert die mitgelieferte Schrift, unabhängig von den Schriften des Betriebssystems.</summary>
    private sealed class EmbeddedFonts : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
            new(bold ? "DejaVuSans-Bold" : "DejaVuSans");

        public byte[]? GetFont(string faceName)
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"ReleaseMaster.Fonts.{faceName}.ttf");
            if (s is null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }
}
