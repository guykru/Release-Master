using System.Reflection;
using System.Text;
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

    private const double PageW = 595, PageH = 842, Margin = 48, Width = PageW - 2 * Margin, Bottom = PageH - 64;

    /// <summary>Fassungen für die Zielgruppen. «voll» ist die vollständige Fassung fürs Archiv und für Revisoren.</summary>
    public static readonly string[] Audiences = ["voll", "it", "fach", "mgmt"];

    public static string AudienceLabel(string a) => a switch
    {
        "it" => "IT-Fassung", "fach" => "Fassung für den Fachbereich", "mgmt" => "Management-Kurzfassung", _ => "Vollständige Fassung",
    };

    public static string NormAudience(string? a) => Audiences.Contains(a ?? "") ? a! : "voll";

    // Farben aus dem Logo und der App. Nur Volltöne: PDF/A erlaubt keine Transparenz.
    private static readonly XColor Navy = XColor.FromArgb(0x0F, 0x1B, 0x2D), Slate = XColor.FromArgb(0x3A, 0x45, 0x54),
        Ink = XColor.FromArgb(0x17, 0x21, 0x2F), Grey = XColor.FromArgb(0x56, 0x62, 0x73), Pale = XColor.FromArgb(0xB9, 0xC6, 0xDA),
        Line = XColor.FromArgb(0xDD, 0xE2, 0xEA), Sep = XColor.FromArgb(0xEE, 0xF1, 0xF5), Amber = XColor.FromArgb(0xC7, 0x7A, 0x12),
        AmberBg = XColor.FromArgb(0xFF, 0xFA, 0xF1), Mark = XColor.FromArgb(0xEC, 0xEF, 0xF4);

    /// <summary>Marke pro Kategorie: Beschriftung, Hintergrund, Schrift.</summary>
    internal static (string Label, XColor Bg, XColor Fg) Tag(string category) => category switch
    {
        "Neu" => ("Neu", XColor.FromArgb(0xE8, 0xEE, 0xFD), XColor.FromArgb(0x1D, 0x4E, 0xD8)),
        "Sicherheit" => ("Sicherheit", XColor.FromArgb(0xE3, 0xF4, 0xF7), XColor.FromArgb(0x0E, 0x5F, 0x73)),
        "Fehlerbehebung" => ("Behoben", Sep, Slate),
        "Breaking Change" => ("Aktion nötig", XColor.FromArgb(0xFE, 0xF3, 0xE2), XColor.FromArgb(0x8A, 0x4B, 0x08)),
        _ => (category, Sep, Slate),
    };

    private static readonly string[] Order = ["Breaking Change", "Sicherheit", "Neu", "Fehlerbehebung"];

    private static string SectionTitle(string category) => category switch
    {
        "Breaking Change" => "Aktion nötig", "Sicherheit" => "Sicherheit", "Neu" => "Neue Funktionen", "Fehlerbehebung" => "Behobene Fehler", _ => category,
    };

    /// <summary>Text eines Eintrags für die Zielgruppe.</summary>
    public static string TextFor(SealedEntry e, string audience) => audience switch
    {
        "fach" => First(e.TextBusiness, e.Description),
        "mgmt" => First(e.TextMgmt, e.TextBusiness, e.Description),
        _ => e.Description,
    };

    /// <summary>Einträge der Fassung: Management sieht nur Mittel/Hoch und Breaking Changes, wie in der App.</summary>
    public static IEnumerable<SealedEntry> EntriesFor(SealedRelease r, string audience) => audience == "mgmt"
        ? r.Entries.Where(e => e.Risk is "Mittel" or "Hoch" || e.Category == "Breaking Change")
        : r.Entries;

    private const double LogoW = 132, LogoH = 60;

    /// <summary>Logo auf weisser Fläche oben rechts im Kopfband, Seitenverhältnis bleibt. Ohne Interpolation (PDF/A).</summary>
    private static void DrawLogo(XGraphics g, byte[] logo)
    {
        try
        {
            using var ms = new MemoryStream(logo);
            using var img = XImage.FromStream(ms);
            img.Interpolate = false;
            double x = PageW - Margin - LogoW, y = 56;
            g.DrawRoundedRectangle(new XSolidBrush(XColors.White), x, y, LogoW, LogoH, 8, 8);
            double pad = 8, bw = LogoW - 2 * pad, bh = LogoH - 2 * pad;
            var scale = Math.Min(bw / Math.Max(1, img.PointWidth), bh / Math.Max(1, img.PointHeight));
            double w = img.PointWidth * scale, h = img.PointHeight * scale;
            g.DrawImage(img, x + pad + (bw - w) / 2, y + pad + (bh - h) / 2, w, h);
        }
        catch (Exception) { /* Ein Logo, das sich nicht zeichnen lässt, verhindert das PDF nicht. */ }
    }

    private static string First(params string?[] v) => v.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";

    /// <summary>Versiegelte Fassung als PDF/A. Mit draft ein Entwurf mit Wasserzeichen, ohne Prüfwert.</summary>
    /// <param name="logo">Logo des Kunden aus der Kundenkartei (JPEG oder PNG ohne Transparenz), oben rechts im Kopf.</param>
    /// <param name="demo">Aus der Demo-Datenbank: Wasserzeichen «DEMO» und Hinweis in der Fusszeile.</param>
    public static byte[] Render(SealedRelease r, string hash, string? audience = null, bool draft = false, byte[]? logo = null, bool demo = false)
    {
        var aud = NormAudience(audience);
        r = Printable(r);
        var (_, pages) = Build(r, hash, aud, draft, 0, logo, demo);
        return Build(r, hash, aud, draft, pages, logo, demo).Bytes;
    }

    private static (byte[] Bytes, int Pages) Build(SealedRelease r, string hash, string aud, bool draft, int total, byte[]? logo, bool demo = false)
    {
        EnsureFonts();
        var doc = new PdfDocument();
        doc.Info.Title = $"Release Notes {r.Name} {r.Version}" + (draft ? " (Entwurf)" : "");
        doc.Info.Author = r.ApprovedBy;
        doc.Info.Subject = draft ? "Entwurf, nicht freigegeben" : $"Versiegelte Fassung, Prüfwert {hash}";
        doc.Info.Creator = "Release Master";
        doc.SetPdfA();
        var ua = UAManager.ForDocument(doc);
        var sb = ua.StructureBuilder;

        var title = new XFont(Family, 24, XFontStyleEx.Bold);
        var h2 = new XFont(Family, 12, XFontStyleEx.Bold);
        var bold = new XFont(Family, 9.5, XFontStyleEx.Bold);
        var body = new XFont(Family, 9.5, XFontStyleEx.Regular);
        var small = new XFont(Family, 7.5, XFontStyleEx.Regular);
        var tagFont = new XFont(Family, 7, XFontStyleEx.Bold);
        var kpiFont = new XFont(Family, 16, XFontStyleEx.Bold);
        var markFont = new XFont(Family, 90, XFontStyleEx.Bold);

        PdfPage page = null!;
        XGraphics g = null!;
        double y = 0;
        var pageNo = 0;
        var foot = (demo ? "DEMO, erfundene Beispieldaten · " : "") + (draft ? $"Entwurf vom {AppClock.UtcNow:dd.MM.yyyy HH:mm} UTC · nicht freigegeben"
            : $"{(r.Simple ? "Veröffentlicht" : "Versiegelt")} am {TimeCh(r.Ts)} · Prüfwert {Short(hash)}");
        if (demo) doc.Info.Subject = "DEMO, erfundene Beispieldaten · " + doc.Info.Subject;

        void Artifact(Action draw) { sb.BeginArtifact(); draw(); sb.End(); }
        PdfBlockLevelElementTag? open = null;
        void Open(PdfBlockLevelElementTag tag) { sb.BeginElement(tag); open = tag; }
        void Close() { sb.End(); open = null; }
        // Seitenwechsel mitten in einem Element: Element schliessen und auf der neuen Seite weiterführen.
        void Break() { var t = open; if (t is { } tt) sb.End(); NewPage(); if (t is { } t2) sb.BeginElement(t2); }

        void NewPage()
        {
            g?.Dispose();
            page = doc.AddPage();
            page.Width = XUnit.FromPoint(PageW);
            page.Height = XUnit.FromPoint(PageH);
            g = XGraphics.FromPdfPage(page);
            pageNo++;
            y = Margin;
            Artifact(() =>
            {
                if (draft || demo)
                {
                    var st = g.Save();
                    g.RotateAtTransform(-35, new XPoint(PageW / 2, PageH / 2));
                    g.DrawString(demo ? "DEMO" : "ENTWURF", markFont, new XSolidBrush(Mark), new XRect(0, PageH / 2 - 60, PageW, 120), XStringFormats.Center);
                    g.Restore(st);
                }
                var pen = new XPen(Line, 0.6);
                g.DrawLine(pen, Margin, PageH - 46, PageW - Margin, PageH - 46);
                var fb = new XSolidBrush(Grey);
                g.DrawString(foot, small, fb, new XRect(Margin, PageH - 40, Width - 90, 10), XStringFormats.TopLeft);
                g.DrawString(total > 0 ? $"Seite {pageNo} von {total}" : $"Seite {pageNo}", small, fb, new XRect(Margin, PageH - 40, Width, 10), XStringFormats.TopRight);
                if (pageNo > 1)
                {
                    g.DrawString($"{r.Name} · {r.Version}", small, fb, new XRect(Margin, 26, Width, 10), XStringFormats.TopLeft);
                    g.DrawString(Or(r.Customer), small, fb, new XRect(Margin, 26, Width, 10), XStringFormats.TopRight);
                }
            });
        }

        // Schreibt umbrochenen Text an x mit Breite w; neue Seite, wenn es nicht mehr passt.
        void Text(string text, XFont font, XColor color, double x, double w, double after = 0)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var lh = font.Size * 1.4;
            var brush = new XSolidBrush(color);
            foreach (var line in Wrap(g, text, font, w))
            {
                if (y + lh > Bottom) Break();
                g.DrawString(line, font, brush, new XRect(x, y, w, lh), XStringFormats.TopLeft);
                y += lh;
            }
            y += after;
        }

        void Block(PdfBlockLevelElementTag tag, string text, XFont font, XColor color, double after)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            Open(tag);
            Text(text, font, color, Margin, Width, after);
            Close();
        }

        NewPage();
        sb.BeginElement(PdfGroupingElementTag.Document);

        // Kopf: dunkelblaues Band über die ganze Breite.
        const double BandH = 176;
        Artifact(() =>
        {
            g.DrawRectangle(new XSolidBrush(draft ? Slate : Navy), 0, 0, PageW, BandH);
            g.DrawRectangle(new XSolidBrush(XColor.FromArgb(0x1D, 0x4E, 0xD8)), 0, BandH - 4, PageW, 4);
            g.DrawString("Release Master", new XFont(Family, 9, XFontStyleEx.Bold), new XSolidBrush(Pale), new XRect(Margin, 30, Width, 12), XStringFormats.TopLeft);
            g.DrawString(AudienceLabel(aud), small, new XSolidBrush(Pale), new XRect(Margin, 31, Width, 12), XStringFormats.TopRight);
            if (logo is not null) DrawLogo(g, logo);
        });
        var headW = logo is null ? Width : Width - LogoW - 16;
        y = 70;
        Open(PdfBlockLevelElementTag.Paragraph);
        Text(("Release Notes · " + Or(r.Customer)).ToUpperInvariant(), new XFont(Family, 8, XFontStyleEx.Bold), Pale, Margin, headW, 2);
        Close();
        Open(PdfBlockLevelElementTag.Heading1);
        Text(r.Name, title, XColors.White, Margin, headW, 2);
        Close();
        Open(PdfBlockLevelElementTag.Paragraph);
        Text($"Version {r.Version} · Einführung {Or(DateCh(r.Planned))}" + (draft ? " · Entwurf, nicht freigegeben" : ""), body, XColor.FromArgb(0xDC, 0xE4, 0xF0), Margin, headW);
        Close();
        y = BandH + 18;

        // Kennzahlen.
        var all = r.Entries;
        var kpis = new List<(string N, string L, bool Warn)>
        {
            (all.Length.ToString(), "Einträge", false),
            (all.Count(e => e.Category == "Neu").ToString(), "Neue Funktionen", false),
            (all.Count(e => e.Category == "Fehlerbehebung").ToString(), "Fehler behoben", false),
            (all.Count(e => e.Category == "Sicherheit").ToString(), "Sicherheit", false),
            (all.Count(e => e.Category == "Breaking Change").ToString(), "Aktion nötig", all.Any(e => e.Category == "Breaking Change")),
        };
        const double Gap = 8, KpiH = 44;
        var kw = (Width - Gap * (kpis.Count - 1)) / kpis.Count;
        Artifact(() =>
        {
            for (var i = 0; i < kpis.Count; i++)
            {
                var x = Margin + i * (kw + Gap);
                g.DrawRoundedRectangle(new XPen(kpis[i].Warn ? XColor.FromArgb(0xF3, 0xD7, 0xA8) : Line, 0.8),
                    new XSolidBrush(kpis[i].Warn ? AmberBg : XColors.White), x, y, kw, KpiH, 10, 10);
            }
        });
        Open(PdfBlockLevelElementTag.Paragraph);
        for (var i = 0; i < kpis.Count; i++)
        {
            var x = Margin + i * (kw + Gap) + 9;
            var c = kpis[i].Warn ? XColor.FromArgb(0x8A, 0x4B, 0x08) : Ink;
            g.DrawString(kpis[i].N, kpiFont, new XSolidBrush(c), new XRect(x, y + 6, kw - 18, 20), XStringFormats.TopLeft);
            g.DrawString(kpis[i].L, small, new XSolidBrush(kpis[i].Warn ? c : Grey), new XRect(x, y + 28, kw - 18, 10), XStringFormats.TopLeft);
        }
        Close();
        y += KpiH + 16;

        // Was Sie tun müssen: alle Breaking Changes, oben und auffällig.
        var todo = all.Where(e => e.Category == "Breaking Change").ToList();
        if (todo.Count > 0)
        {
            var lines = todo.Select((e, i) => $"{i + 1}. {e.Title}" + (TextFor(e, aud).Length > 0 ? ": " + TextFor(e, aud) : "")).ToList();
            var boxLines = lines.Sum(l => Wrap(g, l, body, Width - 26).Count);
            var boxH = 24 + boxLines * body.Size * 1.4 + 8;
            if (y + Math.Min(boxH, 200) > Bottom) NewPage();
            var top = y; var boxPage = pageNo;
            Artifact(() =>
            {
                g.DrawRectangle(new XSolidBrush(AmberBg), Margin, top, Width, Math.Min(boxH, Bottom - top));
                g.DrawRectangle(new XSolidBrush(Amber), Margin, top, 4, Math.Min(boxH, Bottom - top));
            });
            y += 8;
            Open(PdfBlockLevelElementTag.Heading2);
            Text("Was Sie tun müssen", bold, Ink, Margin + 14, Width - 26, 3);
            Close();
            foreach (var l in lines) { Open(PdfBlockLevelElementTag.Paragraph); Text(l, body, Ink, Margin + 14, Width - 26); Close(); }
            // Lief der Kasten über die Seite, gilt die Stelle nach dem Text (nicht die Höhe des Kastens ab der ersten Seite).
            y = (pageNo == boxPage ? Math.Max(y, top + boxH) : y) + 14;
        }

        if (r.Simple) Block(PdfBlockLevelElementTag.Paragraph, "Im einfachen Modus ohne Prüfung veröffentlicht.", small, Grey, 4);
        if (!string.IsNullOrEmpty(r.AuthorException))
            Block(PdfBlockLevelElementTag.Paragraph, $"Ausnahme vom Vier-Augen-Prinzip: {r.AuthorException}", bold, Ink, 8);

        var list = EntriesFor(r, aud).ToList();

        // Tabelle mit Kopfzeile: Spaltenbreiten in Anteilen, Zellen umbrochen. Neue Seite wiederholt die Kopfzeile.
        void Table(string[] headers, double[] parts, IEnumerable<(string[] Cells, bool Flag)> rows, int monoCol = -1, int boldCol = 1)
        {
            var sum = parts.Sum();
            var ws = parts.Select(p => Width * p / sum).ToArray();
            var xs = ws.Select((_, i) => Margin + ws.Take(i).Sum()).ToArray();
            const double Pad = 6;
            void HeadRow()
            {
                if (y + 34 > Bottom) NewPage();
                var hy = y;
                Open(PdfBlockLevelElementTag.Paragraph);
                for (var i = 0; i < headers.Length; i++)
                    g.DrawString(headers[i].ToUpperInvariant(), tagFont, new XSolidBrush(Grey), new XRect(xs[i], hy + 2, ws[i] - Pad, 10), XStringFormats.TopLeft);
                Close();
                y += 13;
                var ly2 = y;
                Artifact(() => g.DrawLine(new XPen(Line, 0.8), Margin, ly2, Margin + Width, ly2));
                y += 4;
            }
            HeadRow();
            foreach (var (cells, flag) in rows)
            {
                var wrapped = cells.Select((c, i) => Wrap(g, c, i == monoCol ? small : i == boldCol ? bold : body, ws[i] - Pad)).ToArray();
                var lines = wrapped.Max(w => w.Count) + (flag ? 1 : 0);
                var rh = lines * body.Size * 1.4 + 4;
                if (y + rh > Bottom) { NewPage(); HeadRow(); }
                var top = y;
                Open(PdfBlockLevelElementTag.Paragraph);
                for (var i = 0; i < cells.Length; i++)
                {
                    var f = i == monoCol ? small : i == boldCol ? bold : body;
                    var c = i == boldCol ? Ink : Slate;
                    var ly = top + (i == monoCol ? 1.5 : 0);
                    foreach (var line in wrapped[i])
                    {
                        g.DrawString(line, f, new XSolidBrush(c), new XRect(xs[i], ly, ws[i] - Pad, body.Size * 1.4), XStringFormats.TopLeft);
                        ly += body.Size * 1.4;
                    }
                    if (i == boldCol && flag)
                    {
                        const string Mark = "Speziell testen";
                        var tw = g.MeasureString(Mark, tagFont).Width + 10;
                        var my = ly + 1;
                        g.DrawRoundedRectangle(new XPen(XColor.FromArgb(0xF5, 0xD9, 0xAE), 0.6), new XSolidBrush(AmberBg), xs[i], my, tw, 10, 10, 10);
                        g.DrawString(Mark, tagFont, new XSolidBrush(XColor.FromArgb(0x8A, 0x4B, 0x00)), new XRect(xs[i] + 5, my, tw, 10), XStringFormats.CenterLeft);
                    }
                }
                Close();
                y = top + rh;
                var sy2 = y;
                Artifact(() => g.DrawLine(new XPen(Sep, 0.8), Margin, sy2, Margin + Width, sy2));
                y += 3;
            }
        }

        void Section(string title, string note)
        {
            if (y + 80 > Bottom) NewPage();
            y += 8;
            var top = y;
            Open(PdfBlockLevelElementTag.Heading2);
            Text(title, h2, Ink, Margin, Width - 160);
            Close();
            if (note.Length > 0)
            {
                Open(PdfBlockLevelElementTag.Paragraph);
                g.DrawString(note, small, new XSolidBrush(Grey), new XRect(Margin, top + 3, Width, 10), XStringFormats.TopRight);
                Close();
            }
            var ly = y + 1;
            Artifact(() => g.DrawRectangle(new XSolidBrush(Navy), Margin, ly, Width, 1.5));
            y += 6;
        }

        // Übersicht: Applikationen, Changes und Incidents als Tabellen mit Nummer und Kurzname, dazu was speziell zu testen ist.
        var changes = list.Where(e => HeatSettings.Numbers(e.Reference).Length > 0).ToList();
        var incidents = list.Where(e => HeatSettings.Numbers(e.Reference).Length == 0 && HeatSettings.IncidentNumbers(e.Reference).Length > 0).ToList();
        var problems = list.Where(e => HeatSettings.Numbers(e.Reference).Length == 0 && HeatSettings.IncidentNumbers(e.Reference).Length == 0 && HeatSettings.ProblemNumbers(e.Reference).Length > 0).ToList();
        var apps = r.Apps ?? [];
        var tests = list.Where(e => e.SpecialTest is not null).ToList();
        if ((aud == "mgmt" ? 0 : apps.Length) + changes.Count + incidents.Count + problems.Count + tests.Count > 0)
        {
            if (y + 120 > Bottom) NewPage();
            y += 4;
            Open(PdfBlockLevelElementTag.Heading2);
            Text("Was in diesem Release steckt", new XFont(Family, 15, XFontStyleEx.Bold), Ink, Margin, Width, 1);
            Close();
            var counts = new List<string>();
            if (apps.Length > 0 && aud != "mgmt") counts.Add(apps.Length == 1 ? "1 Applikation" : $"{apps.Length} Applikationen");
            if (changes.Count > 0) counts.Add(changes.Count == 1 ? "1 Change" : $"{changes.Count} Changes");
            if (incidents.Count > 0) counts.Add(incidents.Count == 1 ? "1 Incident" : $"{incidents.Count} Incidents");
            if (problems.Count > 0) counts.Add(problems.Count == 1 ? "1 Problem" : $"{problems.Count} Problems");
            if (tests.Count > 0) counts.Add($"{tests.Count} speziell zu testen");
            Block(PdfBlockLevelElementTag.Paragraph, string.Join(" · ", counts), body, Grey, 6);

            if (tests.Count > 0)
            {
                var lines = tests.Select(e => $"{Ref(e)}  {e.Title}" + (e.SpecialTest!.Trim().Length > 0 ? " · " + e.SpecialTest.Trim() : "")).ToList();
                var boxLines = lines.Sum(l => Wrap(g, l, body, Width - 26).Count);
                var boxH = 24 + boxLines * body.Size * 1.4 + 6;
                if (y + Math.Min(boxH, 200) > Bottom) NewPage();
                var top = y; var boxPage = pageNo;
                Artifact(() =>
                {
                    g.DrawRectangle(new XSolidBrush(AmberBg), Margin, top, Width, Math.Min(boxH, Bottom - top));
                    g.DrawRectangle(new XSolidBrush(Amber), Margin, top, 4, Math.Min(boxH, Bottom - top));
                });
                y += 8;
                Open(PdfBlockLevelElementTag.Heading3);
                Text("Speziell zu testen", bold, Ink, Margin + 14, Width - 26, 3);
                Close();
                foreach (var l in lines) { Open(PdfBlockLevelElementTag.Paragraph); Text(l, body, Ink, Margin + 14, Width - 26); Close(); }
                y = (pageNo == boxPage ? Math.Max(y, top + boxH) : y) + 6;
            }
            if (apps.Length > 0 && aud != "mgmt")
            {
                Section("Applikationen", apps.Length.ToString());
                Table(["Applikation", "Version", "Verantwortlich", "Kritikalität"], [3.2, 1.4, 2, 1.4],
                    apps.Select(a => (new[] { a.Name, Or(a.VersionText()), Or(a.Owner), Or(a.Criticality) }, false)), -1, 0);
            }
            if (changes.Count > 0)
            {
                Section("Changes", changes.Count.ToString());
                Table(["Nummer", "Kurzname", "Art", "Risiko"], [1.3, 4.6, 1.3, 0.9],
                    changes.Select(e => (new[] { Ref(e), e.Title, Tag(e.Category).Label, e.Risk }, e.SpecialTest is not null)), 0);
            }
            if (incidents.Count > 0)
            {
                Section("Incidents", incidents.Count.ToString());
                Table(["Nummer", "Kurzname", "Art", "Risiko"], [1.3, 4.6, 1.3, 0.9],
                    incidents.Select(e => (new[] { Ref(e), e.Title, Tag(e.Category).Label, e.Risk }, e.SpecialTest is not null)), 0);
            }
            if (problems.Count > 0)
            {
                Section("Problems", problems.Count.ToString());
                Table(["Nummer", "Kurzname", "Art", "Risiko"], [1.3, 4.6, 1.3, 0.9],
                    problems.Select(e => (new[] { Ref(e), e.Title, Tag(e.Category).Label, e.Risk }, e.SpecialTest is not null)), 0);
            }
            y += 6;
        }

        // Einträge nach Kategorie, wichtigste zuerst.
        var cats = Order.Where(c => list.Any(e => e.Category == c)).Concat(list.Select(e => e.Category).Where(c => !Order.Contains(c)).Distinct()).ToList();
        const double TagW = 72;
        foreach (var cat in cats)
        {
            if (y + 70 > Bottom) NewPage();
            y += 6;
            Open(PdfBlockLevelElementTag.Heading2);
            Text(SectionTitle(cat), h2, Ink, Margin, Width);
            Close();
            var ly = y + 2;
            Artifact(() => g.DrawRectangle(new XSolidBrush(Navy), Margin, ly, Width, 1.5));
            y += 8;
            foreach (var e in list.Where(x => x.Category == cat))
            {
                if (y + 40 > Bottom) NewPage();
                var (label, bg, fg) = Tag(e.Category);
                var ty = y;
                Artifact(() =>
                {
                    var tw = g.MeasureString(label, tagFont).Width + 12;
                    g.DrawRoundedRectangle(new XSolidBrush(bg), Margin, ty + 1, tw, 12, 12, 12);
                    g.DrawString(label, tagFont, new XSolidBrush(fg), new XRect(Margin + 6, ty + 1, tw, 12), XStringFormats.CenterLeft);
                });
                var x = Margin + TagW; var w = Width - TagW;
                Open(PdfBlockLevelElementTag.Heading3);
                Text((Ref(e).Length > 0 ? Ref(e) + " · " : "") + e.Title, bold, Ink, x, w, 1);
                Close();
                if (e.SpecialTest is { } hint)
                    Block2Ink("Speziell zu testen" + (hint.Trim().Length > 0 ? ": " + hint.Trim() : ""));
                Open(PdfBlockLevelElementTag.Paragraph);
                Text(TextFor(e, aud), body, Slate, x, w, 2);
                if (aud == "voll" && e.TextBusiness.Length > 0) Text("Fachtext: " + e.TextBusiness, body, Slate, x, w, 2);
                // Die vollständige Fassung zeigt alles Versiegelte, auch was nur das Management zu lesen bekam.
                if (aud == "voll" && !string.IsNullOrWhiteSpace(e.TextMgmt)) Text("Management: " + e.TextMgmt, body, Slate, x, w, 2);
                if (aud is "voll" or "it" && e.TextTech.Length > 0) Text("Technik: " + e.TextTech, body, Slate, x, w, 2);
                Close();
                var detail = aud switch
                {
                    "voll" when r.Simple => e.Reference.Length > 0 ? "Ticket: " + e.Reference : "",
                    "voll" => $"Ticket: {Or(e.Reference)} · Risiko: {e.Risk} · Verantwortlich: {Or(e.Owner)} · Betroffen: {Or(e.Impact)} · Auswirkung: {Or(e.ImpactLevel)} · Ausfall: {Or(e.Downtime)} · Test: {Or(e.TestEvidence)} · Rollback: {Or(e.Rollback)}"
                        + (e.CabException is { Length: > 0 } cab ? $" · Ohne CAB-Freigabe: {cab}" : ""),
                    "it" => $"Ticket: {Or(e.Reference)} · Risiko: {e.Risk} · Betroffen: {Or(e.Impact)} · Ausfall: {Or(e.Downtime)} · Rollback: {Or(e.Rollback)}",
                    "mgmt" => $"Risiko: {e.Risk}",
                    _ => "",
                };
                Block2(detail);
                y += 5;
                var sy = y;
                Artifact(() => g.DrawLine(new XPen(Sep, 0.8), x, sy, Margin + Width, sy));
                y += 7;
            }
        }
        if (list.Count == 0) Block(PdfBlockLevelElementTag.Paragraph, "Keine Einträge für diese Fassung.", body, Grey, 8);

        void Block2Ink(string text)
        {
            Open(PdfBlockLevelElementTag.Paragraph);
            Text(text, bold, XColor.FromArgb(0x8A, 0x4B, 0x00), Margin + TagW, Width - TagW, 1);
            Close();
        }

        void Block2(string detail)
        {
            if (detail.Length == 0) return;
            Open(PdfBlockLevelElementTag.Paragraph);
            Text(detail, small, Grey, Margin + TagW, Width - TagW);
            Close();
        }

        // Anhang für Revisoren: Originaltitel aus Heat, wo ein Kurzname steht. Nur in der vollständigen Fassung.
        var originals = aud == "voll" ? list.Where(e => !string.IsNullOrWhiteSpace(e.Original)).ToList() : [];
        if (originals.Count > 0)
        {
            Section("Anhang: Originaltitel aus dem Ticket-System", originals.Count.ToString());
            Block(PdfBlockLevelElementTag.Paragraph, "Die Release Notes zeigen Kurznamen. Massgebend für die Nachverfolgung ist der Titel im Ticketsystem.", small, Grey, 4);
            Table(["Nummer", "Kurzname", "Originaltitel"], [1.3, 2.6, 4.2],
                originals.Select(e => (new[] { Ref(e), e.Title, e.Original! }, false)), 0, -1);
        }

        // Freigabe und Prüfwert.
        if (y + 70 > Bottom) NewPage();
        y += 10;
        Open(PdfBlockLevelElementTag.Heading2);
        Text(draft ? "Stand" : r.Simple ? "Veröffentlichung" : "Freigabe", h2, Ink, Margin, Width, 2);
        Close();
        if (draft) Block(PdfBlockLevelElementTag.Paragraph, "Dieser Entwurf ist nicht freigegeben und nicht versiegelt. Massgebend ist nur die veröffentlichte Fassung.", body, Slate, 2);
        else
        {
            Block(PdfBlockLevelElementTag.Paragraph, $"{r.ByLine} am {TimeCh(r.Ts)}", body, Slate, 1);
            if (r.Authors.Length > 0) Block(PdfBlockLevelElementTag.Paragraph, "Autoren: " + string.Join(", ", r.Authors), body, Slate, 4);
            Block(PdfBlockLevelElementTag.Paragraph, $"Prüfwert der versiegelten Fassung (SHA-256): {hash}", small, Grey, 1);
            Block(PdfBlockLevelElementTag.Paragraph, "Echtheit prüfen: im Archiv von Release Master auf «Prüfen» klicken.", small, Grey, 0);
        }
        sb.End();
        g.Dispose();

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return (ms.ToArray(), pageNo);
    }

    /// <summary>Nummer für die Anzeige: «CHG 4711», «INC 12345», sonst das Feld Heat-Ticket wie erfasst.</summary>
    public static string Ref(SealedEntry e)
    {
        var label = HeatNames.Label(e.Reference);
        return label.Length > 0 ? label : e.Reference.Trim();
    }

    private static string Short(string hash) => hash.Length > 16 ? hash[..8].ToLowerInvariant() + "…" + hash[^8..].ToLowerInvariant() : hash;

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

    private static readonly Lazy<bool[]> Glyphs = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ReleaseMaster.Fonts.DejaVuSans.ttf")!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return FontCoverage(ms.ToArray());
    });

    /// <summary>Welche Zeichen (U+0000 bis U+FFFF) die Schrift kennt, gelesen aus ihrer Zeichentabelle (cmap, Format 4).</summary>
    internal static bool[] FontCoverage(byte[] ttf)
    {
        int U16(int o) => (ttf[o] << 8) | ttf[o + 1];
        int U32(int o) => (U16(o) << 16) | U16(o + 2);
        var covered = new bool[65536];
        var cmap = -1;
        for (int i = 0, n = U16(4); i < n; i++)
            if (ttf[12 + i * 16] == 'c' && ttf[13 + i * 16] == 'm' && ttf[14 + i * 16] == 'a' && ttf[15 + i * 16] == 'p') cmap = U32(12 + i * 16 + 8);
        if (cmap < 0) { Array.Fill(covered, true); return covered; }
        var sub = -1;
        for (int i = 0, n = U16(cmap + 2); i < n; i++)
        {
            var rec = cmap + 4 + i * 8; var at = cmap + U32(rec + 4);
            if (U16(at) == 4 && (sub < 0 || (U16(rec) == 3 && U16(rec + 2) == 1))) sub = at;
        }
        if (sub < 0) { Array.Fill(covered, true); return covered; }
        var segs = U16(sub + 6) / 2;
        int ends = sub + 14, starts = ends + segs * 2 + 2, deltas = starts + segs * 2, ranges = deltas + segs * 2;
        for (var i = 0; i < segs; i++)
        {
            int end = U16(ends + i * 2), start = U16(starts + i * 2), delta = U16(deltas + i * 2), range = U16(ranges + i * 2);
            for (var c = start; c <= end && c < 0xFFFF; c++)
            {
                int glyph;
                if (range == 0) glyph = (c + delta) & 0xFFFF;
                else
                {
                    var o = ranges + i * 2 + range + (c - start) * 2;
                    glyph = o + 1 < ttf.Length ? U16(o) : 0;
                    if (glyph != 0) glyph = (glyph + delta) & 0xFFFF;
                }
                if (glyph != 0) covered[c] = true;
            }
        }
        return covered;
    }

    /// <summary>
    /// Zeichen, die die mitgelieferte Schrift nicht kennt (Emoji, asiatische Schrift), erschienen im PDF als leeres Kästchen
    /// und fehlten im auslesbaren Text. Ein «?» zeigt stattdessen, dass dort etwas stand. Unsichtbare Verbinder fallen weg.
    /// </summary>
    public static string Printable(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var known = Glyphs.Value;
        StringBuilder? sb = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var pair = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            var drop = c is '\u200B' or '\u200C' or '\u200D' or '\u2060' or (>= '\uFE00' and <= '\uFE0F');
            var ok = !drop && !char.IsSurrogate(c) && (c < ' ' || known[c]);
            if (ok) { sb?.Append(c); continue; }
            sb ??= new StringBuilder(text, 0, i, text.Length);
            if (!drop && (sb.Length == 0 || sb[^1] != '?')) sb.Append('?');
            if (pair) i++;
        }
        return sb?.ToString() ?? text;
    }

    private static SealedRelease Printable(SealedRelease r) => r with
    {
        Name = Printable(r.Name), Customer = Printable(r.Customer), Version = Printable(r.Version), ApprovedBy = Printable(r.ApprovedBy),
        Authors = r.Authors.Select(a => Printable(a)).ToArray(), AuthorException = r.AuthorException is null ? null : Printable(r.AuthorException),
        Entries = r.Entries.Select(e => e with
        {
            Reference = Printable(e.Reference), Category = Printable(e.Category), Title = Printable(e.Title), Description = Printable(e.Description),
            TextBusiness = Printable(e.TextBusiness), TextTech = Printable(e.TextTech), Impact = Printable(e.Impact), Owner = Printable(e.Owner),
            TestEvidence = Printable(e.TestEvidence), Rollback = Printable(e.Rollback), ImpactLevel = Printable(e.ImpactLevel), Downtime = Printable(e.Downtime),
            TextMgmt = e.TextMgmt is null ? null : Printable(e.TextMgmt), CabException = e.CabException is null ? null : Printable(e.CabException),
            SpecialTest = e.SpecialTest is null ? null : Printable(e.SpecialTest), Original = e.Original is null ? null : Printable(e.Original),
        }).ToArray(),
        Apps = r.Apps?.Select(a => a with { Name = Printable(a.Name), Version = Printable(a.Version), Owner = Printable(a.Owner),
            NewVersion = a.NewVersion is null ? null : Printable(a.NewVersion) }).ToArray(),
    };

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
