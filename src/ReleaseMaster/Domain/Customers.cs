using System.Text.RegularExpressions;

namespace ReleaseMaster.Domain;

/// <summary>Eine Karteikarte. Der Name ist der Schlüssel, mit dem Releases, Applikationen und Prüfer-Links den Kunden nennen.</summary>
public sealed record Customer(long Id, string Name, string ShortName, string HeatNames, string Notes, bool HasLogo,
    int RhythmNth, int RhythmWeekday, int RhythmLead, string Announce, string UpdatedAt, string UpdatedBy)
{
    public const string Columns = "id, name, short_name, heat_names, notes, CASE WHEN logo<>'' THEN 1 ELSE 0 END, rhythm_nth, rhythm_weekday, rhythm_lead, announce, updated_at, updated_by";

    public static Customer Read(System.Data.Common.DbDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.GetString(4), r.GetInt64(5) != 0, r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetString(9), r.GetString(10), r.GetString(11));

    public bool HasRhythm => RhythmNth is >= 1 and <= 5 && RhythmWeekday is >= 1 and <= 7;

    /// <summary>Namen, unter denen der Kunde in Heat steht (Spalte Kunde, Firma, Organisation …), dazu der eigene Name.</summary>
    public string[] HeatAliases => HeatNames.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Append(Name).Append(ShortName).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

/// <summary>
/// Kundenkartei: Angaben pro Kunde (Kontakte, Rhythmus, Heat-Zuordnung, Logo). In den übrigen Tabellen bleibt der Kunde als Text
/// gespeichert; die Kartei ergänzt ihn nur. Ein Name, der irgendwo neu auftaucht, bekommt von selbst eine Karteikarte.
/// </summary>
public static class Customers
{
    public const int MaxLogoBytes = 300 * 1024, MaxLead = 90;
    public static readonly string[] Weekdays = ["", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];
    public static readonly string[] Nths = ["", "1.", "2.", "3.", "4.", "letzten"];

    public static List<Customer> All(Db db) => db.Query($"SELECT {Customer.Columns} FROM customers ORDER BY name", Customer.Read);

    public static Customer? Get(Db db, long id) => db.Query($"SELECT {Customer.Columns} FROM customers WHERE id=$a", Customer.Read, id).FirstOrDefault();

    public static Customer? Find(Db db, string name)
    {
        var n = name.Trim();
        if (n.Length == 0) return null;
        return db.Query($"SELECT {Customer.Columns} FROM customers WHERE name=$a", Customer.Read, n).FirstOrDefault()
            ?? (OnlyAscii(n) ? null : db.Query($"SELECT {Customer.Columns} FROM customers", Customer.Read).FirstOrDefault(c => SameName(c.Name, n)));
    }

    public static Customer? Find(Db.Tx tx, string name)
    {
        var n = name.Trim();
        if (n.Length == 0) return null;
        return tx.Read($"SELECT {Customer.Columns} FROM customers WHERE name=$a", Customer.Read, n).FirstOrDefault()
            ?? (OnlyAscii(n) ? null : tx.Read($"SELECT {Customer.Columns} FROM customers", Customer.Read).FirstOrDefault(c => SameName(c.Name, n)));
    }

    // SQLite vergleicht ohne Gross/klein nur A bis Z; «Müller AG» und «MÜLLER AG» wären dort zwei Kunden, auf SQL Server einer.
    // Darum Namen mit anderen Zeichen zusätzlich hier vergleichen.
    private static bool OnlyAscii(string s) => s.All(char.IsAscii);

    /// <summary>Derselbe Name ohne Rücksicht auf Gross/klein, auch bei Umlauten.</summary>
    public static bool SameName(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Legt die Karteikarte an, wenn es sie noch nicht gibt.</summary>
    public static void Ensure(Db.Tx tx, string? name)
    {
        var n = name?.Trim() ?? "";
        if (n.Length is > 0 and <= Limits.Name && Find(tx, n) is null) tx.InsertIgnore("customers", ["name"], ["name"], n);
    }

    /// <summary>Nimmt Kundennamen auf, die in Releases, Applikationen oder Prüfer-Links stehen, aber noch keine Karte haben (z. B. aus einer Sicherung).</summary>
    public static void Sync(Db db)
    {
        var missing = db.Query("""
            SELECT DISTINCT trim(customer) FROM (SELECT customer FROM releases UNION ALL SELECT customer FROM applications UNION ALL SELECT customer FROM auditor_links) u
            WHERE trim(customer)<>'' AND trim(customer) NOT IN (SELECT name FROM customers)
            """, r => r.GetString(0));
        if (missing.Count > 0) db.Write(tx => { foreach (var m in missing) Ensure(tx, m); return 0; });
    }

    /// <summary>Text der Regel, z. B. «jeden 3. Donnerstag, 21 Tage vorher anlegen».</summary>
    public static string RhythmText(Customer c) => !c.HasRhythm ? "kein Rhythmus"
        : $"jeden {Nths[c.RhythmNth]} {Weekdays[c.RhythmWeekday]} im Monat, {c.RhythmLead} Tage vorher anlegen";

    /// <summary>Tag der Regel im angegebenen Monat. nth 1 bis 4, 5 heisst der letzte; weekday 1 = Montag bis 7 = Sonntag.</summary>
    public static DateOnly DayInMonth(int year, int month, int nth, int weekday)
    {
        var target = (DayOfWeek)(weekday % 7);
        if (nth == 5)
        {
            var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
            while (last.DayOfWeek != target) last = last.AddDays(-1);
            return last;
        }
        var d = new DateOnly(year, month, 1);
        while (d.DayOfWeek != target) d = d.AddDays(1);
        return d.AddDays(7 * (nth - 1));
    }

    /// <summary>Nächster Termin der Regel am oder nach <paramref name="from"/>.</summary>
    public static DateOnly? NextDate(Customer c, DateOnly from)
    {
        if (!c.HasRhythm) return null;
        for (var i = 0; i < 14; i++)
        {
            var m = new DateOnly(from.Year, from.Month, 1).AddMonths(i);
            var d = DayInMonth(m.Year, m.Month, c.RhythmNth, c.RhythmWeekday);
            if (d >= from) return d;
        }
        return null;
    }

    /// <summary>Passt ein Wert aus Heat (Spalte Kunde, Firma …) zu diesem Kunden?</summary>
    public static bool MatchesHeat(Customer c, string value)
    {
        var v = value.Trim();
        if (v.Length == 0) return false;
        return c.HeatAliases.Any(a => v.Equals(a, StringComparison.OrdinalIgnoreCase)
            || (a.Length >= 4 && WordMatch.Has(v, a)));
    }

    /// <summary>Prüft ein Logo (data:-URL). Erlaubt sind JPEG und PNG ohne Transparenz, weil das PDF/A keine Transparenz kennt.
    /// Gibt die Bytes oder eine Fehlermeldung zurück.</summary>
    public static (byte[]? Bytes, string? Error) ParseLogo(string dataUrl)
    {
        if (dataUrl.Length > MaxLogoBytes * 4 / 3 + 64) return (null, $"Das Logo ist grösser als {MaxLogoBytes / 1024} KB.");
        var m = Regex.Match(dataUrl, @"^data:image/(png|jpeg|jpg);base64,([A-Za-z0-9+/=\s]+)$");
        if (!m.Success) return (null, "Das Logo muss ein PNG- oder JPEG-Bild sein.");
        byte[] b;
        try { b = Convert.FromBase64String(m.Groups[2].Value); }
        catch (FormatException) { return (null, "Das Bild liess sich nicht lesen."); }
        if (b.Length > MaxLogoBytes) return (null, $"Das Logo ist grösser als {MaxLogoBytes / 1024} KB.");
        if (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return (b, null);
        if (b.Length > 33 && b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G')
        {
            var colorType = b[25];
            if (colorType is 4 or 6) return (null, "Das PNG hat einen transparenten Hintergrund. Für das PDF/A bitte ein PNG mit weissem Hintergrund oder ein JPEG verwenden.");
            if (HasChunk(b, "tRNS")) return (null, "Das PNG hat transparente Stellen. Für das PDF/A bitte ein PNG mit weissem Hintergrund oder ein JPEG verwenden.");
            return (b, null);
        }
        return (null, "Das Logo muss ein PNG- oder JPEG-Bild sein.");
    }

    /// <summary>Geht die PNG-Blöcke durch (nicht den ganzen Inhalt, der komprimiert ist).</summary>
    static bool HasChunk(byte[] b, string type)
    {
        var pos = 8;
        while (pos + 8 <= b.Length)
        {
            var len = (long)b[pos] << 24 | (long)b[pos + 1] << 16 | (long)b[pos + 2] << 8 | b[pos + 3];
            var t = System.Text.Encoding.ASCII.GetString(b, pos + 4, 4);
            if (t == type) return true;
            if (t == "IEND") return false;
            pos += (int)Math.Min(len + 12, int.MaxValue - pos);
        }
        return false;
    }

    /// <summary>Hält das aktuelle Logo des Kunden zur versiegelten Fassung fest.</summary>
    public static void KeepLogo(Db.Tx tx, long sealId, string customer)
    {
        var s = tx.Read("SELECT logo FROM customers WHERE lower(name)=lower($a)", r => r.GetString(0), customer.Trim()).FirstOrDefault();
        if (!string.IsNullOrEmpty(s)) tx.InsertIgnore("seal_logos", ["seal_id"], ["seal_id", "logo"], sealId, s);
    }

    /// <summary>Logo, wie es beim Versiegeln galt (null: ohne Logo versiegelt).</summary>
    public static byte[]? SealLogo(Db db, long sealId)
    {
        var s = db.Query("SELECT logo FROM seal_logos WHERE seal_id=$a", r => r.GetString(0), sealId).FirstOrDefault();
        return string.IsNullOrEmpty(s) ? null : ParseLogo(s).Bytes;
    }

    public static byte[]? Logo(Db db, string customer)
    {
        var s = db.Query("SELECT logo FROM customers WHERE lower(name)=lower($a)", r => r.GetString(0), customer.Trim()).FirstOrDefault();
        return string.IsNullOrEmpty(s) ? null : ParseLogo(s).Bytes;
    }
}
