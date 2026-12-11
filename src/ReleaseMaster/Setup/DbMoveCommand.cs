using ReleaseMaster.Backup;
using ReleaseMaster.Data;

namespace ReleaseMaster.Setup;

/// <summary>
/// <c>ReleaseMaster db-umzug [--yes]</c> übernimmt die lokale Datenbank (SQLite im Datenordner) auf den SQL Server, der
/// in config.json eingetragen ist. Ablauf: Dienst anhalten, <c>configure --db SqlServer …</c>, dieser Befehl, Dienst starten.
/// Die lokale Datei bleibt unverändert liegen (Rückweg: <c>configure --db Sqlite</c>).
/// Geprüft wird wie bei einer Sicherung (Aufbau, Audit-Kette, Siegelkette), danach auf dem SQL Server noch einmal.
/// </summary>
public static class DbMoveCommand
{
    public static int Run(string[] args, string dataDir, TextReader input, TextWriter output)
    {
        var yes = args.Contains("--yes");
        if (args.Any(a => a != "--yes")) { output.WriteLine("Aufruf: ReleaseMaster db-umzug [--yes]"); return 2; }
        try
        {
            var target = DbConfig.Load(dataDir);
            if (target.Kind != DbKind.SqlServer)
            {
                output.WriteLine("In config.json ist kein SQL Server eingetragen. Zuerst: ReleaseMaster configure --db SqlServer --db-server … (Anleitung: docs/SQLSERVER.md).");
                return 2;
            }
            var file = Path.Combine(dataDir, DbSettings.SqliteFileName);
            if (!File.Exists(file)) { output.WriteLine($"Keine lokale Datenbank gefunden ({file}). Nichts umzuziehen."); return 2; }

            output.WriteLine($"Von: {file}");
            output.WriteLine($"Nach: {target.Describe()}");
            var steps = DbCheck.Run(target);
            if (steps.LastOrDefault() is { Ok: false } failed)
            {
                output.WriteLine($"SQL Server nicht nutzbar ({failed.Name}): {failed.Detail} {failed.Hint}".TrimEnd());
                return 1;
            }

            var db = new Db(target, pooling: false);
            db.Init();
            var existing = db.Query("SELECT (SELECT COUNT(*) FROM users), (SELECT COUNT(*) FROM audit), (SELECT COUNT(*) FROM releases)",
                r => (Users: r.GetInt64(0), Audit: r.GetInt64(1), Releases: r.GetInt64(2))).Single();
            if (existing.Users + existing.Audit + existing.Releases > 0)
            {
                output.WriteLine($"Die Datenbank auf dem SQL Server enthält schon Daten ({existing.Users} Benutzer, {existing.Releases} Releases, {existing.Audit} Audit-Einträge). "
                    + "Der Umzug geht nur in eine leere Datenbank. Wurde der Dienst schon gegen den SQL Server gestartet, eine neue, leere Datenbank verwenden.");
                return 1;
            }

            // Wie eine Sicherung: konsistente Kopie, dann dieselben Prüfungen wie beim Wiederherstellen.
            var work = Backups.WorkDir(dataDir);
            Directory.CreateDirectory(work);
            var package = Path.Combine(work, "umzug-" + Guid.NewGuid().ToString("N") + ".rmbackup");
            BackupPreview p;
            try
            {
                using (var f = Backups.CreatePrivate(package)) Backups.Create(new Db(file, pooling: false), dataDir, f, null);
                using var read = File.OpenRead(package);
                p = Backups.Check(read, null, work);
            }
            finally { Backups.TryDelete(package); }
            output.WriteLine($"Lokal geprüft: {p.Releases} Releases, {p.Users} Benutzer, Audit-Trail lückenlos ({p.AuditEntries} Einträge), Siegel lückenlos.");

            if (!yes)
            {
                output.Write("Daten auf den SQL Server übernehmen? Der Dienst muss angehalten sein. Zur Bestätigung UMZIEHEN eintippen: ");
                if (input.ReadLine()?.Trim() != "UMZIEHEN")
                {
                    Backups.TryDelete(p.DbPath);
                    output.WriteLine("Abgebrochen, nichts verändert.");
                    return 1;
                }
            }

            try { db.ReplaceFrom(p.DbPath); }
            finally { Backups.TryDelete(p.DbPath); }
            // Lief beim Umzug die Demo, zieht ihr Merker nicht mit um (sonst ginge sie beim nächsten Start von selbst an).
            db.Write(tx => { tx.Exec("DELETE FROM meta WHERE key IN ($a,$b)", DemoMode.ActiveKey, DemoMode.ByKey); return 0; });

            var check = db.VerifyAudit();
            var seals = Domain.EvidencePack.VerifySeals(db);
            var counts = db.Query("SELECT (SELECT COUNT(*) FROM releases), (SELECT COUNT(*) FROM users)", r => (Releases: r.GetInt64(0), Users: r.GetInt64(1))).Single();
            if (!check.Ok || check.Count != p.AuditEntries || seals.Any(s => !s.Ok) || counts.Releases != p.Releases || counts.Users != p.Users)
            {
                output.WriteLine($"Prüfung auf dem SQL Server gescheitert (Audit {(check.Ok ? "ok" : "unterbrochen bei " + check.BrokenAt)}, {check.Count} statt {p.AuditEntries} Einträge, "
                    + $"{counts.Releases}/{p.Releases} Releases, {counts.Users}/{p.Users} Benutzer, Siegel {(seals.All(s => s.Ok) ? "ok" : "unterbrochen")}). "
                    + "Die lokale Datei ist unverändert; mit «configure --db Sqlite» weiter lokal arbeiten.");
                return 1;
            }
            db.Write(tx =>
            {
                tx.Audit(Environment.UserName, "Datenbank umgezogen",
                    $"Von der lokalen Datei {file} nach {target.Describe()}: {p.Releases} Releases, {p.Users} Benutzer, {p.AuditEntries} Audit-Einträge, Ketten geprüft. Ausgeführt am Server {Environment.MachineName}.");
                return 0;
            });
            output.WriteLine("Umgezogen und auf dem SQL Server geprüft: Audit-Trail und Siegel lückenlos, Anzahl stimmt.");
            output.WriteLine($"Jetzt den Dienst starten. Die lokale Datei {DbSettings.SqliteFileName} bleibt als Rückweg liegen und wird nicht mehr verwendet.");
            return 0;
        }
        catch (Exception e) when (e is BackupException or SetupException or InvalidOperationException or System.Data.Common.DbException or IOException)
        {
            output.WriteLine("Umzug nicht möglich: " + e.Message);
            return 1;
        }
    }
}
