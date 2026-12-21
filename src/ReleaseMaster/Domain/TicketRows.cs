using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace ReleaseMaster.Domain;

/// <summary>
/// Tickets aus dem Ticket-System mit gelesenen Zusatzspalten, zwischengespeichert, bis sich die Tabelle ändert.
/// Cockpit, Autopilot, Hypercare und Wochenübersicht brauchen dieselben Tickets mehrmals pro Aufruf; mit Zehntausenden
/// Tickets war das JSON-Lesen der grösste Teil der Antwortzeit. Merkmal einer Änderung: Anzahl, letzter Abgleich,
/// letzter Kurzname und Gesamtlänge der Inhalte. Die Werte sind geteilt und dürfen nicht verändert werden.
/// </summary>
public static class TicketRows
{
    public sealed record Row(string Number, string Status, string Subject, Dictionary<string, string> Extra, string Short);

    private sealed record Cached(string Stamp, List<Row> Rows, ConcurrentDictionary<string, object> Derived);

    private static readonly ConditionalWeakTable<Db, ConcurrentDictionary<string, Cached>> Cache = new();

    public static IReadOnlyList<Row> Load(Db db, string table) => Get(db, table).Rows;

    /// <summary>Verwirft den Zwischenspeicher dieser Datenbank, z. B. nach einer Änderung, die das Merkmal nicht erkennt.</summary>
    public static void Forget(Db db) => Cache.Remove(db);

    /// <summary>Nach Nummer aufsteigend (numerisch, wo möglich).</summary>
    public static IReadOnlyList<Row> Sorted(Db db, string table) =>
        Derived(db, table, "sorted", rows => rows.OrderBy(c => long.TryParse(c.Number, out var n) ? n : 0).ToList());

    /// <summary>Etwas aus den Tickets Berechnetes, das bis zur nächsten Änderung der Tabelle gilt.</summary>
    public static T Derived<T>(Db db, string table, string key, Func<IReadOnlyList<Row>, T> make) where T : class
    {
        var e = Get(db, table);
        return (T)e.Derived.GetOrAdd(key, _ => make(e.Rows));
    }

    private static Cached Get(Db db, string table)
    {
        if (table is not ("heat_changes" or "heat_incidents" or "heat_problems")) throw new ArgumentException("Unbekannte Tabelle " + table);
        var stamp = db.Query($"""
            SELECT COUNT(*), COALESCE(MAX(fetched_at), ''), COALESCE(MAX(short_at), ''),
              COALESCE(SUM(length(number) + length(status) + length(subject) + length(extra) + length(short_title)), 0) FROM {table}
            """, x => string.Join("|", Enumerable.Range(0, 4).Select(i => Convert.ToString(x.GetValue(i), CultureInfo.InvariantCulture)))).Single();
        var byTable = Cache.GetValue(db, _ => new ConcurrentDictionary<string, Cached>());
        if (byTable.TryGetValue(table, out var hit) && hit.Stamp == stamp) return hit;
        var rows = db.Query($"SELECT number, status, subject, extra, short_title FROM {table}",
            x => new Row(x.GetString(0), x.GetString(1), x.GetString(2), Autopilot.ParseExtra(x.GetString(3)), x.GetString(4)));
        var fresh = new Cached(stamp, rows, new ConcurrentDictionary<string, object>());
        byTable[table] = fresh;
        return fresh;
    }
}
