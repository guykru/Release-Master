using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using ReleaseMaster.Data;

namespace ReleaseMaster;

/// <summary>
/// Die Datenbank: lokal eine SQLite-Datei oder ein Microsoft SQL Server (auch auf einer anderen Maschine).
/// Ein Schreibzugriff zur Zeit, das genügt für diese Grösse; bei SQL Server gilt das auch über mehrere Prozesse
/// (Sperre <c>sp_getapplock</c> in jeder Änderung).
/// </summary>
public sealed class Db
{
    public const int SchemaVersion = 19;
    private const string LegacyAuditKey = "audit_legacy_max_id";
    /// <summary>Schemaversion bei SQL Server (dort gibt es kein PRAGMA user_version).</summary>
    internal const string SchemaVersionKey = "schema_version";
    private const string WriteLockName = "ReleaseMaster.Write";

    private readonly string _cs;
    private readonly object _lock = new();
    private readonly SqlDialect _dialect;

    public Db(string path, bool pooling = true) : this(DbSettings.Sqlite(path), pooling) { }

    public Db(DbSettings settings, bool pooling = true)
    {
        Settings = settings;
        Path = settings.SqliteFile;
        if (settings.Kind == DbKind.SqlServer)
        {
            settings.Validate();
            _dialect = new SqlServerDialect();
            _cs = settings.SqlServerConnectionString(pooling);
        }
        else
        {
            _dialect = SqlDialect.Sqlite;
            _cs = new SqliteConnectionStringBuilder { DataSource = settings.SqliteFile, ForeignKeys = true, Pooling = pooling }.ToString();
        }
    }

    /// <summary>Angaben, mit denen diese Datenbank geöffnet wurde.</summary>
    public DbSettings Settings { get; }

    /// <summary>Die Demo-Datenbank mit erfundenen Beispieldaten (siehe <see cref="DemoMode"/>). Aus ihr geht nichts nach aussen.</summary>
    public bool IsDemo { get; init; }

    /// <summary>Hinweis aus der Einrichtung, z. B. wenn Lesen ohne Warten nicht eingeschaltet werden konnte.</summary>
    public string? Warning { get; private set; }

    /// <summary>Welche Datenbank dahinter steht.</summary>
    public DbKind Kind => _dialect.Kind;
    public SqlDialect Dialect => _dialect;
    // Lesen darf nebeneinander und neben einer Änderung laufen (WAL). Nur das Ersetzen der ganzen Datenbank schliesst alle aus.
    private readonly ReaderWriterLockSlim _whole = new(LockRecursionPolicy.SupportsRecursion);

