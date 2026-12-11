using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using ReleaseMaster.Auth;
using ReleaseMaster.Update;

namespace ReleaseMaster.Api;

public sealed record UpdateSettingsIn(bool? Check, bool? AutoInstall, string? Time, string? Repository, string? Proxy, string? Token = null, bool? RemoveToken = null);

/// <summary>Updates aus dem GitHub-Repository oder per Datei. Nur Administratoren.</summary>
public static class UpdateApi
{
    public const string SignatureHeader = "X-Update-Signature";

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/update/status", (UpdateService svc, Db db, IConfiguration cfg) => Status(svc, db, cfg, null)).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/update/check", async (UpdateService svc, Db db, IConfiguration cfg, CancellationToken ct) =>
        {
            var s = await svc.CheckAsync(ct);
            return Status(svc, db, cfg, s);
        }).RequireAuthorization(Roles.Admin);

        // Container: Watchtower (Helfer-Container) holt das neue Image und startet neu. Adresse und Token nur aus der Server-Konfiguration.
        app.MapPost("/api/update/container", async (IConfiguration cfg, Db db, ClaimsPrincipal u, IHttpClientFactory hf, CancellationToken ct) =>
        {
            if (!UpdatePlatform.InContainer) return Http.Fail(400, "Nur im Container möglich.");
            var url = cfg["Update:WatchtowerUrl"];
            var token = cfg["Update:WatchtowerToken"];
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim().TrimEnd('/') + "/v1/update", UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https"))
                return Http.Fail(400, "Watchtower ist nicht eingerichtet (Update__WatchtowerUrl fehlt). Siehe docs/DOCKER.md.");
            // Sicherung vor dem Update, die letzten 5 bleiben.
            var dir = ReleaseMaster.Backup.Backups.SafetyDir(cfg["DataDir"] ?? DataDir.Default);
            string? safety = null;
            try
            {
                Directory.CreateDirectory(dir);
                safety = Path.Combine(dir, $"{UpdateService.SafetyPrefix}{DateTime.Now:yyyy-MM-dd_HHmmss}.rmbackup");
                using (var f = ReleaseMaster.Backup.Backups.CreatePrivate(safety)) ReleaseMaster.Backup.Backups.Create(db, cfg["DataDir"] ?? DataDir.Default, f, null);
                ReleaseMaster.Backup.Backups.Prune(dir, UpdateService.SafetyPrefix, 5);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ReleaseMaster.Backup.BackupException)
            {
                if (safety is not null) ReleaseMaster.Backup.Backups.TryDelete(safety);
                return Http.Fail(500, $"Die Sicherung vor dem Update ist fehlgeschlagen: {e.Message}");
            }
            try
            {
                using var client = hf.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(30);
                using var req = new HttpRequestMessage(HttpMethod.Post, target);
                if (!string.IsNullOrEmpty(token)) req.Headers.Authorization = new("Bearer", token);
                using var res = await client.SendAsync(req, ct);
                res.EnsureSuccessStatusCode();
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                db.Write(tx => { tx.Audit(u.Login(), "Container-Update fehlgeschlagen", e.Message); return 0; });
                return Http.Fail(502, $"Watchtower antwortet nicht: {e.Message}");
            }
            db.Write(tx => { tx.Audit(u.Login(), "Container-Update ausgelöst", $"Sicherung {Path.GetFileName(safety)}, Watchtower beauftragt"); return 0; });
            return Results.Accepted();
        }).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/update/install", async (UpdateService svc, ClaimsPrincipal u, CancellationToken ct) =>
        {
            try { return Results.Accepted(value: await svc.InstallLatestAsync(u.Login(), ct)); }
            catch (UpdateException e) { return Http.Fail(400, e.Message); }
        }).RequireAuthorization(Roles.Admin);

        // Update per Datei: Setup-Datei als Rohdaten, Inhalt der .sig-Datei Base64-kodiert im Kopf X-Update-Signature.
        app.MapPost("/api/update/upload", async (HttpContext ctx, UpdateService svc, CancellationToken ct) =>
        {
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f) f.MaxRequestBodySize = UpdateService.MaxSetupBytes;
            string sig;
            try { sig = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(ctx.Request.Headers[SignatureHeader].ToString())); }
            catch (FormatException) { return Http.Fail(400, "Die Signaturdatei fehlt oder ist ungültig."); }
            if (sig.Length == 0) return Http.Fail(400, "Bitte auch die Signaturdatei (.sig) auswählen.");
            try { return Results.Accepted(value: await svc.InstallUploadAsync(ctx.Request.Body, sig, ctx.User.Login(), ct)); }
            catch (UpdateException e) { return Http.Fail(400, e.Message); }
        }).RequireAuthorization(Roles.Admin);

        app.MapPut("/api/update/settings", (UpdateSettingsIn input, UpdateService svc, ClaimsPrincipal u, Db db, IDataProtectionProvider dp) =>
        {
            var current = UpdateSettings.Load(db, svc.Environment.Repository);
            var time = current.Time;
            if (input.Time is not null && !TimeOnly.TryParseExact(input.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
                return Http.Fail(400, "Die Uhrzeit bitte als HH:mm angeben, z. B. 03:00.");
            var repo = input.Repository?.Trim() ?? current.Repository;
            if (!UpdateService.RepositoryPattern().IsMatch(repo)) return Http.Fail(400, "Die Quelle bitte als Besitzer/Repository angeben, z. B. guykru/Release-Master.");
            var proxy = input.Proxy?.Trim() ?? current.Proxy;
            if (proxy.Length > 0 && !(Uri.TryCreate(proxy, UriKind.Absolute, out var p) && p.Scheme is "http" or "https"))
                return Http.Fail(400, "Den Proxy bitte als Adresse angeben, z. B. http://proxy.bank.local:8080.");
            var token = input.Token?.Trim() ?? "";
            if (token.Length > 0 && !UpdateToken.Valid(token))
                return Http.Fail(400, "Das ist kein GitHub-Token. Er beginnt mit github_pat_ (fein abgestimmt) und enthält nur Buchstaben, Ziffern und _.");
            var s = new UpdateSettings(input.Check ?? current.Check, input.AutoInstall ?? current.AutoInstall, time, repo, proxy);
            var values = new Dictionary<string, string>
            {
                ["Update:Check"] = s.Check ? "true" : "false", ["Update:AutoInstall"] = s.AutoInstall ? "true" : "false",
                ["Update:Time"] = s.Time.ToString("HH:mm", CultureInfo.InvariantCulture), ["Update:Repository"] = s.Repository, ["Update:Proxy"] = s.Proxy,
            };
            db.Write(tx =>
            {
                foreach (var (k, v) in values)
                    tx.SetSetting(k, v);
                if (token.Length > 0) UpdateToken.Save(tx, dp, token);
                else if (input.RemoveToken == true) UpdateToken.Remove(tx);
                // Nur «gesetzt» oder «entfernt», nie der Token selbst.
                tx.Audit(u.Login(), "Updates eingerichtet",
                    $"Suche {(s.Check ? "täglich" : "aus")}, automatisch installieren {(s.AutoInstall ? "um " + values["Update:Time"] : "aus")}, Quelle {s.Repository}"
                    + (s.Proxy.Length > 0 ? $", Proxy {s.Proxy}" : "")
                    + (token.Length > 0 ? ", Lese-Token gesetzt" : input.RemoveToken == true ? ", Lese-Token entfernt" : ""));
                return 0;
            });
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);
    }

    private static object Status(UpdateService svc, Db db, IConfiguration cfg, UpdateStatus? fresh)
    {
        var s = fresh ?? svc.Status();
        var settings = UpdateSettings.Load(db, svc.Environment.Repository);
        var (token, tokenUnreadable) = svc.Token();
        return new
        {
            installed = s.Installed, svc.Environment.Os, svc.Environment.Arch,
            supported = svc.Environment.Os is "windows" or "macos",
            container = UpdatePlatform.InContainer,
            newer = s.Latest is not null && UpdatePlatform.IsNewer(s.Installed, s.Latest.Version),
            watchtower = !string.IsNullOrWhiteSpace(cfg["Update:WatchtowerUrl"]),
            keysConfigured = svc.KeysConfigured,
            latest = s.Latest, s.Available, s.Message, s.CheckedUtc,
            pending = svc.Pending(),
            runs = svc.Runs(),
            settings = new
            {
                settings.Check, settings.AutoInstall, time = settings.Time.ToString("HH:mm", CultureInfo.InvariantCulture),
                settings.Repository, settings.Proxy,
                hasToken = token is not null, tokenUnreadable,
            },
        };
    }
}
