using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReleaseMaster.Domain;

/// <summary>Inhalt einer versiegelten Fassung. Wird als JSON gespeichert und so auch geprüft.</summary>
public sealed record SealedEntry(string Reference, string Category, string Title, string Description, string TextBusiness,
    string TextTech, string Impact, string Owner, string TestEvidence, string Rollback, string ImpactLevel, string Downtime, string Risk,
    string? TextMgmt = null,
    // Nur geschrieben, wenn gesetzt: ältere Fassungen bleiben Zeichen für Zeichen gleich.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? CabException = null,
    // Speziell zu testen: der Testhinweis (leer, wenn keiner). null heisst nicht markiert.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? SpecialTest = null,
    // Originaltitel aus Heat, wenn der Eintrag einen Kurznamen trägt. Für Revisoren im Anhang der vollständigen Fassung.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Original = null);

/// <summary>Eine Applikation, die zum Release gehört, mit Version zum Zeitpunkt des Versiegelns.</summary>
/// <c>NewVersion</c>: die Version nach dem Release, beim Verknüpfen festgehalten. Nur geschrieben, wenn gesetzt: ältere Fassungen
/// bleiben Zeichen für Zeichen gleich.
public sealed record SealedApp(string Name, string Version, string Owner, string Criticality,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? NewVersion = null)
{
    /// <summary>«24.4 → 24.10», wenn eine neue Version festgehalten ist, sonst die Version. Eine Methode, keine Eigenschaft:
    /// sie darf nicht ins JSON der Fassung geraten.</summary>
    public string VersionText() => NewVersion is { Length: > 0 } n && !n.Equals(Version, StringComparison.OrdinalIgnoreCase)
        ? (Version.Length > 0 ? Version : "–") + " → " + n : Version;
}

public sealed record SealedRelease(long ReleaseId, string Name, string Customer, string Version, string Planned,
    string ApprovedBy, string[] Authors, string Ts, SealedEntry[] Entries, string? AuthorException = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Mode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] SealedApp[]? Apps = null)
{
    /// <summary>Im einfachen Modus ohne Prüfung veröffentlicht (statt im Vier-Augen-Prinzip freigegeben).</summary>
    public bool Simple => Mode == Workflow.SealMark;

    /// <summary>«Freigegeben von …» oder «Veröffentlicht von …» für PDF, HTML und Nachweis-Paket.</summary>
    public string ByLine => (Simple ? "Veröffentlicht von " : "Freigegeben von ") + ApprovedBy;
}

public static class Seal
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static SealedEntry From(Entry e) => new(e.Reference, e.Category, e.Title, e.Description, e.TextBusiness, e.TextTech,
        e.Impact, e.Owner, e.TestEvidence, e.Rollback, e.ImpactLevel, e.Downtime, e.Risk, e.TextMgmt,
        e.CabExempt ? $"{e.CabException.Trim()} (gesetzt von {e.CabExceptionBy}, {e.CabExceptionAt})" : null,
        e.SpecialTest ? e.TestHint : null);

    public static string Serialize(SealedRelease r) => JsonSerializer.Serialize(r, Json);
    public static SealedRelease Parse(string content) => JsonSerializer.Deserialize<SealedRelease>(content, Json)!;

    /// <summary>Prüfwert einer Fassung. Der Wert der vorherigen Fassung geht ein, so entsteht eine Kette.</summary>
    public static string Hash(string prevHash, string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prevHash + "\n" + content)));

    /// <summary>
    /// Alle Glieder der Kette in Reihenfolge: versiegelte Fassungen und Platzhalter gelöschter Fassungen (Inhalt dann NULL).
    /// Spalten: id, content, hash, prev_hash.
    /// </summary>
    public const string ChainSql = ChainSelect + " ORDER BY 1";

    /// <summary>Wie <see cref="ChainSql"/>, aber ohne Reihenfolge: zum Einbetten als Unterabfrage.</summary>
    public const string ChainSelect =
        "SELECT id, content, hash, prev_hash FROM seals UNION ALL SELECT seal_id, NULL, hash, prev_hash FROM seal_tombstones";

    /// <summary>Prüfwert des letzten Glieds der Kette, auch wenn diese Fassung inzwischen gelöscht wurde.</summary>
    public static string LastHash(Db.Tx tx) =>
        tx.Scalar("SELECT hash FROM (SELECT id, hash FROM seals UNION ALL SELECT seal_id, hash FROM seal_tombstones) c ORDER BY id DESC LIMIT 1") as string ?? "";

    /// <summary>Prüft ein Glied: Vorgänger stimmt, und bei erhaltenen Fassungen auch der Prüfwert des Inhalts.</summary>
    public static bool LinkOk(string expectedPrev, string? content, string hash, string prevHash) =>
        prevHash == expectedPrev && (content is null || Hash(prevHash, content) == hash);
}