    /// <summary>
    /// Schaltet auf das Write-Ahead-Log um: Lesende warten nicht mehr auf eine laufende Änderung und umgekehrt.
    /// Die Einstellung steht in der Datei und gilt für alle Verbindungen.
    /// </summary>
    public void UseWal()
    {
        if (Kind == DbKind.SqlServer) { UseSnapshotReads(); return; }
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;";
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// SQL Server: Lesende sehen den letzten bestätigten Stand und warten nicht auf eine laufende Änderung
    /// (READ_COMMITTED_SNAPSHOT), wie bei SQLite mit WAL. Braucht das Recht, die Datenbank zu ändern (db_owner);
    /// fehlt es, läuft alles weiter, nur warten Lesende kurz.
    /// </summary>
    private void UseSnapshotReads()
    {
        using var c = Open();
        using var check = Command(c, "SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()", []);
        if (Convert.ToInt64(DbRow.Normalize(check.ExecuteScalar() ?? 0L)) == 1) return;
        try
        {
            using var alter = Command(c, "ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE", []);
            alter.CommandTimeout = 30;
            alter.ExecuteNonQuery();
        }
        catch (SqlException e)
        {
            Warning = "READ_COMMITTED_SNAPSHOT ist aus und konnte nicht eingeschaltet werden: " + e.Message;
        }
    }

    /// <summary>Pfad der SQLite-Datei; leer bei SQL Server.</summary>
    public string Path { get; }

    private DbConnection Open()
    {
        DbConnection c = Kind == DbKind.SqlServer ? new SqlConnection(_cs) : new SqliteConnection(_cs);
        c.Open();
        // SQLite kennt Gross/klein von Haus aus nur für A bis Z: «Müller AG» und «MÜLLER AG» wären verschiedene Kunden,
        // auf SQL Server derselbe. Mit eigenen Funktionen vergleicht lower(x)=lower(y) in beiden Datenbanken gleich.
        if (c is SqliteConnection lite)
        {
            lite.CreateFunction("lower", (string? s) => s?.ToLowerInvariant(), isDeterministic: true);
            lite.CreateFunction("upper", (string? s) => s?.ToUpperInvariant(), isDeterministic: true);
        }
        return c;
    }

    /// <summary>Offene Verbindung für Kopier- und Prüfwerkzeuge (Sicherung, Umzug). Wer sie öffnet, schliesst sie.</summary>
    internal DbConnection OpenConnection() => Open();

    /// <summary>Legt das Schema an oder hebt eine ältere Datenbank auf den aktuellen Stand.</summary>
    public void Init()
    {
        if (Kind == DbKind.SqlServer) { SqlServerSchema.Init(this); return; }
        InitSqlite();
    }

    private void InitSqlite() => Write(tx =>
    {
        var version = (long)tx.Scalar("PRAGMA user_version")!;
        // Wie bei SQL Server: Eine ältere App darf nicht auf einer neueren Datenbank laufen. Sie kennt neue Spalten nicht
        // (z. B. die Zwei-Faktor-Anmeldung ab Schema 19) und würde sie still übergehen.
        if (version > SchemaVersion)
            throw new InvalidOperationException($"Die Datenbank hat Schema {version}, diese Version von Release Master kennt nur bis {SchemaVersion}. Bitte zuerst aktualisieren.");
        if (version < SchemaVersion)
        {
            if (version < 1) CreateV1(tx);
            if (version < 2) MigrateV2(tx);
            if (version < 3) MigrateV3(tx);
            if (version < 4) MigrateV4(tx);
            if (version < 5) MigrateV5(tx);
            if (version < 6) MigrateV6(tx);
            if (version < 7) MigrateV7(tx);
            if (version < 8) MigrateV8(tx);
            if (version < 9) MigrateV9(tx);
            if (version < 10) MigrateV10(tx);
            if (version < 11) MigrateV11(tx);
            if (version < 12) MigrateV12(tx);
            if (version < 13) MigrateV13(tx);
            if (version < 14) MigrateV14(tx);
            if (version < 15) MigrateV15(tx);
            if (version < 16) MigrateV16(tx);
            if (version < 17) MigrateV17(tx);
            if (version < 18) MigrateV18(tx);
            if (version < 19) MigrateV19(tx);
            tx.Exec($"PRAGMA user_version = {SchemaVersion}");
        }
        // Fassungen je Release: Cockpit, «Mein Tag», Verteilen und Archiv fragen danach; jede Zeile trägt die ganze Fassung.
        tx.Exec("CREATE INDEX IF NOT EXISTS seals_release ON seals(release_id)");
        // Wer das Passwort gesetzt hat, wenn nicht die Person selbst (leer: selbst gewählt). Ausserhalb der Schemaversion.
        if (Convert.ToInt64(tx.Scalar("SELECT COUNT(*) FROM pragma_table_info('users') WHERE name='password_by'")) == 0)
            tx.Exec("ALTER TABLE users ADD COLUMN password_by TEXT NOT NULL DEFAULT ''");
        // Protokoll der Sicherungen: unabhängig von der Schemaversion, damit es nicht mit anderen Schemaänderungen kollidiert.
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS backup_runs(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, file TEXT NOT NULL, size INTEGER NOT NULL,
              ok INTEGER NOT NULL, message TEXT NOT NULL);
            """);
        // Verlauf der Updates, ebenfalls ausserhalb der Schemaversion.
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS update_runs(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, from_version TEXT NOT NULL, to_version TEXT NOT NULL,
              user TEXT NOT NULL, ok INTEGER NOT NULL, message TEXT NOT NULL);
            """);
        // Eigene KI-Schlüssel der Benutzer, verschlüsselt und an die Benutzer-ID gebunden. Ausserhalb der Schemaversion.
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS assistant_keys(
              user_id INTEGER PRIMARY KEY REFERENCES users(id), provider TEXT NOT NULL, value TEXT NOT NULL, updated_at TEXT NOT NULL);
            """);
        // Tipps des Assistenten: was eine Person eingestellt oder ausgeblendet hat. Ausserhalb der Schemaversion.
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS assistant_tip_prefs(
              user_id INTEGER NOT NULL REFERENCES users(id), key TEXT NOT NULL, value TEXT NOT NULL, PRIMARY KEY(user_id, key));
            """);
        // Heat-Anbindung: gelesene Changes und Verlauf der Abgleiche, ebenfalls ausserhalb der Schemaversion.
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS heat_changes(
              number TEXT PRIMARY KEY, status TEXT NOT NULL, subject TEXT NOT NULL, source TEXT NOT NULL, fetched_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS heat_runs(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, source TEXT NOT NULL, ok INTEGER NOT NULL,
              count INTEGER NOT NULL, message TEXT NOT NULL);
            """);
        // Weitere Spalten aus einem Heat-Export (JSON-Objekt Spalte → Wert). Nachträglich ergänzt, darum hier statt im CREATE.
        if (Convert.ToInt64(tx.Scalar("SELECT COUNT(*) FROM pragma_table_info('heat_changes') WHERE name='extra'")) == 0)
            tx.Exec("ALTER TABLE heat_changes ADD COLUMN extra TEXT NOT NULL DEFAULT '{}'");
        // Heat-Incidents aus einem Export: nur zum Ansehen und Anhängen an Releases, nicht für das Gate.
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS heat_incidents(
              number TEXT PRIMARY KEY, status TEXT NOT NULL, subject TEXT NOT NULL, fetched_at TEXT NOT NULL, extra TEXT NOT NULL DEFAULT '{}');
            """);
        // Heat-Problems aus einem Export: wie Incidents nur zum Ansehen und Anhängen, nicht für das Gate.
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS heat_problems(
              number TEXT PRIMARY KEY, status TEXT NOT NULL, subject TEXT NOT NULL, fetched_at TEXT NOT NULL, extra TEXT NOT NULL DEFAULT '{}');
            """);
        // Kurzname pro Ticket (was und warum), bestätigt von einer Person. Der Betreff aus dem Ticket-System bleibt unverändert daneben.
        // «tool»: aus welchem Ticket-System das Ticket stammt (z. B. «servicenow»); leer bei älteren Daten, das heisst Ivanti (Heat).
        foreach (var table in new[] { "heat_changes", "heat_incidents", "heat_problems" })
            foreach (var col in new[] { "short_title", "short_by", "short_at", "tool" })
                if (Convert.ToInt64(tx.Scalar($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{col}'")) == 0)
                    tx.Exec($"ALTER TABLE {table} ADD COLUMN {col} TEXT NOT NULL DEFAULT ''");
        return 0;
    });

    private static void CreateV1(Tx tx)
    {

        tx.Exec("""
            CREATE TABLE IF NOT EXISTS releases(
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, customer TEXT NOT NULL,
              version TEXT NOT NULL, status TEXT NOT NULL, planned TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS entries(
              id INTEGER PRIMARY KEY AUTOINCREMENT, release_id INTEGER NOT NULL REFERENCES releases(id),
              category TEXT NOT NULL, title TEXT NOT NULL, description TEXT NOT NULL,
              impact TEXT NOT NULL, reference TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS audit(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, user TEXT NOT NULL,
              action TEXT NOT NULL, detail TEXT NOT NULL, hash TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS entries_release ON entries(release_id);
            -- Der Audit-Trail wird nur ergänzt. Wer die Datei direkt bearbeitet, kann diese Sperren entfernen;
            -- das zeigt dann die Prüfung der Kette (VerifyAudit).
            CREATE TRIGGER IF NOT EXISTS audit_no_update BEFORE UPDATE ON audit
              BEGIN SELECT RAISE(ABORT, 'Audit-Einträge sind unveränderlich'); END;
            CREATE TRIGGER IF NOT EXISTS audit_no_delete BEFORE DELETE ON audit
              BEGIN SELECT RAISE(ABORT, 'Audit-Einträge sind unveränderlich'); END;
            """);
        // Einträge aus der Zeit vor Schema 1 tragen noch den Prüfwert im alten Format.
        tx.Exec($"INSERT OR IGNORE INTO meta(key, value) SELECT '{LegacyAuditKey}', COALESCE(MAX(id), 0) FROM audit");
    }

    /// <summary>Schema 2: Benutzer, Board, Risiko, Kommentare, Siegel und Einstellungen.</summary>
    private static void MigrateV2(Tx tx)
    {
        tx.Exec("""
            ALTER TABLE entries ADD COLUMN status TEXT NOT NULL DEFAULT 'Entwurf';
            ALTER TABLE entries ADD COLUMN owner TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN test_evidence TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN rollback TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN impact_level TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN downtime TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN text_business TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN text_tech TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN rev INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE entries ADD COLUMN locked_by TEXT NOT NULL DEFAULT '';
            ALTER TABLE entries ADD COLUMN locked_until TEXT NOT NULL DEFAULT '';
            CREATE TABLE users(
              id INTEGER PRIMARY KEY AUTOINCREMENT, login TEXT NOT NULL UNIQUE COLLATE NOCASE, display TEXT NOT NULL,
              roles TEXT NOT NULL, pending_roles TEXT NOT NULL DEFAULT '', pending_by TEXT NOT NULL DEFAULT '',
              password_hash TEXT NOT NULL DEFAULT '', active INTEGER NOT NULL DEFAULT 1, last_seen TEXT NOT NULL DEFAULT '');
            CREATE TABLE comments(
              id INTEGER PRIMARY KEY AUTOINCREMENT, entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
              user TEXT NOT NULL, ts TEXT NOT NULL, text TEXT NOT NULL);
            CREATE INDEX comments_entry ON comments(entry_id);
            CREATE TABLE authors(release_id INTEGER NOT NULL, entry_id INTEGER NOT NULL, user TEXT NOT NULL COLLATE NOCASE,
              PRIMARY KEY(release_id, entry_id, user));
            CREATE TABLE seals(
              id INTEGER PRIMARY KEY AUTOINCREMENT, release_id INTEGER NOT NULL REFERENCES releases(id),
              version TEXT NOT NULL, ts TEXT NOT NULL, approved_by TEXT NOT NULL, content TEXT NOT NULL,
              hash TEXT NOT NULL, prev_hash TEXT NOT NULL);
            CREATE TRIGGER seals_no_update BEFORE UPDATE ON seals
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Fassungen sind unveränderlich'); END;
            CREATE TRIGGER seals_no_delete BEFORE DELETE ON seals
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Fassungen sind unveränderlich'); END;
            CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);
    }

    /// <summary>Schema 3: Management-Text, Go/No-Go, Kalender, Verteilung, Prüfer-Links und Verlauf für die Zeitreise.</summary>
    private static void MigrateV3(Tx tx)
    {
        tx.Exec("""
            ALTER TABLE entries ADD COLUMN text_mgmt TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN nogo_reason TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN archived_at TEXT NOT NULL DEFAULT '';
            CREATE TABLE freeze_windows(
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, start_date TEXT NOT NULL, end_date TEXT NOT NULL);
            CREATE TABLE calendar_events(
              id INTEGER PRIMARY KEY AUTOINCREMENT, date TEXT NOT NULL, title TEXT NOT NULL);
            CREATE TABLE recipients(
              id INTEGER PRIMARY KEY AUTOINCREMENT, release_id INTEGER NOT NULL REFERENCES releases(id),
              name TEXT NOT NULL, email TEXT NOT NULL, audience TEXT NOT NULL, token_hash TEXT NOT NULL DEFAULT '',
              sent_at TEXT NOT NULL DEFAULT '', opened_at TEXT NOT NULL DEFAULT '', ack_at TEXT NOT NULL DEFAULT '',
              question TEXT NOT NULL DEFAULT '', question_at TEXT NOT NULL DEFAULT '', seal_id INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX recipients_release ON recipients(release_id);
            CREATE INDEX recipients_token ON recipients(token_hash);
            CREATE TABLE auditor_links(
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, token_hash TEXT NOT NULL UNIQUE, expires TEXT NOT NULL,
              created_by TEXT NOT NULL, created_at TEXT NOT NULL, revoked_at TEXT NOT NULL DEFAULT '', customer TEXT NOT NULL DEFAULT '');
            CREATE TABLE entry_history(
              id INTEGER PRIMARY KEY AUTOINCREMENT, entry_id INTEGER NOT NULL, release_id INTEGER NOT NULL, ts TEXT NOT NULL,
              user TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0, content TEXT NOT NULL);
            CREATE INDEX entry_history_release ON entry_history(release_id, ts);
            """);
    }

    /// <summary>Schema 4: Applikationsliste, Verknüpfung zu Releases und Vorlagen für den Import.</summary>
    private static void MigrateV4(Tx tx)
    {
        tx.Exec("""
            CREATE TABLE applications(
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL COLLATE NOCASE, customer TEXT NOT NULL DEFAULT '' COLLATE NOCASE,
              version TEXT NOT NULL DEFAULT '', owner TEXT NOT NULL DEFAULT '', criticality TEXT NOT NULL DEFAULT '',
              status TEXT NOT NULL DEFAULT 'Aktiv', vendor TEXT NOT NULL DEFAULT '', data_class TEXT NOT NULL DEFAULT '',
              operating_hours TEXT NOT NULL DEFAULT '', description TEXT NOT NULL DEFAULT '', extra TEXT NOT NULL DEFAULT '{}',
              origin TEXT NOT NULL DEFAULT '', updated_at TEXT NOT NULL DEFAULT '', updated_by TEXT NOT NULL DEFAULT '',
              UNIQUE(name, customer));
            CREATE TABLE release_apps(
              release_id INTEGER NOT NULL REFERENCES releases(id), app_id INTEGER NOT NULL REFERENCES applications(id) ON DELETE CASCADE,
              PRIMARY KEY(release_id, app_id));
            CREATE INDEX release_apps_app ON release_apps(app_id);
            CREATE TABLE import_templates(
              signature TEXT PRIMARY KEY, name TEXT NOT NULL, mapping TEXT NOT NULL, updated_at TEXT NOT NULL);
            """);
    }

    /// <summary>Schema 5: eigene Listen aus importierten Tabellen, mit allen Spalten.</summary>
    private static void MigrateV5(Tx tx)
    {
        tx.Exec("""
            CREATE TABLE lists(
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE COLLATE NOCASE, kind TEXT NOT NULL,
              columns TEXT NOT NULL, key_column TEXT NOT NULL DEFAULT '', origin TEXT NOT NULL DEFAULT '',
              updated_at TEXT NOT NULL DEFAULT '', updated_by TEXT NOT NULL DEFAULT '');
            CREATE TABLE list_rows(
              id INTEGER PRIMARY KEY AUTOINCREMENT, list_id INTEGER NOT NULL REFERENCES lists(id) ON DELETE CASCADE,
              position INTEGER NOT NULL, cells TEXT NOT NULL, origin TEXT NOT NULL DEFAULT '');
            CREATE INDEX list_rows_list ON list_rows(list_id, position);
            """);
    }

    /// <summary>
    /// Schema 6: Sitzungen lassen sich beenden (Stempel je Benutzer), heikle Änderungen an Administratoren warten auf eine
    /// zweite Person, und Empfängerlinks laufen ab (Zeitpunkt der Ausstellung).
    /// </summary>
    private static void MigrateV6(Tx tx)
    {
        tx.Exec("""
            ALTER TABLE users ADD COLUMN session_stamp TEXT NOT NULL DEFAULT '';
            ALTER TABLE users ADD COLUMN pending_change TEXT NOT NULL DEFAULT '';
            ALTER TABLE users ADD COLUMN pending_change_by TEXT NOT NULL DEFAULT '';
            ALTER TABLE users ADD COLUMN pending_hash TEXT NOT NULL DEFAULT '';
            ALTER TABLE recipients ADD COLUMN token_at TEXT NOT NULL DEFAULT '';
            """);
        // Bestehende Links gelten ab dem Versand, ersatzweise ab jetzt.
        tx.Exec("UPDATE recipients SET token_at = CASE WHEN sent_at <> '' THEN sent_at ELSE $a END WHERE token_hash <> ''", AppClock.UtcNow.ToString("o"));
    }

    /// <summary>
    /// Schema 7: Nachbetrachtung nach dem Go-Live (Ergebnis, Probleme, Lehre), Wartungsfenster und automatische
    /// Vorankündigung an die Empfänger.
    /// </summary>
    private static void MigrateV7(Tx tx)
    {
        tx.Exec("""
            ALTER TABLE releases ADD COLUMN review_result TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN review_issues TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN review_lesson TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN review_by TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN review_at TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN window_from TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN window_to TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN announce TEXT NOT NULL DEFAULT '';
            CREATE TABLE announcements(
              id INTEGER PRIMARY KEY AUTOINCREMENT, release_id INTEGER NOT NULL REFERENCES releases(id),
              kind TEXT NOT NULL, planned TEXT NOT NULL, lead INTEGER NOT NULL, ts TEXT NOT NULL, sent INTEGER NOT NULL);
            CREATE INDEX announcements_release ON announcements(release_id);
            """);
    }

    /// <summary>Schema 8: Go-Live-Tag mit Ablaufplan, Point of no Return, Rollback-Entscheid und Hypercare.</summary>
    private static void MigrateV8(Tx tx)
    {
        tx.Exec("""
            ALTER TABLE releases ADD COLUMN live_state TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN live_started_at TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN live_ended_at TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN rollback_reason TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN hypercare_until TEXT NOT NULL DEFAULT '';
            ALTER TABLE releases ADD COLUMN hypercare_contact TEXT NOT NULL DEFAULT '';
            CREATE TABLE golive_steps(
              id INTEGER PRIMARY KEY AUTOINCREMENT, release_id INTEGER NOT NULL REFERENCES releases(id),
              position INTEGER NOT NULL, time TEXT NOT NULL, title TEXT NOT NULL, who TEXT NOT NULL,
              ponr INTEGER NOT NULL DEFAULT 0, done_at TEXT NOT NULL DEFAULT '', done_by TEXT NOT NULL DEFAULT '');
            CREATE INDEX golive_steps_release ON golive_steps(release_id, position);
            """);
    }

    /// <summary>Schema 9: Applikationen, die bei ihrem Kunden in jedes neue Release gehören («Immer dabei»).</summary>
    private static void MigrateV9(Tx tx) =>
        tx.Exec("ALTER TABLE applications ADD COLUMN recurring INTEGER NOT NULL DEFAULT 0");

    /// <summary>Schema 10: Eintrag bewusst ohne CAB-Freigabe im Release (Begründung, wer, wann).</summary>
    private static void MigrateV10(Tx tx)
    {
        // Nur ergänzen, was fehlt: so übersteht die Migration auch eine teilweise angehobene Datei.
        foreach (var col in new[] { "cab_exception", "cab_exception_by", "cab_exception_at" })
            if (Convert.ToInt64(tx.Scalar($"SELECT COUNT(*) FROM pragma_table_info('entries') WHERE name='{col}'")) == 0)
                tx.Exec($"ALTER TABLE entries ADD COLUMN {col} TEXT NOT NULL DEFAULT ''");
    }

    /// <summary>Schema 11: Eintrag «speziell zu testen» mit Testhinweis.</summary>
    private static void MigrateV11(Tx tx)
    {
        if (Convert.ToInt64(tx.Scalar("SELECT COUNT(*) FROM pragma_table_info('entries') WHERE name='special_test'")) == 0)
            tx.Exec("ALTER TABLE entries ADD COLUMN special_test INTEGER NOT NULL DEFAULT 0");
        if (Convert.ToInt64(tx.Scalar("SELECT COUNT(*) FROM pragma_table_info('entries') WHERE name='test_hint'")) == 0)
            tx.Exec("ALTER TABLE entries ADD COLUMN test_hint TEXT NOT NULL DEFAULT ''");
    }

    /// <summary>
    /// Schema 12: Kundenkartei, Release-Rhythmus, Autopilot und Soll/Ist-Abgleich.
    /// Der Kunde bleibt in allen Tabellen als Text gespeichert (alte Daten bleiben gültig); die Kartei hält pro Name die
    /// Angaben dazu. Alle bisher verwendeten Kundennamen werden als Karteikarte übernommen.
    /// </summary>
    private static void MigrateV12(Tx tx)
    {
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS customers(
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE COLLATE NOCASE, short_name TEXT NOT NULL DEFAULT '',
              heat_names TEXT NOT NULL DEFAULT '', notes TEXT NOT NULL DEFAULT '', logo TEXT NOT NULL DEFAULT '',
              rhythm_nth INTEGER NOT NULL DEFAULT 0, rhythm_weekday INTEGER NOT NULL DEFAULT 0, rhythm_lead INTEGER NOT NULL DEFAULT 21,
              announce TEXT NOT NULL DEFAULT '', updated_at TEXT NOT NULL DEFAULT '', updated_by TEXT NOT NULL DEFAULT '');
            CREATE TABLE IF NOT EXISTS customer_contacts(
              id INTEGER PRIMARY KEY AUTOINCREMENT, customer_id INTEGER NOT NULL REFERENCES customers(id) ON DELETE CASCADE,
              name TEXT NOT NULL, email TEXT NOT NULL, audience TEXT NOT NULL, role TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS customer_contacts_customer ON customer_contacts(customer_id);
            CREATE TABLE IF NOT EXISTS inventory_snapshots(
              id INTEGER PRIMARY KEY AUTOINCREMENT, customer TEXT NOT NULL COLLATE NOCASE, computer TEXT NOT NULL, taken_at TEXT NOT NULL,
              read_at TEXT NOT NULL, file TEXT NOT NULL, sha256 TEXT NOT NULL, content TEXT NOT NULL, read_by TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS inventory_snapshots_customer ON inventory_snapshots(customer, read_at);
            CREATE TABLE IF NOT EXISTS release_checks(
              id INTEGER PRIMARY KEY AUTOINCREMENT, release_id INTEGER NOT NULL REFERENCES releases(id), ts TEXT NOT NULL,
              user TEXT NOT NULL, content TEXT NOT NULL, hash TEXT NOT NULL, prev_hash TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS release_checks_release ON release_checks(release_id);
            CREATE TRIGGER IF NOT EXISTS release_checks_no_update BEFORE UPDATE ON release_checks
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Soll/Ist-Nachweise sind unveränderlich'); END;
            CREATE TRIGGER IF NOT EXISTS release_checks_no_delete BEFORE DELETE ON release_checks
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Soll/Ist-Nachweise sind unveränderlich'); END;
            -- Logo, wie es beim Versiegeln galt: das PDF einer versiegelten Fassung bleibt so gleich.
            CREATE TABLE IF NOT EXISTS seal_logos(seal_id INTEGER PRIMARY KEY REFERENCES seals(id), logo TEXT NOT NULL);
            CREATE TRIGGER IF NOT EXISTS seal_logos_no_update BEFORE UPDATE ON seal_logos
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Fassungen sind unveränderlich'); END;
            CREATE TRIGGER IF NOT EXISTS seal_logos_no_delete BEFORE DELETE ON seal_logos
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Fassungen sind unveränderlich'); END;
            """);
        void Col(string table, string col, string def)
        {
            if (Convert.ToInt64(tx.Scalar($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{col}'")) == 0)
                tx.Exec($"ALTER TABLE {table} ADD COLUMN {col} {def}");
        }
        Col("freeze_windows", "customer", "TEXT NOT NULL DEFAULT ''");
        Col("releases", "autopilot", "TEXT NOT NULL DEFAULT ''");
        Col("entries", "origin", "TEXT NOT NULL DEFAULT ''");
        Col("entries", "confirmed_by", "TEXT NOT NULL DEFAULT ''");
        Col("entries", "confirmed_at", "TEXT NOT NULL DEFAULT ''");
        // Alle bisherigen Kundennamen werden Karteikarten. Schreibweise: die zuerst verwendete.
        tx.Exec("""
            INSERT OR IGNORE INTO customers(name)
            SELECT trim(customer) FROM (
              SELECT customer, id AS o, 1 AS t FROM releases UNION ALL
              SELECT customer, id, 2 FROM applications UNION ALL
              SELECT customer, id, 3 FROM auditor_links)
            WHERE trim(customer)<>'' ORDER BY t, o
            """);
    }

    /// <summary>
    /// Schema 13: gleiche Applikation bei mehreren Kunden. Jede Zeile der Applikationsliste bleibt die Zuordnung zu einem Kunden und
    /// bekommt eine Sperre (bis, Grund). Pro Applikationsname gibt es eine Zielversion; Entscheide je Kunde (eingeplant, verschoben,
    /// ausgelassen) stehen in app_rollouts. Bestehende Daten bleiben unverändert.
    /// </summary>
    private static void MigrateV13(Tx tx)
    {
        foreach (var col in new[] { "hold_until", "hold_reason" })
            if (Convert.ToInt64(tx.Scalar($"SELECT COUNT(*) FROM pragma_table_info('applications') WHERE name='{col}'")) == 0)
                tx.Exec($"ALTER TABLE applications ADD COLUMN {col} TEXT NOT NULL DEFAULT ''");
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS app_targets(
              name TEXT PRIMARY KEY COLLATE NOCASE, version TEXT NOT NULL, source TEXT NOT NULL DEFAULT '',
              set_at TEXT NOT NULL, set_by TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS app_rollouts(
              app_id INTEGER NOT NULL REFERENCES applications(id) ON DELETE CASCADE, version TEXT NOT NULL COLLATE NOCASE,
              state TEXT NOT NULL, release_id INTEGER NOT NULL DEFAULT 0, reason TEXT NOT NULL DEFAULT '',
              decided_by TEXT NOT NULL DEFAULT '', decided_at TEXT NOT NULL DEFAULT '', PRIMARY KEY(app_id, version));
            CREATE INDEX IF NOT EXISTS app_rollouts_release ON app_rollouts(release_id);
            """);
    }

    /// <summary>
    /// Schema 14: Administrierende dürfen archivierte Releases im Vier-Augen-Prinzip löschen. Eine versiegelte Fassung
    /// verschwindet nur, wenn vorher ihr Platzhalter (seal_tombstones) mit Prüfwert und Vorgänger-Prüfwert geschrieben wurde:
    /// So bleibt die Kette der Fassungen lückenlos prüfbar, und der Platzhalter selbst ist unveränderlich.
    /// </summary>
    private static void MigrateV14(Tx tx)
    {
        foreach (var col in new[] { "delete_requested_by", "delete_requested_at", "delete_reason" })
            if (Convert.ToInt64(tx.Scalar($"SELECT COUNT(*) FROM pragma_table_info('releases') WHERE name='{col}'")) == 0)
                tx.Exec($"ALTER TABLE releases ADD COLUMN {col} TEXT NOT NULL DEFAULT ''");
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS seal_tombstones(
              seal_id INTEGER PRIMARY KEY, release_id INTEGER NOT NULL, release_name TEXT NOT NULL, customer TEXT NOT NULL,
              version TEXT NOT NULL, ts TEXT NOT NULL, approved_by TEXT NOT NULL, hash TEXT NOT NULL, prev_hash TEXT NOT NULL,
              deleted_at TEXT NOT NULL, requested_by TEXT NOT NULL, deleted_by TEXT NOT NULL, reason TEXT NOT NULL);
            CREATE TRIGGER IF NOT EXISTS seal_tombstones_no_update BEFORE UPDATE ON seal_tombstones
              BEGIN SELECT RAISE(ABORT, 'Platzhalter gelöschter Fassungen sind unveränderlich'); END;
            CREATE TRIGGER IF NOT EXISTS seal_tombstones_no_delete BEFORE DELETE ON seal_tombstones
              BEGIN SELECT RAISE(ABORT, 'Platzhalter gelöschter Fassungen sind unveränderlich'); END;
            DROP TRIGGER IF EXISTS seals_no_delete;
            CREATE TRIGGER seals_no_delete BEFORE DELETE ON seals
              WHEN NOT EXISTS (SELECT 1 FROM seal_tombstones t WHERE t.seal_id=OLD.id AND t.hash=OLD.hash AND t.prev_hash=OLD.prev_hash)
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Fassungen sind unveränderlich'); END;
            DROP TRIGGER IF EXISTS seal_logos_no_delete;
            CREATE TRIGGER seal_logos_no_delete BEFORE DELETE ON seal_logos
              WHEN NOT EXISTS (SELECT 1 FROM seal_tombstones t WHERE t.seal_id=OLD.seal_id)
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Fassungen sind unveränderlich'); END;
            DROP TRIGGER IF EXISTS release_checks_no_delete;
            CREATE TRIGGER release_checks_no_delete BEFORE DELETE ON release_checks
              WHEN NOT EXISTS (SELECT 1 FROM seal_tombstones t WHERE t.release_id=OLD.release_id)
              BEGIN SELECT RAISE(ABORT, 'Versiegelte Soll/Ist-Nachweise sind unveränderlich'); END;
            """);
    }

    /// <summary>
    /// Schema 15: «Passwort vergessen» für eigene Benutzer. Eine Mailadresse je Benutzer (für den Link per Mail, freiwillig)
    /// und die Anträge mit Einmal-Code. Gespeichert wird nur der Prüfwert des Codes, nie der Code selbst.
    /// </summary>
    private static void MigrateV15(Tx tx)
    {
        if (Convert.ToInt64(tx.Scalar("SELECT COUNT(*) FROM pragma_table_info('users') WHERE name='email'")) == 0)
            tx.Exec("ALTER TABLE users ADD COLUMN email TEXT NOT NULL DEFAULT ''");
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS password_resets(
              id INTEGER PRIMARY KEY AUTOINCREMENT, user_id INTEGER NOT NULL REFERENCES users(id), kind TEXT NOT NULL,
              state TEXT NOT NULL, created_at TEXT NOT NULL, origin TEXT NOT NULL DEFAULT '', code_hash TEXT NOT NULL DEFAULT '',
              code_by TEXT NOT NULL DEFAULT '', code_at TEXT NOT NULL DEFAULT '', confirmed_by TEXT NOT NULL DEFAULT '',
              expires_at TEXT NOT NULL DEFAULT '', tries INTEGER NOT NULL DEFAULT 0, closed_at TEXT NOT NULL DEFAULT '',
              closed_by TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS password_resets_user ON password_resets(user_id);
            """);
    }

    /// <summary>
    /// Schema 16: Dokumente als Testnachweis je Eintrag. Der Inhalt liegt in der Datenbank, damit Sicherung,
    /// Wiederherstellung, Umzug und SQL Server ihn ohne eigenen Ordner mitnehmen. Prüfsumme, Person und Zeit stehen daneben.
    /// </summary>
    private static void MigrateV16(Tx tx)
    {
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS entry_files(
              id INTEGER PRIMARY KEY AUTOINCREMENT, entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
              release_id INTEGER NOT NULL, name TEXT NOT NULL, kind TEXT NOT NULL, content_type TEXT NOT NULL, size INTEGER NOT NULL,
              sha256 TEXT NOT NULL, uploaded_by TEXT NOT NULL, uploaded_at TEXT NOT NULL, content BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS entry_files_entry ON entry_files(entry_id);
            """);
    }

    /// <summary>
    /// Schema 17: Woher die Version einer Applikation stammt (Release, Inventar, Import, von Hand), seit wann und aus welchem
    /// Release. Je Release, ob und von wem die Versionen nach der Nachbetrachtung in die Applikationsliste übernommen wurden.
    /// </summary>
    private static void MigrateV17(Tx tx)
    {
        foreach (var (table, col, type) in new[] {
            ("applications", "version_from", "TEXT NOT NULL DEFAULT ''"), ("applications", "version_at", "TEXT NOT NULL DEFAULT ''"),
            ("applications", "version_release_id", "INTEGER NOT NULL DEFAULT 0"),
            ("releases", "versions_at", "TEXT NOT NULL DEFAULT ''"), ("releases", "versions_by", "TEXT NOT NULL DEFAULT ''") })
            if (Convert.ToInt64(tx.Scalar($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{col}'")) == 0)
                tx.Exec($"ALTER TABLE {table} ADD COLUMN {col} {type}");
    }

    /// <summary>
    /// Schema 18: Neue Version je verknüpfter Applikation, schon beim Hinzufügen zum Release festgehalten (mitversiegelt),
    /// und ein Versionsverlauf je Applikation. Der Verlauf merkt sich die vorherige Herkunft, damit ein Rollback sie zurückholt.
    /// </summary>
    /// <summary>
    /// Schema 19: Zwei-Faktor-Anmeldung für eigene Benutzer. Schlüssel verschlüsselt (Data Protection), ein Schlüssel in
    /// Einrichtung, der zuletzt verwendete Zeitschritt und die Prüfwerte der Wiederherstellungscodes (kommagetrennt).
    /// </summary>
    private static void MigrateV19(Tx tx)
    {
        foreach (var (col, type) in new[] { ("totp_secret", "TEXT NOT NULL DEFAULT ''"), ("totp_pending", "TEXT NOT NULL DEFAULT ''"),
                     ("totp_last", "INTEGER NOT NULL DEFAULT 0"), ("totp_recovery", "TEXT NOT NULL DEFAULT ''") })
            if (Convert.ToInt64(tx.Scalar($"SELECT COUNT(*) FROM pragma_table_info('users') WHERE name='{col}'")) == 0)
                tx.Exec($"ALTER TABLE users ADD COLUMN {col} {type}");
    }

    private static void MigrateV18(Tx tx)
    {
        if (Convert.ToInt64(tx.Scalar("SELECT COUNT(*) FROM pragma_table_info('release_apps') WHERE name='new_version'")) == 0)
            tx.Exec("ALTER TABLE release_apps ADD COLUMN new_version TEXT NOT NULL DEFAULT ''");
        tx.Exec("""
            CREATE TABLE IF NOT EXISTS app_versions(
              id INTEGER PRIMARY KEY AUTOINCREMENT, app_id INTEGER NOT NULL REFERENCES applications(id) ON DELETE CASCADE,
              release_id INTEGER NOT NULL DEFAULT 0, from_version TEXT NOT NULL, to_version TEXT NOT NULL, source TEXT NOT NULL,
              changed_at TEXT NOT NULL, changed_by TEXT NOT NULL, prev_from TEXT NOT NULL DEFAULT '', prev_at TEXT NOT NULL DEFAULT '',
              prev_release_id INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS app_versions_app ON app_versions(app_id);
            CREATE INDEX IF NOT EXISTS app_versions_release ON app_versions(release_id);
            """);
    }

    private DbCommand Command(DbConnection c, string sql, object[] args, DbTransaction? t = null)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = _dialect.Translate(sql);
        for (var i = 0; i < args.Length; i++)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = _dialect.ParamPrefix + (char)('a' + i);
            p.Value = args[i] ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return cmd;
    }

    public List<T> Query<T>(string sql, Func<DbDataReader, T> map, params object[] args)
    {
        _whole.EnterReadLock();
        try
        {
            using var c = Open();
            using var cmd = Command(c, sql, args);
            using var r = Reader(cmd);
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
        finally { _whole.ExitReadLock(); }
    }

    /// <summary>
    /// Führt Änderungen als eine Einheit aus. Die fachliche Änderung und ihr Audit-Eintrag gehören in
    /// denselben Aufruf, damit nie das eine ohne das andere gespeichert wird.
    /// </summary>
    public T Write<T>(Func<Tx, T> work)
    {
        lock (_lock)
        {
            _whole.EnterReadLock();
            try
            {
                using var c = Open();
                using var t = c.BeginTransaction();
                if (Kind == DbKind.SqlServer) TakeWriteLock(c, t);
                var tx = new Tx(this, c, t);
                var result = work(tx);
                if (tx.Aborted) t.Rollback(); else t.Commit();
                return result;
            }
            finally { _whole.ExitReadLock(); }
        }
    }

    private DbDataReader Reader(DbCommand cmd)
    {
        var r = cmd.ExecuteReader();
        return Kind == DbKind.SqlServer ? new DbRow(r) : r;
    }

    /// <summary>Eine Änderung zur Zeit, auch wenn mehrere Prozesse dieselbe Datenbank nutzen. Gilt bis zum Ende der Transaktion.</summary>
    internal void TakeWriteLock(DbConnection c, DbTransaction t)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @n, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 60000; SELECT @r;";
        var p = cmd.CreateParameter();
        p.ParameterName = "@n";
        p.Value = WriteLockName;
        cmd.Parameters.Add(p);
        if (Convert.ToInt32(cmd.ExecuteScalar()) < 0)
            throw new TimeoutException("Die Datenbank ist seit einer Minute durch eine andere Änderung gesperrt.");
    }

    /// <summary>
    /// Konsistenter Schnappschuss der ganzen Datenbank in eine neue SQLite-Datei (auch während andere lesen).
    /// Bei SQL Server werden alle Tabellen in eine neue Datei kopiert: so bleibt das Sicherungsformat für beide gleich.
    /// </summary>
    public void SnapshotTo(string target)
    {
        if (Kind == DbKind.SqlServer) { lock (_lock) DbCopy.ToSqliteFile(this, target); return; }
        lock (_lock)
        {
            using var c = Open();
            using var cmd = Command(c, "VACUUM INTO $a", [target]);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Ersetzt den ganzen Inhalt durch den einer geprüften Kopie. Über die Backup-API von SQLite, damit Hash-Ketten
    /// und Trigger genau so übernommen werden, wie sie in der Kopie stehen.
    /// </summary>
    public void ReplaceFrom(string source)
    {
        if (Kind == DbKind.SqlServer)
        {
            lock (_lock)
            {
                _whole.EnterWriteLock();
                try { DbCopy.FromSqliteFile(source, this); }
                finally { _whole.ExitWriteLock(); }
            }
            return;
        }
        lock (_lock)
        {
            _whole.EnterWriteLock();
            try
            {
                using var src = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                src.Open();
                using var dst = (SqliteConnection)Open();
                src.BackupDatabase(dst);
            }
            finally { _whole.ExitWriteLock(); }
        }
    }

    /// <summary>Prüfwert eines Audit-Eintrags. Jedes Feld geht mit seiner Länge ein, damit Feldgrenzen eindeutig sind.</summary>
    public static string AuditHash(string prev, string ts, string user, string action, string detail)
    {
        var sb = new StringBuilder();
        foreach (var f in (string[])[prev, ts, user, action, detail])
            sb.Append(Encoding.UTF8.GetByteCount(f)).Append(':').Append(f);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string LegacyAuditHash(string prev, string ts, string user, string action, string detail) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{prev}|{ts}|{user}|{action}|{detail}")));

    /// <summary>
    /// Rechnet die ganze Kette nach. Erkennt geänderte und aus der Mitte entfernte Einträge. Nicht erkennbar
    /// ist, wenn jemand die letzten Einträge abschneidet oder die ganze Kette neu berechnet; dagegen hilft nur
    /// ein Nachweis ausserhalb dieser Datenbank.
    /// </summary>
    public AuditCheck VerifyAudit()
    {
        // Nur lesen: wie Query ohne die Schreibsperre. Sonst wartet während der ganzen Prüfung jede Änderung,
        // und die Prüfung dauert mit jedem Audit-Eintrag länger. Die eine Abfrage sieht einen festen Stand
        // (WAL bzw. Snapshot), eine halbe Kette gibt es nicht: Jeder Eintrag entsteht in einer Transaktion.
        _whole.EnterReadLock();
        try
        {
            using var c = Open();
            using var meta = Command(c, $"SELECT value FROM meta WHERE key='{LegacyAuditKey}'", []);
            var legacyMax = long.Parse(meta.ExecuteScalar() as string ?? "0");

            using var cmd = Command(c, "SELECT id, ts, user, action, detail, hash FROM audit ORDER BY id", []);
            using var r = Reader(cmd);
            var prev = "";
            var count = 0;
            while (r.Read())
            {
                var id = r.GetInt64(0);
                var hash = r.GetString(5);
                var expected = id <= legacyMax
                    ? LegacyAuditHash(prev, r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4))
                    : AuditHash(prev, r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4));
                if (hash != expected) return new AuditCheck(false, count, id);
                prev = hash;
                count++;
            }
            return new AuditCheck(true, count, null);
        }
        finally { _whole.ExitReadLock(); }
    }

    /// <summary>Eine laufende Änderung. Wird nur von <see cref="Write{T}"/> erzeugt.</summary>
    public sealed class Tx
    {
        private readonly Db _db;
        private readonly DbConnection _c;
        private readonly DbTransaction _t;

        internal Tx(Db db, DbConnection c, DbTransaction t) => (_db, _c, _t) = (db, c, t);

        /// <summary>Welche Datenbank dahinter steht.</summary>
        public DbKind Kind => _db.Kind;

        internal bool Aborted { get; private set; }

        /// <summary>Verwirft alles, was in diesem Aufruf schon geschrieben wurde, und gibt <paramref name="result"/> zurück
        /// (Fehlerantwort nach den ersten Änderungen: nichts davon darf gespeichert bleiben).</summary>
        public T Abort<T>(T result) { Aborted = true; return result; }

        private DbCommand Command(string sql, object[] args) => _db.Command(_c, sql, args, _t);

        public int Exec(string sql, params object[] args)
        {
            using var cmd = Command(sql, args);
            return cmd.ExecuteNonQuery();
        }

        public object? Scalar(string sql, params object[] args)
        {
            using var cmd = Command(sql, args);
            return cmd.ExecuteScalar() is { } v ? DbRow.Normalize(v) : null;
        }

        public List<T> Read<T>(string sql, Func<DbDataReader, T> map, params object[] args)
        {
            using var cmd = Command(sql, args);
            using var r = _db.Reader(cmd);
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }

        public long Insert(string sql, params object[] args) =>
            Convert.ToInt64(Scalar(_db._dialect.InsertReturningId(sql), args));

        /// <summary>Fügt ein oder ändert, je nachdem ob es <paramref name="keys"/> schon gibt. Werte in der Reihenfolge von <paramref name="columns"/>.</summary>
        public int Upsert(string table, string[] keys, string[] columns, params object[] values) =>
            Exec(_db._dialect.Upsert(table, keys, columns), values);

        /// <summary>Fügt ein, ausser es gibt <paramref name="keys"/> schon. Gibt die Zahl eingefügter Zeilen zurück.</summary>
        public int InsertIgnore(string table, string[] keys, string[] columns, params object[] values) =>
            Math.Max(0, Exec(_db._dialect.InsertIgnore(table, keys, columns), values));

        /// <summary>Setzt eine Einstellung (Tabelle settings).</summary>
        public int SetSetting(string key, string value) => Upsert("settings", ["key"], ["key", "value"], key, value);

        /// <summary>Setzt einen internen Wert (Tabelle meta).</summary>
        public int SetMeta(string key, string value) => Upsert("meta", ["key"], ["key", "value"], key, value);

        /// <summary>Hängt einen Audit-Eintrag an. Jeder Eintrag enthält den Prüfwert des vorherigen.</summary>
        public void Audit(string user, string action, string detail)
        {
            var prev = Scalar("SELECT hash FROM audit ORDER BY id DESC LIMIT 1") as string ?? "";
            var ts = AppClock.UtcNow.ToString("o");
            Exec("INSERT INTO audit(ts, user, action, detail, hash) VALUES($a,$b,$c,$d,$e)",
                ts, user, action, detail, AuditHash(prev, ts, user, action, detail));
        }
    }
}

/// <summary>Ergebnis der Kettenprüfung. <c>BrokenAt</c> ist der erste Eintrag, dessen Prüfwert nicht stimmt.</summary>
public record AuditCheck(bool Ok, int Count, long? BrokenAt);
