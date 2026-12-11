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
        app.MapGet("/api/update/status", (UpdateService svc, Db db) => Status(svc, db, null)).RequireAuthorization(Roles.Admin);

        app.MapPost("/api/update/check", async (UpdateService svc, Db db, CancellationToken ct) =>
        {
            var s = await svc.CheckAsync(ct);
            return Status(svc, db, s);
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
                    tx.Exec("INSERT INTO settings(key, value) VALUES($a,$b) ON CONFLICT(key) DO UPDATE SET value=excluded.value", k, v);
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

    private static object Status(UpdateService svc, Db db, UpdateStatus? fresh)
    {
        var s = fresh ?? svc.Status();
        var settings = UpdateSettings.Load(db, svc.Environment.Repository);
        var (token, tokenUnreadable) = svc.Token();
        return new
        {
            installed = s.Installed, svc.Environment.Os, svc.Environment.Arch,
            supported = svc.Environment.Os is "windows" or "macos",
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
