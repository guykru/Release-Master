using System.Security.Cryptography;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Setup;

/// <summary>
/// <c>ReleaseMaster notfall-admin &lt;Anmeldename&gt; [--anmeldung-aus-datei]</c>: Notfallzugang von der Kommandozeile des Servers.
/// In der App brauchen Änderungen an Administratoren eine zweite Person. Fällt diese aus (Passwort vergessen, Austritt,
/// ausgesperrt nach einem Wechsel der Anmeldeart), hilft nur noch, wer ohnehin Zugriff auf den Server und die Daten hat.
/// Jeder Aufruf steht im Audit-Trail.
/// </summary>
public static class AdminCommand
{
    public const string AuditUser = "Kommandozeile";

    public static int Run(string[] args, string dataDir, TextWriter output)
    {
        var login = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))?.Trim() ?? "";
        var resetAuth = args.Contains("--anmeldung-aus-datei");
        if (login.Length is 0 or > Limits.Name || args.Skip(1).Any(a => a.StartsWith("--", StringComparison.Ordinal) && a != "--anmeldung-aus-datei"))
        {
            output.WriteLine("Aufruf: ReleaseMaster notfall-admin <Anmeldename> [--anmeldung-aus-datei]");
            output.WriteLine("  Macht die Person zur aktiven Administratorin. Bei eigenen Benutzern wird ein neues Passwort gesetzt und angezeigt.");
            output.WriteLine("  --anmeldung-aus-datei  verwirft in der App geänderte Angaben zur Anmeldung; es gilt wieder config.json.");
            return 2;
        }
        var settings = Data.DbConfig.Load(dataDir);
        if (settings.Kind == Data.DbKind.Sqlite && !File.Exists(settings.SqliteFile)) { output.WriteLine($"Keine Datenbank in {dataDir}."); return 1; }
        var db = new Db(settings, pooling: false);
        db.Init();
        if (resetAuth)
            db.Write(tx =>
            {
                tx.Exec("DELETE FROM settings WHERE key LIKE 'Auth:%'");
                tx.Audit(AuditUser, "Notfallzugang", "Angaben zur Anmeldung aus der App verworfen, es gilt config.json");
                return 0;
            });
        // Läuft der Demo-Modus, prüft die Anmeldung die Kopie der Konten in der Demo: Der Notfallzugang griffe nicht.
        // Darum endet die Demo hier mit (wirksam mit dem Neustart des Dienstes).
        var demoEnded = db.Write(tx =>
        {
            if (tx.Exec("DELETE FROM meta WHERE key IN ($a,$b)", DemoMode.ActiveKey, DemoMode.ByKey) == 0) return false;
            tx.Audit(AuditUser, "Demo-Modus beendet", $"Durch den Notfallzugang. Ausgeführt am Server von {Environment.UserName}");
            return true;
        });
        // Wie der Dienst selbst: auch Umgebungsvariablen zählen (im Container steht die Anmeldeart in Auth__Mode). Sonst
        // bekäme ein Firmenkonto ein Passwort, mit dem sich niemand anmelden kann.
        var cfg = new ConfigurationBuilder().AddEnvironmentVariables();
        AppConfig.AddTo(cfg, AppConfig.PathIn(dataDir));
        var local = AuthSetup.Mode(cfg.Build(), db) == AuthModes.Local;
        var password = local ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(15)) : "";
        db.Write(tx =>
        {
            var existing = tx.Read($"SELECT {User.Columns} FROM users WHERE login=$a", User.Read, login).FirstOrDefault();
            var roles = Roles.Join(Roles.Parse((existing?.Roles ?? "") + "," + Roles.Admin));
            long id;
            if (existing is null) id = tx.Insert("INSERT INTO users(login, display, roles) VALUES($a,$a,$b)", login, roles);
            else
            {
                id = existing.Id;
                tx.Exec("UPDATE users SET roles=$a, active=1, pending_change='', pending_change_by='', pending_hash='' WHERE id=$b", roles, id);
            }
            // Mit neuem Passwort auch ohne Zwei-Faktor: Wer den Notfallzugang braucht, hat das Telefon oft nicht mehr.
            if (local) { tx.Exec("UPDATE users SET password_hash=$a, password_by='' WHERE id=$b", Passwords.Hash(password), id); Totp.Clear(tx, id); }
            Users.EndSessions(tx, id);
            Users.EndFeeds(tx, id);
            tx.Audit(AuditUser, "Notfallzugang", $"{login} ist aktiv und Administrator" + (local ? ", neues Passwort gesetzt, Zwei-Faktor aus" : "")
                + $". Ausgeführt am Server von {Environment.UserName}");
            return 0;
        });
        output.WriteLine($"{login} ist jetzt aktiv und Administrator. Der Vorgang steht im Audit-Trail.");
        if (demoEnded) output.WriteLine("Der Demo-Modus war eingeschaltet und ist beendet. Bitte den Dienst neu starten, damit die Anmeldung wieder mit den echten Konten arbeitet.");
        if (local) output.WriteLine($"Neues Passwort (bitte nach der Anmeldung ändern): {password}");
        if (resetAuth) output.WriteLine("Die Anmeldung richtet sich wieder nach config.json. Bitte den Dienst neu starten.");
        return 0;
    }
}
