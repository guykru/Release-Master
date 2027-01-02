using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace ReleaseMaster.Data;

/// <summary>
/// Kopiert alle Tabellen zwischen einer SQLite-Datei und SQL Server, mit denselben IDs. Grundlage für Sicherung und
/// Wiederherstellen bei SQL Server (das Sicherungsformat bleibt eine SQLite-Datei) und für den Umzug.
/// Massgebend für Tabellen und Spalten ist das SQLite-Schema; SQL Server hat dieselben (siehe Test zum Schema).
/// </summary>
public static class DbCopy
{
    /// <summary>Tabellen mit Schutz gegen Ändern und Löschen.</summary>
    private static readonly string[] Guarded = ["audit", "seals", "seal_logos", "release_checks", "seal_tombstones"];

    /// <summary>Schreibt einen Stand von SQL Server in eine neue SQLite-Datei (aktuelles Schema).</summary>
    public static void ToSqliteFile(Db source, string target)
    {
        if (File.Exists(target)) throw new IOException($"{target} existiert schon.");
        new Db(target, pooling: false).Init();
        using var dst = OpenSqlite(target, readOnly: false);
        var tables = Tables(dst);
        using var src = source.OpenConnection();
        // Unter der Schreibsperre lesen: Kein Schreibender ändert zwischen zwei Tabellen etwas.
        using var st = src.BeginTransaction();
        source.TakeWriteLock(src, st);
        using var dt = dst.BeginTransaction();
        Exec(dst, dt, "DELETE FROM meta");
        foreach (var (table, columns) in tables)
        {
            var list = string.Join(", ", columns.Select(c => $"[{c}]"));
            using var read = src.CreateCommand();
            read.Transaction = st;
            read.CommandText = $"SELECT {list} FROM [{table}]";
            using var r = read.ExecuteReader();
            using var insert = dst.CreateCommand();
            insert.Transaction = dt;
            insert.CommandText = $"INSERT INTO [{table}]({list}) VALUES({string.Join(", ", columns.Select((_, i) => "$p" + i))})";
            var ps = columns.Select((_, i) => { var p = insert.CreateParameter(); p.ParameterName = "$p" + i; insert.Parameters.Add(p); return p; }).ToArray();
            while (r.Read())
            {
                for (var i = 0; i < ps.Length; i++) ps[i].Value = DbRow.Normalize(r.GetValue(i));
                insert.ExecuteNonQuery();
            }
        }
        // Zähler der IDs mitnehmen: Die Kennung eines gelöschten Release oder Eintrags wird so nie neu vergeben
        // (Audit-Trail und Kennzahlen nennen Datensätze über ihre ID).
        foreach (var (table, _) in tables)
        {
            using var q = src.CreateCommand();
            q.Transaction = st;
            q.CommandText = $"SELECT CASE WHEN OBJECTPROPERTY(OBJECT_ID(N'[{table}]'), 'TableHasIdentity')=1 THEN (SELECT CAST(last_value AS BIGINT) FROM sys.identity_columns WHERE object_id=OBJECT_ID(N'[{table}]')) END";
            if (q.ExecuteScalar() is not long last || last <= 0) continue;
            Exec(dst, dt, $"UPDATE sqlite_sequence SET seq={last} WHERE name='{table}' AND seq<{last}");
            Exec(dst, dt, $"INSERT INTO sqlite_sequence(name, seq) SELECT '{table}', {last} WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name='{table}')");
        }
        // Die Schemaversion bei SQLite steht in user_version (von Init gesetzt), nicht in meta.
        Exec(dst, dt, $"DELETE FROM meta WHERE key='{Db.SchemaVersionKey}'");
        dt.Commit();
        st.Commit();
    }

