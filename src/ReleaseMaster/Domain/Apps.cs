using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ReleaseMaster.Domain;

/// <summary>Eine Applikation der Applikationsliste. <c>F</c> hält die festen Felder, Schlüssel ist der Spaltenname.</summary>
/// <c>VersionFrom</c>, <c>VersionAt</c> und <c>VersionReleaseId</c> sagen, woher die aktuelle Version stammt (Release, Inventar, Import, von Hand) und seit wann.
public sealed record AppRecord(long Id, Dictionary<string, string> F, Dictionary<string, string> Extra, string Origin, string UpdatedAt, string UpdatedBy,
    string VersionFrom = "", string VersionAt = "", long VersionReleaseId = 0)
{
    public string Name => F["name"];
    public string Customer => F["customer"];
    public string Key => Apps.Key(Name, Customer);
}

/// <summary>Felder, Grenzen und Laden der Applikationsliste.</summary>
public static class Apps
{
    /// <summary>Feste Felder: Bezeichnung in der Oberfläche, Spalte in der Datenbank, höchste Länge.</summary>
    public static readonly (string Label, string Column, int Max)[] Fields =
    [
        ("Name", "name", 200), ("Kunde", "customer", 200), ("Version", "version", 200), ("Verantwortlich", "owner", 200),
        ("Kritikalität", "criticality", 20), ("Status", "status", 20), ("Lieferant", "vendor", 200), ("Datenklasse", "data_class", 200),
        ("Betriebszeit", "operating_hours", 200), ("Beschreibung", "description", 4000),
    ];

    public static readonly string[] Criticalities = ["sehr hoch", "hoch", "mittel", "tief"];
    public static readonly string[] Statuses = ["Aktiv", "Ausser Betrieb"];
    public const int MaxExtra = 50, MaxExtraValue = 1000;

    private static readonly string Columns = "id, " + string.Join(", ", Fields.Select(f => f.Column)) + ", extra, origin, updated_at, updated_by, version_from, version_at, version_release_id";

    /// <summary>Herkunft einer Version. Ein Release schreibt «Release «Name»», die übrigen Wege ihren festen Namen.</summary>
    public const string FromHand = "Von Hand", FromImport = "Import", FromInventory = "Inventar";

    /// <summary>Wiedererkennung über Name und Kunde, ohne Gross- und Kleinschreibung.</summary>
    public static string Key(string name, string customer) => name.Trim().ToLowerInvariant() + "\u0001" + customer.Trim().ToLowerInvariant();

    private static AppRecord Read(System.Data.Common.DbDataReader r)
    {
        var f = new Dictionary<string, string>();
        for (var i = 0; i < Fields.Length; i++) f[Fields[i].Column] = r.GetString(i + 1);
        var n = Fields.Length + 1;
        return new AppRecord(r.GetInt64(0), f, ParseExtra(r.GetString(n)), r.GetString(n + 1), r.GetString(n + 2), r.GetString(n + 3),
            r.GetString(n + 4), r.GetString(n + 5), r.GetInt64(n + 6));
    }

