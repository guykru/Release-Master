using System.Security.Claims;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using ReleaseMaster.Auth;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

/// <summary>
/// Seite «Kennzahlen» (Optimierung 3): vier Zahlen über die Releases mit Go, nur lesen. Für Freigeber und Administratoren;
/// Leser, Autoren und Prüfer sehen sie nicht. Export als Excel und PDF wie bei der Applikationsliste, mit Audit-Eintrag.
/// </summary>
public static class KpiApi
{
    private sealed record View(KpiPeriod Period, string Customer, List<KpiRelease> Current, KpiNumbers Now, KpiNumbers Before,
        List<(string Label, int? Median, int Count)> Quarters, List<string> Customers);

    private static View Build(Db db, string? period, string? customer)
    {
        var all = Kpi.Load(db);
        var p = Kpi.Period(period, AppClock.Today);
        var c = (customer ?? "").Trim();
        var current = Kpi.In(all, p.From, p.To, c);
        return new(p, c, current, Kpi.Numbers(current), Kpi.Numbers(Kpi.In(all, p.PrevFrom, p.PrevTo, c)), Kpi.Quarters(all, p.To, c),
            all.Select(r => r.Customer).Where(x => x.Length > 0).Distinct().Order(StringComparer.CurrentCulture).ToList());
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/kpi", (string? period, string? customer, Db db) =>
        {
            var v = Build(db, period, customer);
            static object Nums(KpiNumbers n) => new
            {
                @base = n.Base, reviewed = n.Reviewed, success = n.Success, problems = n.Problems, rolledBack = n.RolledBack,
                punctual = n.Punctual, successPct = n.SuccessPct, punctualPct = n.PunctualPct, medianLead = n.MedianLead,
            };
            return Results.Ok(new
            {
                period = v.Period.Key, from = v.Period.From.ToString("yyyy-MM-dd"), to = v.Period.To.ToString("yyyy-MM-dd"), compare = v.Period.Compare,
                customer = v.Customer, customers = v.Customers,
                now = Nums(v.Now), before = Nums(v.Before),
                rollbacks = Kpi.Sorted(v.Current.Where(r => r.Result == Kpi.RolledBack)).Select(r => new { id = r.Id, name = r.Name, month = Kpi.Month(r.Planned) }),
                quarters = v.Quarters.Select(q => new { label = q.Label, median = q.Median, count = q.Count }),
                rows = Kpi.Sorted(v.Current).Select(r => new
                {
                    id = r.Id, name = r.Name, customer = r.Customer, planned = r.Planned, go = r.Go.ToString("yyyy-MM-dd"), moves = r.Moves, moved = Kpi.Moved(r),
                    lead = r.LeadDays, exceptions = r.Exceptions, result = r.Result, archived = r.Archived,
                }),
            });
        }).RequireAuthorization(AuthSetup.KpiPolicy);

        app.MapGet("/api/kpi/export", (string? format, string? period, string? customer, ClaimsPrincipal u, Db db, HttpContext ctx) =>
        {
            // Schreibt in den Audit-Trail: nur aus Release Master heraus (GET ist sonst vom CSRF-Schutz ausgenommen).
            if (ctx.Request.Headers["Sec-Fetch-Site"].ToString() is { Length: > 0 } site && site is not ("same-origin" or "none"))
                return Http.Fail(403, "Der Export kann nur aus Release Master heraus abgerufen werden.");
            var kind = (format ?? "").Trim().ToLowerInvariant();
            if (kind is not ("xlsx" or "pdf")) return Results.BadRequest("Format muss xlsx oder pdf sein.");
            var v = Build(db, period, customer);
            var bytes = kind == "xlsx" ? AppExport.Xlsx("Kennzahlen", Kpi.Header, Kpi.Rows(v.Current)) : Pdf(v, u.Display());
            var scope = Describe(v);
            db.Write(tx =>
            {
                tx.Audit(u.Login(), "Kennzahlen exportiert", $"{(kind == "xlsx" ? "Excel" : "PDF")}, {v.Now.Base} Releases, {scope}");
                return 0;
            });
            var name = "Kennzahlen" + (v.Customer.Length > 0 ? "-" + v.Customer : "") + "-" + AppClock.TodayIso;
            name = string.Concat(name.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' ? ch : '_')) + "." + kind;
            return Results.File(bytes, kind == "xlsx" ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "application/pdf", name);
        }).RequireAuthorization(AuthSetup.KpiPolicy);
    }

    private static string Describe(View v) =>
        $"{v.Period.From:dd.MM.yyyy} bis {v.Period.To:dd.MM.yyyy}, {(v.Customer.Length > 0 ? "Kunde " + v.Customer : "alle Kunden")}";

    private static string Pct(int? p) => p is { } x ? x + " %" : "–";