    /// <summary>
    /// Ersetzt den ganzen Inhalt der SQL-Server-Datenbank durch den einer geprüften SQLite-Datei (aktuelles Schema).
    /// Alles in einer Transaktion: Scheitert ein Schritt, bleibt der alte Stand.
    /// </summary>
    public static void FromSqliteFile(string source, Db target)
    {
        using var src = OpenSqlite(source, readOnly: true);
        var tables = Tables(src);
        if (CaseClash(src) is { } clash) throw new Backup.BackupException(clash);
        using var c = (SqlConnection)target.OpenConnection();
        using var t = c.BeginTransaction();
        target.TakeWriteLock(c, t);
        foreach (var (table, _) in tables)
        {
            Exec(c, t, $"ALTER TABLE [{table}] NOCHECK CONSTRAINT ALL");
            if (Guarded.Contains(table)) Exec(c, t, $"DISABLE TRIGGER ALL ON [{table}]");
        }
        foreach (var (table, _) in tables) Exec(c, t, $"DELETE FROM [{table}]");
        foreach (var (table, columns) in tables)
        {
            using var read = src.CreateCommand();
            read.CommandText = $"SELECT {string.Join(", ", columns.Select(x => $"[{x}]"))} FROM [{table}]";
            using var r = read.ExecuteReader();
            using var bulk = new SqlBulkCopy(c, SqlBulkCopyOptions.KeepIdentity | SqlBulkCopyOptions.KeepNulls, t)
            {
                DestinationTableName = $"[{table}]",
                BulkCopyTimeout = 600,
            };
            foreach (var col in columns) bulk.ColumnMappings.Add(col, col);
            bulk.WriteToServer(r);
        }
        // Zähler der IDs wie in der Datei: SQL Server zählte sonst ab der höchsten noch vorhandenen ID weiter und vergäbe
        // die Kennung eines gelöschten Release neu. Dessen Audit-Einträge hingen dann am falschen Release.
        foreach (var (table, seq) in Sequences(src))
        {
            if (tables.All(x => x.Table != table)) continue;
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = $"SELECT CASE WHEN OBJECTPROPERTY(OBJECT_ID(N'[{table}]'), 'TableHasIdentity')=1 THEN 1 ELSE 0 END, (SELECT CAST(last_value AS BIGINT) FROM sys.identity_columns WHERE object_id=OBJECT_ID(N'[{table}]'))";
            bool identity, used;
            using (var r = q.ExecuteReader()) { r.Read(); identity = r.GetInt32(0) == 1; used = !r.IsDBNull(1); }
            // Eine nie benutzte Tabelle vergibt genau den gesetzten Wert, eine benutzte den nächsten.
            if (identity) Exec(c, t, $"DBCC CHECKIDENT (N'[{table}]', RESEED, {(used ? seq : seq + 1)}) WITH NO_INFOMSGS");
        }
        var version = Scalar(src, "PRAGMA user_version");
        Exec(c, t, $"DELETE FROM meta WHERE [key]=N'{Db.SchemaVersionKey}'");
        Exec(c, t, $"INSERT INTO meta([key], value) VALUES(N'{Db.SchemaVersionKey}', N'{Convert.ToInt64(version)}')");
        foreach (var (table, _) in tables)
        {
            // Prüft dabei alle Fremdschlüssel nach: Eine unstimmige Kopie bricht hier ab.
            Exec(c, t, $"ALTER TABLE [{table}] WITH CHECK CHECK CONSTRAINT ALL");
            if (Guarded.Contains(table)) Exec(c, t, $"ENABLE TRIGGER ALL ON [{table}]");
        }
        t.Commit();
    }

    /// <summary>Stand der ID-Zähler in der SQLite-Datei (nur Tabellen mit AUTOINCREMENT, die schon einmal eine Zeile hatten).</summary>
    private static List<(string Table, long Seq)> Sequences(SqliteConnection c)
    {
        var list = new List<(string, long)>();
        if (Convert.ToInt64(Scalar(c, "SELECT COUNT(*) FROM sqlite_master WHERE name='sqlite_sequence'")) == 0) return list;
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name, seq FROM sqlite_sequence WHERE seq>0";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetString(0), r.GetInt64(1)));
        return list;
    }

    /// <summary>
    /// SQLite unterscheidet «Müller AG» und «MÜLLER AG» (Gross/klein kennt es nur für A bis Z), SQL Server nicht.
    /// Solche Paare liessen den Umzug mit einer rohen Datenbankmeldung scheitern: vorher prüfen und klar sagen, was zu tun ist.
    /// </summary>
    public static string? CaseClash(SqliteConnection c)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var names = c.CreateCommand())
        {
            names.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            using var t = names.ExecuteReader();
            while (t.Read()) existing.Add(t.GetString(0));
        }
        // Jede Zeile: eine Eindeutigkeit mit Text auf SQL Server (siehe SqlServerSchema.sql).
        foreach (var (table, columns, what) in new[]
        {
            ("customers", new[] { "name" }, "Kunden"), ("users", new[] { "login" }, "Benutzer"), ("lists", new[] { "name" }, "Listen"),
            ("applications", new[] { "name", "customer" }, "Applikationen"), ("app_targets", new[] { "name" }, "Zielversionen für"),
            ("settings", new[] { "key" }, "Einstellungen"),
        })
        {
            if (!existing.Contains(table)) continue;
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {string.Join(", ", columns.Select(x => $"[{x}]"))} FROM [{table}]";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var parts = Enumerable.Range(0, columns.Length).Select(i => r.GetString(i)).ToArray();
                // SQL Server vergleicht ohne Leerzeichen am Ende.
                var key = string.Join("\u0001", parts.Select(x => x.TrimEnd(' ')));
                var shown = string.Join(" / ", parts.Where(x => x.Length > 0));
                if (seen.TryGetValue(key, out var other))
                    return $"{what} «{other}» und «{shown}» unterscheiden sich nur in Gross- und Kleinschreibung. SQL Server behandelt sie als denselben Namen. Bitte zuerst einen davon umbenennen oder löschen.";
                seen[key] = shown;
            }
        }
        return null;
    }

    /// <summary>Alle Tabellen der SQLite-Datei mit ihren Spalten.</summary>
    public static List<(string Table, string[] Columns)> Tables(SqliteConnection c)
    {
        var names = new List<string>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            using var r = cmd.ExecuteReader();
            while (r.Read()) names.Add(r.GetString(0));
        }
        return names.Select(n =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT name FROM pragma_table_info('{n}') ORDER BY cid";
            using var r = cmd.ExecuteReader();
            var cols = new List<string>();
            while (r.Read()) cols.Add(r.GetString(0));
            return (n, cols.ToArray());
        }).ToList();
    }

    private static SqliteConnection OpenSqlite(string file, bool readOnly)
    {
        // Ohne Fremdschlüsselprüfung: Die Reihenfolge der Tabellen spielt so keine Rolle.
        var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Pooling = false, ForeignKeys = false,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        }.ToString());
        c.Open();
        return c;
    }

    private static void Exec(DbConnection c, DbTransaction? t, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        cmd.CommandTimeout = 600;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(DbConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
