using System.Data.Common;
using System.Reflection;

namespace ReleaseMaster.Data;

/// <summary>
/// Schema bei SQL Server. Eine leere Datenbank bekommt das ganze Schema in einem Zug (Data/SqlServerSchema.sql,
/// entspricht SQLite-Schema <see cref="Db.SchemaVersion"/>). Künftige Schemaänderungen kommen als eigene Schritte
/// hierher, je für SQLite (Db.cs) und SQL Server.
/// </summary>
internal static class SqlServerSchema
{
    public static void Init(Db db)
    {
        using var c = db.OpenConnection();
        using var t = c.BeginTransaction();
        // Auch ein zweiter Prozess, der gleichzeitig startet, legt das Schema nicht doppelt an.
        db.TakeWriteLock(c, t);
        if (Scalar(c, t, "SELECT OBJECT_ID(N'dbo.meta', N'U')") is null or DBNull)
        {
            var foreign = Convert.ToInt64(Scalar(c, t, "SELECT COUNT_BIG(*) FROM sys.tables WHERE is_ms_shipped = 0"));
            if (foreign > 0)
                throw new InvalidOperationException($"Die Datenbank {c.Database} ist nicht leer ({foreign} Tabellen), enthält aber kein Release-Master-Schema. Bitte eine leere Datenbank angeben.");
            foreach (var batch in Batches()) Exec(c, t, batch);
            Exec(c, t, "INSERT INTO meta([key], value) VALUES(N'" + Db.SchemaVersionKey + "', N'" + Db.SchemaVersion + "')");
            Exec(c, t, "INSERT INTO meta([key], value) VALUES(N'audit_legacy_max_id', N'0')");
        }
        else
        {
            var version = long.TryParse(Scalar(c, t, "SELECT value FROM meta WHERE [key] = N'" + Db.SchemaVersionKey + "'") as string, out var v) ? v : 0;
            if (version > Db.SchemaVersion)
                throw new InvalidOperationException($"Die Datenbank hat Schema {version}, diese Version von Release Master kennt nur bis {Db.SchemaVersion}. Bitte zuerst aktualisieren.");
            if (version < 14)
                throw new InvalidOperationException($"Die Datenbank hat Schema {version}; für SQL Server gibt es keinen Schritt von dort zu {Db.SchemaVersion}.");
            if (version < 15) MigrateV15(c, t);
            if (version < 16) MigrateV16(c, t);
            if (version < 17) MigrateV17(c, t);
            if (version < 18) MigrateV18(c, t);
            if (version < 19) MigrateV19(c, t);
            if (version < Db.SchemaVersion)
                Exec(c, t, "UPDATE meta SET value = N'" + Db.SchemaVersion + "' WHERE [key] = N'" + Db.SchemaVersionKey + "'");
            EnsureTicketTool(c, t);
            // Wer das Passwort gesetzt hat (wie bei SQLite ausserhalb der Schemaversion).
            if (Scalar(c, t, "SELECT COL_LENGTH(N'dbo.users', N'password_by')") is null or DBNull)
                Exec(c, t, "ALTER TABLE [users] ADD [password_by] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_password_by] DEFAULT (N'')");
            // Index der Fassungen je Release, wie bei SQLite ausserhalb der Schemaversion; bestehende Datenbanken bekommen ihn nach.
            if (Scalar(c, t, "SELECT 1 FROM sys.indexes WHERE name = N'seals_release' AND object_id = OBJECT_ID(N'dbo.seals')") is null or DBNull)
                Exec(c, t, "CREATE INDEX [seals_release] ON [seals]([release_id])");
        }
        t.Commit();
    }

    /// <summary>Schema 15 (wie SQLite): Mailadresse je Benutzer und Anträge «Passwort vergessen».</summary>
    private static void MigrateV15(DbConnection c, DbTransaction t)
    {
        if (Scalar(c, t, "SELECT COL_LENGTH(N'dbo.users', N'email')") is null or DBNull)
            Exec(c, t, "ALTER TABLE [users] ADD [email] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_users_email] DEFAULT (N'')");
        if (Scalar(c, t, "SELECT OBJECT_ID(N'dbo.password_resets', N'U')") is not (null or DBNull)) return;
        // Derselbe Block wie im Skript für neue Datenbanken, damit beide Wege dasselbe Schema ergeben.
        foreach (var batch in Batches().Where(b => b.Contains("[password_resets]", StringComparison.Ordinal))) Exec(c, t, batch);
    }

