namespace ReleaseMaster.Backup;

/// <summary>
/// <c>ReleaseMaster backup &lt;Datei&gt;</c> und <c>ReleaseMaster restore &lt;Datei&gt;</c> für Umzug und Skripte.
/// Passwort aus <c>--password-file</c>, der Umgebungsvariable RM_BACKUP_PASSWORD oder (nur restore) der Eingabe.
/// </summary>
public static class BackupCommand
{
    public const string PasswordVariable = "RM_BACKUP_PASSWORD";

    public static int Run(string[] args, string dataDir, TextReader input, TextWriter output)
    {
        if (args.Length < 2 || args[0] is not ("backup" or "restore"))
        {
            output.WriteLine("Aufruf: ReleaseMaster backup <Datei> [--password-file <Datei> | --no-password]");
            output.WriteLine("        ReleaseMaster restore <Datei> [--password-file <Datei>] [--yes]");
            return 2;
        }
        var file = Path.GetFullPath(args[1]);
        var options = args[2..];
        try
        {
            var password = Password(options);
            DataDir.EnsureProtected(dataDir);
            var db = new Db(Path.Combine(dataDir, "releasemaster.db"), pooling: false);
            db.Init();
            if (args[0] == "backup")
            {
                if (password is null && !options.Contains("--no-password"))
                    throw new BackupException($"Bitte ein Passwort angeben (--password-file oder {PasswordVariable}) oder ausdrücklich --no-password.");
                var tmp = file + ".tmp";
                try { using (var f = Backups.CreatePrivate(tmp)) Backups.Create(db, dataDir, f, password); File.Move(tmp, file, overwrite: true); }
                catch { Backups.TryDelete(tmp); throw; }
                db.Write(tx => { tx.Audit(Environment.UserName, "Sicherung erstellt", $"{file} über die Kommandozeile, {(password is null ? "unverschlüsselt" : "verschlüsselt")}"); return 0; });
                output.WriteLine($"Sicherung geschrieben: {file}");
                return 0;
            }

            if (!File.Exists(file)) throw new BackupException($"Die Datei {file} gibt es nicht.");
            BackupPreview p;
            using (var f = File.OpenRead(file))
            {
                if (password is null && BackupFile.IsEncrypted(f))
                {
                    output.Write("Passwort der Sicherung: ");
                    password = ReadSecret(input, output);
                }
                p = Backups.Check(f, password, Backups.WorkDir(dataDir));
            }
            output.WriteLine($"Sicherung vom {p.CreatedUtc.ToLocalTime():dd.MM.yyyy HH:mm} von {p.Machine}, Version {p.AppVersion}: " +
                $"{p.Releases} Releases, {p.Users} Benutzer, Audit-Trail lückenlos ({p.AuditEntries} Einträge).");
            if (!options.Contains("--yes"))
            {
                output.Write("Der jetzige Stand wird ersetzt. Zur Bestätigung WIEDERHERSTELLEN eintippen: ");
                if (input.ReadLine()?.Trim() != "WIEDERHERSTELLEN")
                {
                    Backups.TryDelete(p.DbPath);
                    output.WriteLine("Abgebrochen, nichts verändert.");
                    return 1;
                }
            }
            var safety = Backups.Restore(db, dataDir, p, Environment.UserName);
            output.WriteLine($"Wiederhergestellt. Vorheriger Stand gesichert in {safety}.");
            output.WriteLine("Bitte den Dienst «ReleaseMaster» neu starten, damit Anmeldeart und Einstellungen sicher übernommen werden.");
            return 0;
        }
        catch (Exception e) when (e is BackupException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine("Fehler: " + e.Message);
            return 1;
        }
    }

    /// <summary>Am Bildschirm ohne Anzeige der Zeichen, sonst (umgeleitete Eingabe, Tests) zeilenweise.</summary>
    private static string? ReadSecret(TextReader input, TextWriter output)
    {
        if (input != Console.In || Console.IsInputRedirected) return input.ReadLine();
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else sb.Append(k.KeyChar);
        }
        output.WriteLine();
        return sb.ToString();
    }

    private static string? Password(string[] options)
    {
        var i = Array.IndexOf(options, "--password-file");
        if (i >= 0)
        {
            if (i + 1 >= options.Length) throw new BackupException("Nach --password-file fehlt der Dateiname.");
            return File.ReadLines(options[i + 1]).FirstOrDefault()?.TrimEnd('\r', '\n') is { Length: > 0 } pw ? pw
                : throw new BackupException("Die Passwortdatei ist leer.");
        }
        return Environment.GetEnvironmentVariable(PasswordVariable) is { Length: > 0 } env ? env : null;
    }
}