    public static Dictionary<string, string> ParseExtra(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string ExtraJson(Dictionary<string, string> extra) => JsonSerializer.Serialize(extra);

    public static List<AppRecord> All(Db db) => db.Query($"SELECT {Columns} FROM applications ORDER BY customer, name", Read);

    public static List<AppRecord> All(Db.Tx tx) => tx.Read($"SELECT {Columns} FROM applications ORDER BY customer, name", Read);

    public static AppRecord? Get(Db db, long id) => db.Query($"SELECT {Columns} FROM applications WHERE id=$a", Read, id).FirstOrDefault();

    /// <summary>Prüft Felder und Weitere Angaben. Gibt eine Meldung zurück oder null.</summary>
    public static string? Check(Dictionary<string, string> f, Dictionary<string, string> extra)
    {
        foreach (var (label, column, max) in Fields)
            if (f.TryGetValue(column, out var v) && v.Length > max) return $"{label} ist länger als {max} Zeichen";
        if (f.GetValueOrDefault("name", "").Trim().Length == 0) return "Name fehlt";
        if (f.GetValueOrDefault("criticality", "") is { Length: > 0 } c && !Criticalities.Contains(c)) return "Unbekannte Kritikalität";
        if (f.GetValueOrDefault("status", "Aktiv") is var s && !Statuses.Contains(s)) return "Unbekannter Status";
        if (extra.Count > MaxExtra) return $"Höchstens {MaxExtra} weitere Angaben";
        if (extra.Any(e => e.Key.Length > 200 || e.Value.Length > MaxExtraValue)) return $"Eine weitere Angabe ist länger als {MaxExtraValue} Zeichen";
        return null;
    }

    public static long Insert(Db.Tx tx, Dictionary<string, string> f, Dictionary<string, string> extra, string origin, string user, string versionFrom = "")
    {
        var cols = Fields.Select(x => x.Column).ToArray();
        var now = DateTime.UtcNow.ToString("o");
        var hasVersion = f.GetValueOrDefault("version", "").Trim().Length > 0;
        var values = cols.Select(c => (object)f.GetValueOrDefault(c, c == "status" ? "Aktiv" : "").Trim())
            .Concat([ExtraJson(extra), origin, now, user, hasVersion ? versionFrom : "", hasVersion && versionFrom.Length > 0 ? now : ""]).ToArray();
        var names = string.Join(", ", cols) + ", extra, origin, updated_at, updated_by, version_from, version_at";
        var ps = string.Join(", ", values.Select((_, i) => "$" + (char)('a' + i)));
        Customers.Ensure(tx, f.GetValueOrDefault("customer", ""));
        var id = tx.Insert($"INSERT INTO applications({names}) VALUES({ps})", values);
        if (hasVersion) LogVersion(tx, id, 0, "", f["version"].Trim(), versionFrom.Length > 0 ? versionFrom : FromHand, user, new Origin("", "", 0));
        return id;
    }

    /// <summary>Herkunft einer Version, wie sie vor einer Änderung stand (für den Verlauf und ein späteres Zurücksetzen).</summary>
    public sealed record Origin(string From, string At, long ReleaseId);

    public static (string Version, Origin Origin)? Current(Db.Tx tx, long id) => tx.Read(
        "SELECT version, version_from, version_at, version_release_id FROM applications WHERE id=$a",
        r => (r.GetString(0), new Origin(r.GetString(1), r.GetString(2), r.GetInt64(3))), id).Select(x => ((string, Origin)?)x).FirstOrDefault();

    /// <summary>Ein Eintrag im Versionsverlauf der Applikation.</summary>
    public static void LogVersion(Db.Tx tx, long appId, long releaseId, string from, string to, string source, string user, Origin prev) =>
        tx.Insert("""
            INSERT INTO app_versions(app_id, release_id, from_version, to_version, source, changed_at, changed_by, prev_from, prev_at, prev_release_id)
            VALUES($a,$b,$c,$d,$e,$f,$g,$h,$i,$j)
            """, appId, releaseId, from.Trim(), to.Trim(), source, DateTime.UtcNow.ToString("o"), user, prev.From, prev.At, prev.ReleaseId);

    /// <summary>Speichert alle Felder. Ändert sich die Version, hält <paramref name="versionFrom"/> fest, woher die neue stammt
    /// (der Bezug zu einem Release entfällt dann).</summary>
    public static void Update(Db.Tx tx, long id, Dictionary<string, string> f, Dictionary<string, string> extra, string origin, string user, string versionFrom)
    {
        var cur = Current(tx, id);
        var before = cur?.Version ?? "";
        var after = f.GetValueOrDefault("version", "").Trim();
        if (!before.Trim().Equals(after, StringComparison.OrdinalIgnoreCase))
        {
            tx.Exec("UPDATE applications SET version_from=$a, version_at=$b, version_release_id=0 WHERE id=$c",
                after.Length > 0 ? versionFrom : "", after.Length > 0 ? DateTime.UtcNow.ToString("o") : "", id);
            LogVersion(tx, id, 0, before, after, versionFrom, user, cur?.Origin ?? new Origin("", "", 0));
        }
        var cols = Fields.Select(x => x.Column).ToArray();
        var values = cols.Select(c => (object)f.GetValueOrDefault(c, "").Trim()).Concat([ExtraJson(extra), origin, DateTime.UtcNow.ToString("o"), user, id]).ToArray();
        var sets = string.Join(", ", cols.Concat(["extra", "origin", "updated_at", "updated_by"]).Select((c, i) => $"{c}=${(char)('a' + i)}"));
        Customers.Ensure(tx, f.GetValueOrDefault("customer", ""));
        tx.Exec($"UPDATE applications SET {sets} WHERE id=${(char)('a' + values.Length - 1)}", values);
    }

    /// <summary>Übernimmt die Version aus einem Release (nach der Nachbetrachtung). Herkunft wird «Release «Name»» mit Verweis aufs Release.</summary>
    public static void SetFromRelease(Db.Tx tx, long id, string version, long releaseId, string releaseName, string user)
    {
        var now = DateTime.UtcNow.ToString("o");
        if (Current(tx, id) is { } cur) LogVersion(tx, id, releaseId, cur.Version, version, FromRelease(releaseName), user, cur.Origin);
        tx.Exec("UPDATE applications SET version=$a, version_from=$b, version_at=$c, version_release_id=$d, updated_at=$c, updated_by=$e WHERE id=$f",
            version.Trim(), FromRelease(releaseName), now, releaseId, user, id);
    }

    public static string FromRelease(string releaseName) => $"Release «{releaseName.Trim()}»";
}
