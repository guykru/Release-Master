namespace ReleaseMaster.Data;

/// <summary>Welche Datenbank Release Master verwendet.</summary>
public enum DbKind { Sqlite, SqlServer }

/// <summary>
/// Was zwischen den Datenbanken verschieden ist. Die Anweisungen im Code sind in einem gemeinsamen Stil geschrieben
/// (Parameter <c>$a</c>, Schlüsselwörter gross, Namen klein); der Dialekt übersetzt sie, wo nötig, und baut die wenigen
/// Anweisungen, die sich nicht gemeinsam schreiben lassen (Upsert, Einfügen ohne Fehler bei Duplikat, neue ID).
/// </summary>
public abstract class SqlDialect
{
    public abstract DbKind Kind { get; }

    /// <summary>Vorzeichen der Parameternamen beim Binden.</summary>
    public abstract string ParamPrefix { get; }

    /// <summary>Übersetzt eine Anweisung im gemeinsamen Stil in diesen Dialekt.</summary>
    public abstract string Translate(string sql);

    /// <summary>Hängt an ein INSERT an, was die neue ID zurückgibt.</summary>
    public abstract string InsertReturningId(string insertSql);

    /// <summary>
    /// Fügt eine Zeile ein oder ändert sie, wenn es den Schlüssel schon gibt. Die Parameter folgen der Reihenfolge von
    /// <paramref name="columns"/>; <paramref name="keys"/> ist eine Teilmenge davon.
    /// </summary>
    public abstract string Upsert(string table, string[] keys, string[] columns);

    /// <summary>Fügt eine Zeile ein, ausser es gibt sie mit diesem Schlüssel schon (dann geschieht nichts).</summary>
    public abstract string InsertIgnore(string table, string[] keys, string[] columns);

    /// <summary>
    /// Text für LIKE mit <c>ESCAPE '!'</c>, der wörtlich gesucht wird. SQL Server liest auch <c>[</c> als Muster, darum wird es mit maskiert.
    /// </summary>
    public static string LikeLiteral(string s) => s.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_").Replace("[", "![");

    protected static string Param(int i) => "$" + (char)('a' + i);

    public static readonly SqlDialect Sqlite = new SqliteDialect();
}

/// <summary>SQLite: der gemeinsame Stil ist schon SQLite, es gibt nichts zu übersetzen.</summary>
public sealed class SqliteDialect : SqlDialect
{
    public override DbKind Kind => DbKind.Sqlite;
    public override string ParamPrefix => "$";
    public override string Translate(string sql) => sql;
    public override string InsertReturningId(string insertSql) => insertSql + "; SELECT last_insert_rowid();";

    public override string Upsert(string table, string[] keys, string[] columns)
    {
        var values = string.Join(",", columns.Select((_, i) => Param(i)));
        var set = columns.Where(c => !keys.Contains(c)).Select(c => $"{c}=excluded.{c}").ToList();
        var conflict = set.Count == 0 ? "DO NOTHING" : "DO UPDATE SET " + string.Join(", ", set);
        return $"INSERT INTO {table}({string.Join(", ", columns)}) VALUES({values}) ON CONFLICT({string.Join(", ", keys)}) {conflict}";
    }

    public override string InsertIgnore(string table, string[] keys, string[] columns) =>
        $"INSERT OR IGNORE INTO {table}({string.Join(", ", columns)}) VALUES({string.Join(",", columns.Select((_, i) => Param(i)))})";
}