/// <summary>Unterschiede zwischen zwei Ständen. Einträge werden über das Heat-Ticket, sonst über den Titel zugeordnet.</summary>
public static class ReleaseDiff
{
    public sealed record Row(string Kind, string Reference, string Title, string Old, string New, string[] Fields);

    private static string Key(SealedEntry e) => e.Reference.Length > 0 ? "ref:" + e.Reference.ToLowerInvariant() : "title:" + e.Title.ToLowerInvariant();

    public static List<Row> Compare(IEnumerable<SealedEntry> before, IEnumerable<SealedEntry> after)
    {
        var old = before.GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        var rows = new List<Row>();
        var seen = new HashSet<string>();
        foreach (var n in after)
        {
            var k = Key(n);
            seen.Add(k);
            if (!old.TryGetValue(k, out var o)) { rows.Add(new("Neu", n.Reference, n.Title, "", n.Description, [])); continue; }
            var fields = Changed(o, n);
            rows.Add(new(fields.Length == 0 ? "Unverändert" : "Geändert", n.Reference, n.Title, o.Description, n.Description, fields));
        }
        foreach (var (k, o) in old)
            if (!seen.Contains(k)) rows.Add(new("Entfernt", o.Reference, o.Title, o.Description, "", []));
        return rows;
    }

    private static string[] Changed(SealedEntry a, SealedEntry b)
    {
        var f = new List<string>();
        if (a.Title != b.Title) f.Add("Titel");
        if (a.Category != b.Category) f.Add("Kategorie");
        if (a.Description != b.Description) f.Add("Beschreibung");
        if (a.TextBusiness != b.TextBusiness) f.Add("Fachtext");
        if (a.TextTech != b.TextTech) f.Add("Technik");
        if ((a.TextMgmt ?? "") != (b.TextMgmt ?? "")) f.Add("Management-Text");
        if (a.Impact != b.Impact) f.Add("Betroffene Systeme");
        if (a.Owner != b.Owner) f.Add("Verantwortlich");
        if (a.TestEvidence != b.TestEvidence) f.Add("Testnachweis");
        if (a.Rollback != b.Rollback) f.Add("Rollback");
        if (a.ImpactLevel != b.ImpactLevel) f.Add("Auswirkung");
        if (a.Downtime != b.Downtime) f.Add("Unterbrechung");
        if ((a.Original ?? "") != (b.Original ?? "")) f.Add("Originaltitel");
        if (a.Risk != b.Risk) f.Add($"Risiko {a.Risk} → {b.Risk}");
        if ((a.CabException ?? "") != (b.CabException ?? "")) f.Add(b.CabException is null ? "Ausnahme ohne CAB aufgehoben" : "Ausnahme ohne CAB");
        if (a.SpecialTest != b.SpecialTest) f.Add(b.SpecialTest is null ? "Nicht mehr speziell zu testen" : "Speziell zu testen");
        return f.ToArray();
    }
}
