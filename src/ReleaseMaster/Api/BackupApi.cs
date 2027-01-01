using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Backup;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Api;

public sealed record BackupDownloadIn(string? Password);
public sealed record BackupSettingsIn(bool? Enabled, string? Folder, string? Time, int? Keep, bool? Encrypt, string? Password);
public sealed record FolderIn(string? Folder);
public sealed record RestoreIn(string? Token, string? Confirm, string? Request = null);

/// <summary>Sichern und Wiederherstellen. Nur Administratoren, bei der Ersteinrichtung auch wie /api/setup.</summary>
public static class BackupApi
{
    public const string ConfirmWord = "WIEDERHERSTELLEN";
    public const long MaxUpload = 2L * 1024 * 1024 * 1024;
    public const string PasswordHeader = "X-Backup-Password", SetupCodeHeader = "X-Setup-Code";

    /// <summary>Geprüfte, noch nicht eingespielte Sicherungen. Ein Token gilt 15 Minuten und nur einmal.</summary>
    private static readonly ConcurrentDictionary<string, (BackupPreview Preview, DateTime Until)> Pending = new();

    /// <summary>
    /// Wiederherstellen ersetzt alles, auch Benutzer, Rollen, Freigaben und den Audit-Trail. Gibt es eine zweite
    /// administrierende Person, muss sie deshalb zustimmen (wie beim Löschen archivierter Releases): Sonst könnte eine
    /// Person allein einen veränderten Stand einspielen. Der Antrag gilt <see cref="RequestHours"/> Stunden, lebt nur im
    /// Speicher dieses Servers (ein Neustart verwirft ihn samt der geprüften Kopie) und es gibt höchstens einen.
    /// Für den Notfall ohne zweite Person bleibt «ReleaseMaster restore» am Server selbst.
    /// </summary>
    private sealed record RestoreRequest(BackupPreview Preview, string By, DateTime At, DateTime Until)
    {
        /// <summary>Kennung dieses einen Antrags: Die zweite Person bestätigt genau den, den sie angesehen hat.</summary>
        public string Id { get; } = Guid.NewGuid().ToString("N");
    }
    public const int RequestHours = 12;
    private static readonly object RequestLock = new();
    // Je Datenverzeichnis, also je laufender Installation.
    private static readonly Dictionary<string, RestoreRequest> Requests = new(StringComparer.OrdinalIgnoreCase);

    private static RestoreRequest? CurrentRequest(string dataDir)
    {
        lock (RequestLock)
        {
            if (!Requests.TryGetValue(dataDir, out var r)) return null;
            if (r.Until >= AppClock.UtcNow && File.Exists(r.Preview.DbPath)) return r;
            Backups.TryDelete(r.Preview.DbPath);
            Requests.Remove(dataDir);
            return null;
        }
    }

    private static RestoreRequest? TakeRequest(string dataDir, RestoreRequest? only = null)
    {
        lock (RequestLock)
        {
            var r = CurrentRequest(dataDir);
            if (r is null || (only is not null && !ReferenceEquals(r, only))) return null;
            Requests.Remove(dataDir);
            return r;
        }
    }

    private static IResult Done(Db db, IConfiguration cfg, AuthState state, string dataDir, BackupPreview preview, string user)
    {
        try
        {
            var safety = Backups.Restore(db, dataDir, preview, user);
            // Die Zeitzone steht in der Datenbank: sofort die der Sicherung verwenden, nicht erst nach einem Neustart.
            AppClock.Use(AdminApi.Setting(db, cfg, AppClock.SettingKey));
            if (Users.Any(db)) Backups.TryDelete(Path.Combine(dataDir, "ersteinrichtung.txt"));
            var newMode = AuthSetup.Mode(new ConfigurationBuilder().AddConfiguration(cfg).AddInMemoryCollection(CarriedAuthMode(preview.SettingsJson)).Build(), db);
            return Results.Ok(new { safety = Path.GetFileName(safety), restartNeeded = !newMode.Equals(state.Mode, StringComparison.OrdinalIgnoreCase) });
        }
        catch (BackupException e) { return Http.Fail(400, e.Message); }
        finally { Backups.TryDelete(preview.DbPath); }
    }

