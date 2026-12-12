using System.Collections.Concurrent;
using System.Text;

namespace ReleaseMaster.Data;

/// <summary>
/// Microsoft SQL Server (ab 2019, auch Azure SQL). Übersetzt den gemeinsamen Stil Zeichen für Zeichen, Texte in
/// Hochkommas bleiben unangetastet:
/// <list type="bullet">
/// <item><c>$a</c> → <c>@a</c></item>
/// <item><c>||</c> → <c>+</c> (Texte verketten; NULL bleibt NULL wie bei SQLite)</item>
/// <item><c>LIMIT n</c> → <c>OFFSET 0 ROWS FETCH NEXT n ROWS ONLY</c>, ohne ORDER BY mit <c>ORDER BY (SELECT NULL)</c></item>
/// <item><c>COUNT(</c> → <c>COUNT_BIG(</c>, damit Zahlen wie bei SQLite als long ankommen</item>
/// <item><c>COLLATE NOCASE</c> → Sortierung ohne Gross/klein</item>
/// <item><c>length(</c> → <c>LEN(</c></item>
/// <item>Spaltennamen, die in SQL Server reserviert sind (klein geschrieben: user, key, file, rollback) → <c>[user]</c> …</item>
/// <item>Texte mit Zeichen ausserhalb ASCII bekommen das Präfix <c>N</c></item>
/// </list>
/// Schlüsselwörter stehen im Code gross, Namen klein; nur so lässt sich <c>PRIMARY KEY</c> von der Spalte <c>key</c> trennen.
/// </summary>
public sealed class SqlServerDialect : SqlDialect
{
    /// <summary>
    /// Sortierung aller Textspalten: ohne Gross/klein, mit Akzenten. Eine einzige Sortierung für alle Spalten, damit
    /// Vergleiche zwischen Tabellen nie an verschiedenen Sortierungen scheitern. Wo SQLite NOCASE kennt, ist das gleich;
    /// sonst unterscheidet SQLite Gross/klein, was Release Master dort nicht braucht (Werte stammen aus dem Programm).
    /// </summary>
    public const string CaseInsensitive = "Latin1_General_100_CI_AS_SC";

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "user", "key", "file", "rollback" };
    private readonly ConcurrentDictionary<string, string> _cache = new();

    public override DbKind Kind => DbKind.SqlServer;
    public override string ParamPrefix => "@";

    public override string Translate(string sql) => _cache.Count > 4000 ? Convert(sql) : _cache.GetOrAdd(sql, Convert);

    public override string InsertReturningId(string insertSql) => insertSql + "; SELECT CAST(SCOPE_IDENTITY() AS BIGINT);";

    public override string Upsert(string table, string[] keys, string[] columns)
    {
        var where = Where(keys, columns);
        var set = columns.Select((c, i) => (c, i)).Where(x => !keys.Contains(x.c)).Select(x => $"{x.c}={Param(x.i)}").ToList();
        var insert = $"INSERT INTO {table}({string.Join(", ", columns)}) VALUES({string.Join(",", columns.Select((_, i) => Param(i)))})";
        return set.Count == 0
            ? $"IF NOT EXISTS (SELECT 1 FROM {table} WITH (UPDLOCK, HOLDLOCK) WHERE {where}) {insert};"
            : $"UPDATE {table} WITH (UPDLOCK, HOLDLOCK) SET {string.Join(", ", set)} WHERE {where}; IF @@ROWCOUNT = 0 {insert};";
    }

    public override string InsertIgnore(string table, string[] keys, string[] columns) =>
        $"IF NOT EXISTS (SELECT 1 FROM {table} WITH (UPDLOCK, HOLDLOCK) WHERE {Where(keys, columns)}) " +
        $"INSERT INTO {table}({string.Join(", ", columns)}) VALUES({string.Join(",", columns.Select((_, i) => Param(i)))});";

    private static string Where(string[] keys, string[] columns) =>
        string.Join(" AND ", keys.Select(k => $"{k}={Param(Array.IndexOf(columns, k))}"));

    /// <summary>Die eigentliche Übersetzung (ohne Zwischenspeicher, für Tests direkt aufrufbar).</summary>
    public static string Convert(string sql)
    {
        var sb = new StringBuilder(sql.Length + 32);
        // Pro Klammerebene: steht in der laufenden Abfrage schon ein ORDER BY?
        var orderBy = new Stack<bool>();
        orderBy.Push(false);
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c == '\'')
            {
                var end = i + 1;
                while (end < sql.Length)
                {
                    if (sql[end] == '\'' && end + 1 < sql.Length && sql[end + 1] == '\'') { end += 2; continue; }
                    if (sql[end] == '\'') break;
                    end++;
                }
                var literal = sql[i..Math.Min(end + 1, sql.Length)];
                var prefixed = sb.Length > 0 && (sb[^1] == 'N' || sb[^1] == 'n') && (sb.Length == 1 || !IsWord(sb[^2]));
                if (!prefixed && literal.Any(ch => ch > 127)) sb.Append('N');
                sb.Append(literal);
                i = end + 1;
                continue;
            }
            if (c == '"' || c == '[')
            {
                var close = c == '"' ? '"' : ']';
                var end = sql.IndexOf(close, i + 1);
                if (end < 0) end = sql.Length - 1;
                sb.Append(sql, i, end - i + 1);
                i = end + 1;
                continue;
            }
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                var end = sql.IndexOf('\n', i);
                if (end < 0) end = sql.Length;
                sb.Append(sql, i, end - i);
                i = end;
                continue;
            }
            if (c == '$' && i + 1 < sql.Length && char.IsAsciiLetterLower(sql[i + 1]) && (i + 2 >= sql.Length || !IsWord(sql[i + 2])))
            {
                sb.Append('@').Append(sql[i + 1]);
                i += 2;
                continue;
            }
            if (c == '|' && i + 1 < sql.Length && sql[i + 1] == '|')
            {
                sb.Append('+');
                i += 2;
                continue;
            }
            if (c == '(') { orderBy.Push(false); sb.Append(c); i++; continue; }
            if (c == ')') { if (orderBy.Count > 1) orderBy.Pop(); sb.Append(c); i++; continue; }
            if (c == ';') { orderBy.Pop(); orderBy.Push(false); sb.Append(c); i++; continue; }
            if (IsWordStart(c) && (i == 0 || !IsWord(sql[i - 1])))
            {
                var end = i;
                while (end < sql.Length && IsWord(sql[end])) end++;
                var word = sql[i..end];
                var preceded = i > 0 && (sql[i - 1] == '[' || sql[i - 1] == '"');
                switch (word)
                {
                    case "ORDER" when NextWord(sql, end) is ("BY", _):
                        orderBy.Pop();
                        orderBy.Push(true);
                        sb.Append(word);
                        i = end;
                        continue;
                    case "LIMIT" when NextToken(sql, end) is ({ Length: > 0 } count, var after):
                        if (!orderBy.Peek()) sb.Append("ORDER BY (SELECT NULL) ");
                        var n = count.StartsWith('$') ? "@" + count[1..] : count;
                        sb.Append("OFFSET 0 ROWS FETCH NEXT ").Append(n).Append(" ROWS ONLY");
                        i = after;
                        continue;
                    case "COUNT" when end < sql.Length && sql[end] == '(':
                        sb.Append("COUNT_BIG");
                        i = end;
                        continue;
                    case "length" when end < sql.Length && sql[end] == '(':
                        sb.Append("LEN");
                        i = end;
                        continue;
                    case "COLLATE" when NextWord(sql, end) is ("NOCASE", var after2):
                        sb.Append("COLLATE ").Append(CaseInsensitive);
                        i = after2;
                        continue;
                }
                if (!preceded && Reserved.Contains(word)) sb.Append('[').Append(word).Append(']');
                else sb.Append(word);
                i = end;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static bool IsWordStart(char c) => char.IsAsciiLetter(c) || c == '_';
    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private static (string Word, int After) NextWord(string sql, int from)
    {
        var i = from;
        while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
        var start = i;
        while (i < sql.Length && IsWord(sql[i])) i++;
        return (sql[start..i], i);
    }

    /// <summary>Zahl oder Parameter nach LIMIT.</summary>
    private static (string Token, int After) NextToken(string sql, int from)
    {
        var i = from;
        while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
        var start = i;
        if (i < sql.Length && sql[i] == '$') i++;
        while (i < sql.Length && IsWord(sql[i])) i++;
        return (sql[start..i], i);
    }
}