    /// <summary>Spalte «tool» der Tickets (aus welchem Ticket-System), wie bei SQLite ausserhalb der Schemaversion.
    /// Wird bei jedem Start geprüft und nur ergänzt, wenn sie fehlt.</summary>
    private static void EnsureTicketTool(DbConnection c, DbTransaction t)
    {
        foreach (var table in new[] { "heat_changes", "heat_incidents", "heat_problems" })
            if (Scalar(c, t, $"SELECT COL_LENGTH(N'dbo.{table}', N'tool')") is null or DBNull)
                Exec(c, t, $"ALTER TABLE [{table}] ADD [tool] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_{table}_tool] DEFAULT (N'')");
    }

    /// <summary>Schema 16 (wie SQLite): Dokumente als Testnachweis je Eintrag.</summary>
    private static void MigrateV16(DbConnection c, DbTransaction t)
    {
        if (Scalar(c, t, "SELECT OBJECT_ID(N'dbo.entry_files', N'U')") is not (null or DBNull)) return;
        foreach (var batch in Batches().Where(b => b.Contains("[entry_files]", StringComparison.Ordinal))) Exec(c, t, batch);
    }

    /// <summary>Schema 17 (wie SQLite): Herkunft der Version je Applikation, Übernahme der Versionen je Release.</summary>
    private static void MigrateV17(DbConnection c, DbTransaction t)
    {
        const string Text = "NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC";
        foreach (var (table, col, type, def) in new[] {
            ("applications", "version_from", Text, "N''"), ("applications", "version_at", Text, "N''"), ("applications", "version_release_id", "BIGINT", "0"),
            ("releases", "versions_at", Text, "N''"), ("releases", "versions_by", Text, "N''") })
            if (Scalar(c, t, $"SELECT COL_LENGTH(N'dbo.{table}', N'{col}')") is null or DBNull)
                Exec(c, t, $"ALTER TABLE [{table}] ADD [{col}] {type} NOT NULL CONSTRAINT [df_{table}_{col}] DEFAULT ({def})");
    }

    /// <summary>Schema 18 (wie SQLite): neue Version je verknüpfter Applikation, Versionsverlauf.</summary>
    private static void MigrateV18(DbConnection c, DbTransaction t)
    {
        if (Scalar(c, t, "SELECT COL_LENGTH(N'dbo.release_apps', N'new_version')") is null or DBNull)
            Exec(c, t, "ALTER TABLE [release_apps] ADD [new_version] NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC NOT NULL CONSTRAINT [df_release_apps_new_version] DEFAULT (N'')");
        if (Scalar(c, t, "SELECT OBJECT_ID(N'dbo.app_versions', N'U')") is not (null or DBNull)) return;
        foreach (var batch in Batches().Where(b => b.Contains("CREATE TABLE [app_versions]", StringComparison.Ordinal))) Exec(c, t, batch);
    }

    /// <summary>Schema 19 (wie SQLite): Zwei-Faktor-Anmeldung je Benutzer.</summary>
    private static void MigrateV19(DbConnection c, DbTransaction t)
    {
        const string Text = "NVARCHAR(MAX) COLLATE Latin1_General_100_CI_AS_SC";
        foreach (var (col, type, def) in new[] { ("totp_secret", Text, "N''"), ("totp_pending", Text, "N''"), ("totp_last", "BIGINT", "0"), ("totp_recovery", Text, "N''") })
            if (Scalar(c, t, $"SELECT COL_LENGTH(N'dbo.users', N'{col}')") is null or DBNull)
                Exec(c, t, $"ALTER TABLE [users] ADD [{col}] {type} NOT NULL CONSTRAINT [df_users_{col}] DEFAULT ({def})");
    }

    /// <summary>Die Blöcke des Skripts (durch Zeilen mit GO getrennt).</summary>
    public static IEnumerable<string> Batches()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ReleaseMaster.Data.SqlServerSchema.sql")
            ?? throw new InvalidOperationException("SqlServerSchema.sql fehlt im Programm.");
        using var reader = new StreamReader(s);
        var current = new System.Text.StringBuilder();
        while (reader.ReadLine() is { } line)
        {
            if (line.Trim().Equals("GO", StringComparison.OrdinalIgnoreCase))
            {
                if (current.ToString().Trim().Length > 0) yield return current.ToString();
                current.Clear();
            }
            else current.AppendLine(line);
        }
        if (current.ToString().Trim().Length > 0) yield return current.ToString();
    }

    private static void Exec(DbConnection c, DbTransaction t, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(DbConnection c, DbTransaction t, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