    public static void Map(WebApplication app, string dataDir)
    {
        var state = app.Services.GetRequiredService<AuthState>();

        app.MapPost("/api/backup/download", (BackupDownloadIn input, ClaimsPrincipal u, Db db) =>
        {
            var pw = string.IsNullOrEmpty(input.Password) ? null : input.Password;
            if (pw is not null && pw.Length < BackupFile.MinPasswordLength)
                return Http.Fail(400, $"Das Passwort braucht mindestens {BackupFile.MinPasswordLength} Zeichen.");
            var tmp = Path.Combine(dataDir, "download-" + Guid.NewGuid().ToString("N") + ".rmbackup");
            try { using var f = Backups.CreatePrivate(tmp); Backups.Create(db, dataDir, f, pw); }
            catch { Backups.TryDelete(tmp); throw; }
            db.Write(tx => { tx.Audit(u.Login(), "Sicherung heruntergeladen", pw is null ? "unverschlüsselt" : "verschlüsselt"); return 0; });
            var stream = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Delete, 81920, FileOptions.DeleteOnClose);
            return Results.File(stream, "application/octet-stream", $"{BackupScheduler.MachinePrefix}{AppClock.Now:yyyy-MM-dd_HHmm}.rmbackup");
        }).RequireAuthorization(Roles.Admin);

        app.MapGet("/api/backup/settings", (Db db, IDataProtectionProvider dp) =>
        {
            var s = BackupSettings.Load(db, dp);
            var stored = db.Query("SELECT value FROM settings WHERE key='Backup:Password'", r => r.GetString(0)).FirstOrDefault() ?? "";
            var runs = db.Query("SELECT ts, file, size, ok, message FROM backup_runs ORDER BY id DESC LIMIT 30",
                r => new { ts = r.GetString(0), file = r.GetString(1), size = r.GetInt64(2), ok = r.GetInt64(3) == 1, message = r.GetString(4) });
            var safety = Directory.Exists(Backups.SafetyDir(dataDir))
                ? Directory.GetFiles(Backups.SafetyDir(dataDir), Backups.SafetyPrefix + "*.rmbackup").Select(Path.GetFileName).OrderDescending().ToArray()
                : [];
            return new
            {
                s.Enabled, s.Folder, time = s.Time.ToString("HH:mm", CultureInfo.InvariantCulture), s.Keep, s.Encrypt,
                hasPassword = s.Password is not null,
                passwordUnreadable = s.Password is null && stored.Length > 0,
                dataDir, account = Environment.UserDomainName + "\\" + Environment.UserName,
                runs, safety,
                database = new
                {
                    kind = db.Kind.ToString(),
                    describe = db.Settings.Describe(),
                    warning = db.Warning,
                    // Nach einem Umzug liegt die alte lokale Datei noch da; sie wird nicht mehr verwendet.
                    localFileLeft = db.Kind == Data.DbKind.SqlServer && File.Exists(Path.Combine(dataDir, Data.DbSettings.SqliteFileName)),
                },
            };
        }).RequireAuthorization(Roles.Admin);

