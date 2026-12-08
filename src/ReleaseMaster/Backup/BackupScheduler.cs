using System.Globalization;
using Microsoft.AspNetCore.DataProtection;

namespace ReleaseMaster.Backup;

/// <summary>Einstellungen der automatischen Sicherung. <c>Password</c> ist hier im Klartext, gespeichert wird es geschützt.</summary>
public sealed record BackupSettings(bool Enabled, string Folder, TimeOnly Time, int Keep, bool Encrypt, string? Password)
{
    public static readonly BackupSettings Defaults = new(false, "", new TimeOnly(2, 0), 30, true, null);
    public const string Purpose = "ReleaseMaster.Backup.Password";

    /// <summary>Liest aus der Tabelle settings. Ein Passwort, das dieser Rechner nicht entschlüsseln kann (z. B. nach
    /// einem Umzug), gilt als nicht gesetzt.</summary>
    public static BackupSettings Load(Db db, IDataProtectionProvider dp)
    {
        var v = db.Query("SELECT key, value FROM settings WHERE key LIKE 'Backup:%'", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);
        string? password = null;
        if (v.TryGetValue("Backup:Password", out var protectedPw) && protectedPw.Length > 0)
        {
            try { password = dp.CreateProtector(Purpose).Unprotect(protectedPw); }
            catch (System.Security.Cryptography.CryptographicException) { password = null; }
        }
        return new BackupSettings(
            v.GetValueOrDefault("Backup:Enabled") == "true",
            v.GetValueOrDefault("Backup:Folder") ?? "",
            TimeOnly.TryParseExact(v.GetValueOrDefault("Backup:Time"), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : Defaults.Time,
            int.TryParse(v.GetValueOrDefault("Backup:Keep"), out var k) ? k : Defaults.Keep,
            v.GetValueOrDefault("Backup:Encrypt") != "false",
            password);
    }
}

public sealed record BackupRun(DateTime Ts, string File, long Size, bool Ok, string Message);

/// <summary>Sichert einmal täglich ab der eingestellten Uhrzeit in einen Ordner. Nach einem Fehler stündlich neu.</summary>
public sealed class BackupScheduler(Db db, IDataProtectionProvider dp, IConfiguration cfg, ILogger<BackupScheduler> log) : BackgroundService
{
    public const string Prefix = "ReleaseMaster_";
    /// <summary>Mit dem Servernamen, damit zwei Server im selben Ordner sich nicht überschreiben oder wegräumen.</summary>
    public static string MachinePrefix => Prefix + Environment.MachineName + "_";
    private const string LastOkKey = "backup_last_ok", LastAttemptKey = "backup_last_attempt";

    public static bool Due(BackupSettings s, DateTime now, DateTime? lastOk, DateTime? lastAttempt) =>
        s.Enabled && s.Folder.Length > 0
        && TimeOnly.FromDateTime(now) >= s.Time
        && (lastOk is null || lastOk.Value.Date < now.Date)
        && (lastAttempt is null || now - lastAttempt.Value >= TimeSpan.FromHours(1));

    /// <summary>Schreibt eine Sicherung, prüft sie, räumt alte Stände auf und protokolliert das Ergebnis.</summary>
    public static BackupRun RunNow(Db db, string dataDir, BackupSettings s, DateTime now, string user = "System")
    {
        // Zeitplan und Knopf «Jetzt sichern» in derselben Minute dürfen sich nicht gegenseitig die Datei wegnehmen.
        lock (RunLock) return Run(db, dataDir, s, now, user);
    }

    private static readonly object RunLock = new();