    private static byte[] Pdf(View v, string by)
    {
        PdfArchive.EnsureFonts();
        const double PageW = 842, PageH = 595, Margin = 36, Width = PageW - 2 * Margin, Bottom = PageH - 40, Pad = 3;
        var stand = AppClock.Now.ToString("dd.MM.yyyy HH:mm");
        var doc = new PdfDocument();
        doc.Info.Title = "Kennzahlen über Releases";
        doc.Info.Author = by;
        doc.Info.Subject = Describe(v);
        doc.Info.Creator = "Release Master";
        var title = new XFont(PdfArchive.Family, 16, XFontStyleEx.Bold);
        var big = new XFont(PdfArchive.Family, 18, XFontStyleEx.Bold);
        var bold = new XFont(PdfArchive.Family, 8, XFontStyleEx.Bold);
        var body = new XFont(PdfArchive.Family, 8, XFontStyleEx.Regular);
        var small = new XFont(PdfArchive.Family, 7, XFontStyleEx.Regular);
        var grey = new XSolidBrush(XColor.FromArgb(0x55, 0x60, 0x6E));
        var headFill = new XSolidBrush(XColor.FromArgb(0xE8, 0xEE, 0xF5));
        var rule = new XPen(XColor.FromArgb(0xD5, 0xDB, 0xE3), 0.5);

        double[] shares = [20, 15, 9, 9, 12, 10, 8, 17];
        var widths = shares.Select(s => s / shares.Sum() * Width).ToArray();
        var lefts = widths.Select((_, i) => Margin + widths.Take(i).Sum()).ToArray();
        XGraphics g = null!;
        double y = 0;
        void Header()
        {
            var lh = bold.Size * 1.3;
            g.DrawRectangle(headFill, Margin, y, Width, lh + 2 * Pad);
            for (var i = 0; i < Kpi.Header.Length; i++)
                g.DrawString(Kpi.Header[i], bold, XBrushes.Black, new XRect(lefts[i] + Pad, y + Pad, widths[i] - 2 * Pad, lh), XStringFormats.TopLeft);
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
        g.DrawString("Kennzahlen über Releases", title, XBrushes.Black, new XRect(Margin, y, Width, 20), XStringFormats.TopLeft);
        y += 24;
        g.DrawString($"{Describe(v)} · {v.Now.Base} Releases mit Go, davon {v.Now.Reviewed} mit Nachbetrachtung · Stand {stand} · erstellt von {by}",
            body, grey, new XRect(Margin, y, Width, 12), XStringFormats.TopLeft);
        y += 22;
        var n = v.Now;
        (string Label, string Value, string Text)[] tiles =
        [
            ("Erfolgreich eingeführt", Pct(n.SuccessPct), $"{n.Success} von {n.Reviewed} Nachbetrachtungen «Erfolgreich»"),
            ("Termintreue", Pct(n.PunctualPct), $"{n.Punctual} von {n.Base} nach dem Go nicht mehr verschoben"),
            ("Durchlaufzeit (Median)", Kpi.Lead(n.MedianLead), "von «Release angelegt» bis Go"),
            ("Zurückgerollt", n.RolledBack.ToString(), $"im Vergleichszeitraum {v.Before.RolledBack}"),
        ];
        var tw = Width / 4;
        for (var i = 0; i < tiles.Length; i++)
        {
            var x = Margin + i * tw;
            g.DrawString(tiles[i].Label, bold, grey, new XRect(x, y, tw - 8, 10), XStringFormats.TopLeft);
            g.DrawString(tiles[i].Value, big, XBrushes.Black, new XRect(x, y + 12, tw - 8, 22), XStringFormats.TopLeft);
            g.DrawString(tiles[i].Text, small, grey, new XRect(x, y + 36, tw - 8, 10), XStringFormats.TopLeft);
        }
        y += 54;
        g.DrawString($"Ergebnis der Nachbetrachtung: Erfolgreich {n.Success} · Mit Problemen {n.Problems} · Zurückgerollt {n.RolledBack} · Ohne Nachbetrachtung {n.Base - n.Reviewed}",
            body, XBrushes.Black, new XRect(Margin, y, Width, 12), XStringFormats.TopLeft);
        y += 20;
        Header();
        var rows = Kpi.Rows(v.Current);
        if (rows.Count == 0)
            g.DrawString("Im Zeitraum hat kein Release ein Go.", body, grey, new XRect(Margin + Pad, y + Pad, Width, 12), XStringFormats.TopLeft);
        foreach (var r in rows)
        {
            var cells = r.Select((c, i) => PdfArchive.Wrap(g, c, i == 0 ? bold : body, widths[i] - 2 * Pad)).ToArray();
            var lh = body.Size * 1.3;
            var rowH = cells.Max(c => c.Count) * lh + 2 * Pad;
            if (y + rowH > Bottom) NewPage(true);
            for (var i = 0; i < cells.Length; i++)
                for (var l = 0; l < cells[i].Count; l++)
                    g.DrawString(cells[i][l], i == 0 ? bold : body, XBrushes.Black, new XRect(lefts[i] + Pad, y + Pad + l * lh, widths[i] - 2 * Pad, lh), XStringFormats.TopLeft);
            y += rowH;
            g.DrawLine(rule, Margin, y, Margin + Width, y);
            y += 1;
        }
        g.Dispose();
        for (var p = 0; p < doc.PageCount; p++)
        {
            using var fg = XGraphics.FromPdfPage(doc.Pages[p], XGraphicsPdfPageOptions.Append);
            fg.DrawString($"Release Master · Kennzahlen · Stand {stand}", small, grey, new XRect(Margin, PageH - 28, Width, 10), XStringFormats.TopLeft);
            fg.DrawString($"Seite {p + 1} von {doc.PageCount}", small, grey, new XRect(Margin, PageH - 28, Width, 10), XStringFormats.TopRight);
        }
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }
}