        app.MapPut("/api/backup/settings", (BackupSettingsIn input, ClaimsPrincipal u, Db db, IDataProtectionProvider dp, IConfiguration cfg) =>
        {
            var current = BackupSettings.Load(db, dp);
            var folder = input.Folder?.Trim() ?? current.Folder;
            if (folder.Length > 400) return Http.Fail(400, "Der Ordnerpfad ist zu lang.");
            if (folder.Length > 0 && !Path.IsPathFullyQualified(folder)) return Http.Fail(400, "Bitte einen vollständigen Pfad angeben, z. B. D:\\Sicherung oder \\\\server\\freigabe.");
            if (SharePaths.Problem(folder, cfg, current.Folder, cfg["Backup:Folder"]) is { } share) return Http.Fail(400, share);
            var time = current.Time;
            if (input.Time is not null && !TimeOnly.TryParseExact(input.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
                return Http.Fail(400, "Die Uhrzeit bitte als HH:mm angeben, z. B. 02:00.");
            var keep = input.Keep ?? current.Keep;
            if (keep is < 1 or > 365) return Http.Fail(400, "Anzahl Stände: 1 bis 365.");
            var enabled = input.Enabled ?? current.Enabled;
            var encrypt = input.Encrypt ?? current.Encrypt;
            if (!string.IsNullOrEmpty(input.Password) && input.Password.Length < BackupFile.MinPasswordLength)
                return Http.Fail(400, $"Das Passwort braucht mindestens {BackupFile.MinPasswordLength} Zeichen.");
            if (enabled && folder.Length == 0) return Http.Fail(400, "Für die automatische Sicherung braucht es einen Zielordner.");
            if (enabled && encrypt && string.IsNullOrEmpty(input.Password) && current.Password is null)
                return Http.Fail(400, "Für verschlüsselte Sicherungen bitte ein Passwort eingeben.");
            var values = new Dictionary<string, string>
            {
                ["Backup:Enabled"] = enabled ? "true" : "false", ["Backup:Folder"] = folder,
                ["Backup:Time"] = time.ToString("HH:mm", CultureInfo.InvariantCulture), ["Backup:Keep"] = keep.ToString(CultureInfo.InvariantCulture),
                ["Backup:Encrypt"] = encrypt ? "true" : "false",
            };
            if (!string.IsNullOrEmpty(input.Password)) values["Backup:Password"] = dp.CreateProtector(BackupSettings.Purpose).Protect(input.Password);
            db.Write(tx =>
            {
                foreach (var (k, v) in values)
                    tx.SetSetting(k, v);
                tx.Audit(u.Login(), "Sicherung eingerichtet",
                    $"{(enabled ? "ein" : "aus")}, {folder}, {values["Backup:Time"]}, {keep} Stände, {(encrypt ? "verschlüsselt" : "unverschlüsselt")}"
                    + (input.Password is { Length: > 0 } ? ", Passwort geändert" : ""));
                return 0;
            });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/backup/test-folder", (FolderIn input, Db db, IDataProtectionProvider dp, IConfiguration cfg) =>
        {
            var folder = input.Folder?.Trim() ?? "";
            if (folder.Length > 0 && !Path.IsPathFullyQualified(folder)) return Http.Fail(400, "Bitte einen vollständigen Pfad angeben, z. B. D:\\Sicherung oder \\\\server\\freigabe.");
            // Schon der Test meldet den Dienst bei der Freigabe an: dieselbe Prüfung wie beim Speichern.
            if (SharePaths.Problem(folder, cfg, BackupSettings.Load(db, dp).Folder, cfg["Backup:Folder"]) is { } share) return Http.Fail(400, share);
            return BackupScheduler.TestFolder(folder) is { } error ? Http.Fail(400, error) : Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/backup/run", (ClaimsPrincipal u, Db db, IDataProtectionProvider dp) =>
        {
            var s = BackupSettings.Load(db, dp);
            if (s.Folder.Length == 0) return Http.Fail(400, "Bitte zuerst einen Zielordner speichern.");
            var run = BackupScheduler.RunNow(db, dataDir, s, AppClock.Now, u.Login());
            return run.Ok ? Results.Ok(run) : Http.Fail(500, run.Message);
        }).RequireAuthorization(Roles.Admin);

        // Prüfen: die Datei kommt als Rohdaten, das Passwort im Kopf X-Backup-Password (nie in der Adresse).
        app.MapPost("/api/backup/restore/check", async (HttpContext ctx, Db db) =>
        {
            if (Denied(ctx, db, state, dataDir) is { } denied) return denied;
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = MaxUpload;
            var work = Backups.WorkDir(dataDir);
            Directory.CreateDirectory(work);
            // Nur eine geprüfte Sicherung zur Zeit: jede enthält eine entschlüsselte Kopie der Daten.
            DropPending();
            var upload = Path.Combine(work, Guid.NewGuid().ToString("N") + ".upload");
            try
            {
                await using (var file = File.Create(upload))
                {
                    try { await ctx.Request.Body.CopyToAsync(file); }
                    catch (BadHttpRequestException) { return Http.Fail(400, "Die Datei ist grösser als 2 GB."); }
                }
                if (new FileInfo(upload).Length == 0) return Http.Fail(400, "Die Datei ist leer.");
                // Kopfzeilen tragen nur ASCII sicher; Umlaute im Passwort kommen deshalb als Base64 von UTF-8.
                var pw = ctx.Request.Headers[PasswordHeader].ToString();
                if (ctx.Request.Headers[PasswordHeader + "-B64"].ToString() is { Length: > 0 } b64)
                {
                    try { pw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
                    catch (FormatException) { return Http.Fail(400, "Das Passwort wurde nicht richtig übermittelt."); }
                }
                BackupPreview p;
                await using (var file = File.OpenRead(upload))
                    p = Backups.Check(file, pw.Length > 0 ? pw : null, work);
                var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
                Pending[token] = (p, AppClock.UtcNow.AddMinutes(15));
                var current = db.Query("SELECT COUNT(*) FROM releases", r => r.GetInt32(0)).Single();
                return Results.Ok(new
                {
                    token, createdUtc = p.CreatedUtc, p.Machine, p.AppVersion, currentVersion = Backups.AppVersion,
                    p.Releases, p.Users, p.AuditEntries, auditOk = true, currentReleases = current, ownServer = p.OwnServer, encrypted = p.Encrypted, totpUsers = p.TotpUsers,
                });
            }
            catch (BackupException e) { return Http.Fail(400, e.Message); }
            finally { Backups.TryDelete(upload); }
        }).AllowAnonymous();

        app.MapPost("/api/backup/restore", (RestoreIn input, HttpContext ctx, Db db, IConfiguration cfg) =>
        {
            if (Denied(ctx, db, state, dataDir) is { } denied) return denied;
            if (input.Confirm != ConfirmWord) return Http.Fail(400, $"Zur Bestätigung bitte {ConfirmWord} eintippen.");
            if (input.Token is null || !Pending.TryRemove(input.Token, out var pending)) return Expired();
            if (pending.Until < AppClock.UtcNow) { Backups.TryDelete(pending.Preview.DbPath); return Expired(); }
            var user = ctx.User.Login() is { Length: > 0 } login ? login : "Ersteinrichtung";
            // Angemeldet und nicht allein: Der Stand wird erst ersetzt, wenn eine zweite administrierende Person zustimmt.
            if (ctx.User.IsInRole(Roles.Admin) && ctx.User.Login() is { Length: > 0 } me && AdminApi.OtherAdminExists(db, me))
            {
                var p = pending.Preview;
                var request = new RestoreRequest(p, me, AppClock.UtcNow, AppClock.UtcNow.AddHours(RequestHours));
                lock (RequestLock) { if (Requests.TryGetValue(dataDir, out var old)) Backups.TryDelete(old.Preview.DbPath); Requests[dataDir] = request; }
                db.Write(tx =>
                {
                    tx.Audit(me, "Wiederherstellen beantragt", $"Sicherung vom {AppClock.ToLocal(p.CreatedUtc):dd.MM.yyyy HH:mm} von {p.Machine}, {p.Releases} Releases, {p.Users} Benutzer, "
                        + $"Herkunft: {(p.OwnServer ? "dieser Server" : p.Encrypted ? "anderer Server, mit Passwort" : "nicht prüfbar")}; wartet auf eine zweite administrierende Person");
                    return 0;
                });
                return Results.Ok(new { waiting = true, until = request.Until });
            }
            return Done(db, cfg, state, dataDir, pending.Preview, user);
        }).AllowAnonymous();

        // Der wartende Antrag, für beide Seiten: wer ihn gestellt hat und was die Sicherung enthält.
        app.MapGet("/api/backup/restore/request", (ClaimsPrincipal u, Db db) =>
        {
            if (CurrentRequest(dataDir) is not { } r) return Results.Ok(new { waiting = false });
            var p = r.Preview;
            return Results.Ok(new
            {
                waiting = true, request = r.Id, by = r.By, mine = r.By.Equals(u.Login(), StringComparison.OrdinalIgnoreCase), at = r.At, until = r.Until,
                createdUtc = p.CreatedUtc, p.Machine, p.AppVersion, currentVersion = Backups.AppVersion, p.Releases, p.Users, p.AuditEntries,
                ownServer = p.OwnServer, encrypted = p.Encrypted, totpUsers = p.TotpUsers,
                currentReleases = db.Query("SELECT COUNT(*) FROM releases", x => x.GetInt32(0)).Single(),
            });
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/backup/restore/request/confirm", (RestoreIn input, ClaimsPrincipal u, Db db, IConfiguration cfg) =>
        {
            if (input.Confirm != ConfirmWord) return Http.Fail(400, $"Zur Bestätigung bitte {ConfirmWord} eintippen.");
            if (CurrentRequest(dataDir) is not { } seen) return Expired();
            if (seen.By.Equals(u.Login(), StringComparison.OrdinalIgnoreCase)) return Http.Fail(403, "Bestätigen muss eine zweite administrierende Person.");
            // Genau der angesehene Antrag: Wurde er inzwischen ersetzt (andere Sicherung), zuerst neu ansehen.
            if (input.Request != seen.Id) return Http.Fail(409, "Der Antrag wurde inzwischen geändert. Bitte die Angaben zur Sicherung neu ansehen und dann bestätigen.");
            if (TakeRequest(dataDir, seen) is not { } r) return Expired();
            return Done(db, cfg, state, dataDir, r.Preview, $"{u.Login()} (beantragt von {r.By})");
        }).RequireAuthorization(Roles.Admin);

        // Zurückziehen (wer beantragt hat) oder ablehnen (die zweite Person).
        app.MapDelete("/api/backup/restore/request", (ClaimsPrincipal u, Db db) =>
        {
            if (TakeRequest(dataDir) is not { } r) return Results.Ok();
            Backups.TryDelete(r.Preview.DbPath);
            var mine = r.By.Equals(u.Login(), StringComparison.OrdinalIgnoreCase);
            db.Write(tx => { tx.Audit(u.Login(), mine ? "Wiederherstellen zurückgezogen" : "Wiederherstellen abgelehnt", $"Antrag von {r.By}, Sicherung vom {AppClock.ToLocal(r.Preview.CreatedUtc):dd.MM.yyyy HH:mm}"); return 0; });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);
    }

    private static IResult Expired() => Http.Fail(409, "Die geprüfte Sicherung ist abgelaufen. Bitte die Datei nochmals prüfen.");

    private static void DropPending()
    {
        foreach (var key in Pending.Keys)
            if (Pending.TryRemove(key, out var old)) Backups.TryDelete(old.Preview.DbPath);
    }

    /// <summary>
    /// Wer darf wiederherstellen: angemeldete Administratoren, oder bei eigenen Benutzern vor der Ersteinrichtung
    /// dieselben, die auch einrichten dürfen (am Server selbst oder mit dem Code aus ersteinrichtung.txt).
    /// </summary>
    private static IResult? Denied(HttpContext ctx, Db db, AuthState state, string dataDir)
    {
        if (ctx.User.HasClaim(c => c.Type == AuthSetup.ActiveClaim) && ctx.User.IsInRole(Roles.Admin)) return null;
        var cfg = ctx.RequestServices.GetRequiredService<IConfiguration>();
        // Dieselbe Regel wie der Assistent: Nach dem Abschluss mit Firmenkonto oder Windows ist auch dieser Weg zu,
        // schon vor dem Neustart. Und dieselbe Bremse für Fehlversuche.
        if (!SetupWizard.Open(db, cfg, state)) return ctx.User.Identity?.IsAuthenticated == true ? Http.Fail(403, "Nur für Administratoren.") : Results.Unauthorized();
        return SetupWizard.CodeProblem(ctx, cfg, dataDir, ctx.Request.Headers[SetupCodeHeader].ToString(), ctx.RequestServices.GetRequiredService<LoginThrottle>());
    }

    private static Dictionary<string, string?> CarriedAuthMode(string settingsJson) =>
        JsonNode.Parse(settingsJson)?["Auth"]?["Mode"] is JsonValue v && v.TryGetValue(out string? mode)
            ? new() { ["Auth:Mode"] = mode } : new();
}