    private static BackupRun Run(Db db, string dataDir, BackupSettings s, DateTime now, string user)
    {
        var file = Path.Combine(s.Folder, $"{MachinePrefix}{now:yyyy-MM-dd_HHmm}.rmbackup");
        var tmp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        BackupRun run;
        try
        {
            if (s.Encrypt && string.IsNullOrEmpty(s.Password))
                throw new BackupException("Für die verschlüsselte Sicherung ist kein Passwort hinterlegt. Bitte unter Einstellungen neu eingeben.");
            using (var f = Backups.CreatePrivate(tmp)) Backups.Create(db, dataDir, f, s.Encrypt ? s.Password : null);
            using (var f = File.OpenRead(tmp))
            {
                var p = Backups.Check(f, s.Encrypt ? s.Password : null, Backups.WorkDir(dataDir));
                Backups.TryDelete(p.DbPath);
            }
            if (File.Exists(file)) file = Path.Combine(s.Folder, $"{MachinePrefix}{now:yyyy-MM-dd_HHmmss}.rmbackup");
            File.Move(tmp, file, overwrite: false);
            var message = s.Encrypt ? "Erfolgreich, geprüft, verschlüsselt" : "Erfolgreich, geprüft, unverschlüsselt";
            try { Backups.Prune(s.Folder, MachinePrefix, Math.Clamp(s.Keep, 1, 365)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { message += $". Alte Stände konnten nicht gelöscht werden: {e.Message}"; }
            run = new BackupRun(now, file, new FileInfo(file).Length, true, message);
        }
        catch (Exception e) when (e is BackupException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            Backups.TryDelete(tmp);
            run = new BackupRun(now, file, 0, false, e is BackupException ? e.Message
                : e is Microsoft.Data.Sqlite.SqliteException ? $"Datenbank konnte nicht gesichert werden: {e.Message}" : $"Ordner nicht beschreibbar: {e.Message}");
        }
        db.Write(tx =>
        {
            tx.Exec("INSERT INTO backup_runs(ts, file, size, ok, message) VALUES($a,$b,$c,$d,$e)", now.ToString("o"), run.File, run.Size, run.Ok ? 1 : 0, run.Message);
            tx.Exec("DELETE FROM backup_runs WHERE id NOT IN (SELECT id FROM backup_runs ORDER BY id DESC LIMIT 100)");
            tx.Exec("INSERT INTO meta(key, value) VALUES($a,$b) ON CONFLICT(key) DO UPDATE SET value=excluded.value", LastAttemptKey, now.ToString("o"));
            if (run.Ok) tx.Exec("INSERT INTO meta(key, value) VALUES($a,$b) ON CONFLICT(key) DO UPDATE SET value=excluded.value", LastOkKey, now.ToString("o"));
            tx.Audit(user, run.Ok ? "Sicherung erstellt" : "Sicherung fehlgeschlagen", run.Ok ? $"{run.File} ({run.Message})" : run.Message);
            return 0;
        });
        return run;
    }

    /// <summary>Schreibt und löscht eine Testdatei. Gibt null zurück, wenn das geht, sonst den Grund.</summary>
    public static string? TestFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "Kein Ordner angegeben.";
        try
        {
            if (!Directory.Exists(folder)) return $"Der Ordner {folder} existiert nicht oder ist nicht erreichbar.";
            var probe = Path.Combine(folder, ".releasemaster-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "test");
            File.Delete(probe);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Der Dienst kann nicht in {folder} schreiben: {e.Message}" + RightsHint(folder);
        }
    }

    /// <summary>Wem das Schreibrecht fehlt: lokal dem Dienstkonto, auf einer Freigabe dem Computerkonto des Servers.</summary>
    public static string RightsHint(string folder) =>
        !OperatingSystem.IsWindows() ? ""
        : folder.StartsWith(@"\\", StringComparison.Ordinal)
            ? $" Auf der Freigabe braucht das Computerkonto {Environment.MachineName}$ Schreibrecht."
            : $" Bitte dem Konto «{ReleaseMaster.Setup.ServiceAccount.AccountName}» das Recht «Ändern» auf den Ordner geben.";

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var dataDir = cfg["DataDir"] ?? DataDir.Default;
        Backups.Sweep(dataDir);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                var s = BackupSettings.Load(db, dp);
                var now = DateTime.Now;
                if (!Due(s, now, Meta(LastOkKey), Meta(LastAttemptKey))) continue;
                var run = RunNow(db, dataDir, s, now);
                if (run.Ok) log.LogInformation("Sicherung erstellt: {File}", run.File);
                else log.LogError("Automatische Sicherung fehlgeschlagen: {Message}", run.Message);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Automatische Sicherung fehlgeschlagen");
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    private DateTime? Meta(string key) =>
        db.Query("SELECT value FROM meta WHERE key=$a", r => r.GetString(0), key).FirstOrDefault() is { } v
        && DateTime.TryParse(v, null, DateTimeStyles.RoundtripKind, out var d) ? d : null;
}
