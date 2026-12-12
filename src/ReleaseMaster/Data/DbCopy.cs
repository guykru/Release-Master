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
