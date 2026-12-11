using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using ReleaseMaster.Backup;

namespace ReleaseMaster.Update;

/// <summary>Was für die Suche und Prüfung feststeht: Plattform, installierte Version, vertraute Schlüssel, Vorgabe-Repository.</summary>
public sealed record UpdateEnvironment(string Os, string Arch, string Installed, IReadOnlyList<string> Keys, string Repository);

public sealed record UpdateRelease(string Version, string Name, string Notes, string Url, DateTime? PublishedUtc,
    string? AssetName, string? AssetUrl, string? SigUrl, long Size);

public sealed record UpdateStatus(string Installed, UpdateRelease? Latest, bool Available, string Message, DateTime? CheckedUtc);

public sealed record UpdatePending(string From, string To, string User, DateTime StartedUtc, string Log);

/// <summary>Übergibt die geprüfte Setup-Datei an den Update-Helfer, der sie mit vollen Rechten installiert.</summary>
public interface IUpdateLauncher
{
    /// <summary>Wo der Helfer das Protokoll und daneben den Rückgabewert («.exit») ablegt.</summary>
    string LogPath(string version);
    void Launch(string setupPath, string sigJson, string user);
}

/// <summary>
/// Sucht neue Versionen im GitHub-Repository, lädt sie, prüft die Signatur und startet die Installation.
/// Vorher wird die Datenbank gesichert (backups/Vor-Update_…). Ob das Update geklappt hat, zeigt sich nach dem Neustart.
/// </summary>
public sealed partial class UpdateService(Db db, string dataDir, Func<string?, HttpClient> http, IUpdateLauncher launcher, UpdateEnvironment env,
    IDataProtectionProvider? dp = null)
{
    public const string SafetyPrefix = "Vor-Update_";
    public const long MaxSetupBytes = 1024L * 1024 * 1024;
    public const int MaxSigBytes = 64 * 1024;
    /// <summary>So lange darf die Installation dauern, bevor ein Update ohne neue Version als fehlgeschlagen gilt.</summary>
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(30);
    private const string PendingKey = "update_pending", LatestKey = "update_latest", CheckedKey = "update_checked", MessageKey = "update_message";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public UpdateEnvironment Environment => env;
    public string Installed => UpdatePlatform.Display(env.Installed);
    public bool KeysConfigured => env.Keys.Count > 0;
    public string UpdatesDir => Path.Combine(dataDir, "updates");
    /// <summary>Lese-Token für ein privates Repository (oder null), und ob ein gespeicherter Token nicht lesbar ist.</summary>
    public (string? Token, bool Unreadable) Token() => dp is null ? (null, false) : UpdateToken.Load(db, dp);

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100}$")]
    public static partial Regex RepositoryPattern();

    // ---------- Suche ----------

    public async Task<UpdateStatus> CheckAsync(CancellationToken ct)
    {
        var settings = UpdateSettings.Load(db, env.Repository);
        UpdateRelease? latest = null;
        string message;
        try
        {
            using var client = http(settings.Proxy);
            var (token, unreadable) = Token();
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{GitHubApi}repos/{settings.Repository}/releases/latest");
            req.Headers.UserAgent.ParseAdd("ReleaseMaster-Update");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            Authorize(req, token);
            using var res = await client.SendAsync(req, ct);
            if (res.StatusCode is System.Net.HttpStatusCode.Unauthorized)
                throw new HttpRequestException("GitHub lehnt den Lese-Token ab (ungültig oder abgelaufen). Bitte unter Einstellungen einen neuen eintragen.");
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // GitHub meldet ein privates Repository ohne Berechtigung als «nicht gefunden».
                message = unreadable ? "Der gespeicherte Lese-Token lässt sich auf diesem Server nicht entschlüsseln. Bitte unter Einstellungen neu eintragen."
                    : token is null ? "Keine veröffentlichte Version gefunden. Ist das Repository privat, braucht es unter Einstellungen einen Lese-Token."
                    : "Keine veröffentlichte Version gefunden, oder der Lese-Token hat keinen Zugriff auf dieses Repository.";
                db.Write(tx => tx.Exec("DELETE FROM meta WHERE key=$a", LatestKey));
            }
            else
            {
                if (res.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    throw new HttpRequestException("GitHub verweigert den Zugriff (Token ohne Leserecht auf «Contents» oder zu viele Anfragen).");
                res.EnsureSuccessStatusCode();
                var gh = JsonSerializer.Deserialize<GhRelease>(await res.Content.ReadAsStringAsync(ct), Json)
                    ?? throw new JsonException("leer");
                var version = (gh.TagName ?? "").TrimStart('v', 'V');
                if (!UpdatePlatform.IsValidVersion(version)) throw new JsonException($"Unbekannte Versionsangabe «{gh.TagName}»");
                // Linux/Container: Version nur anzeigen, es gibt keine Setup-Datei (Update per neuem Image).
                var name = env.Os is "windows" or "macos" ? UpdatePlatform.AssetName(env.Os, env.Arch, version) : null;
                var asset = name is null ? null : gh.Assets?.FirstOrDefault(a => a.Name == name);
                var sig = name is null ? null : gh.Assets?.FirstOrDefault(a => a.Name == name + ".sig");
                latest = new UpdateRelease(version, gh.Name ?? version, gh.Body ?? "", gh.HtmlUrl ?? "", gh.PublishedAt,
                    asset is null || sig is null ? null : name, asset?.DownloadUrl, sig?.DownloadUrl, asset?.Size ?? 0);
                message = Describe(latest);
            }
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or UpdateException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            message = $"Suche fehlgeschlagen: {e.Message}";
            // Das zuletzt Gefundene bleibt sichtbar.
            latest = Stored();
        }
        var now = DateTime.UtcNow;
        db.Write(tx =>
        {
            SetMeta(tx, CheckedKey, now.ToString("o"));
            SetMeta(tx, MessageKey, message);
            if (latest is not null) SetMeta(tx, LatestKey, JsonSerializer.Serialize(latest, Json));
            return 0;
        });
        return new UpdateStatus(Installed, latest, Available(latest), message, now);
    }

    public UpdateStatus Status()
    {
        var latest = Stored();
        var checkedUtc = GetMeta(CheckedKey) is { } c && DateTime.TryParse(c, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : (DateTime?)null;
        return new UpdateStatus(Installed, latest, Available(latest), latest is null ? (checkedUtc is null ? "Noch nicht gesucht." : GetMeta(MessageKey) ?? "Keine veröffentlichte Version gefunden. Ist das Repository privat, braucht es unter Einstellungen einen Lese-Token.") : Describe(latest), checkedUtc);
    }

    private bool Available(UpdateRelease? r) => r?.AssetName is not null && UpdatePlatform.IsNewer(env.Installed, r.Version);

    private string Describe(UpdateRelease r) =>
        !UpdatePlatform.IsNewer(env.Installed, r.Version) ? $"Version {Installed} ist aktuell."
        : env.Os is not ("windows" or "macos") ? (UpdatePlatform.InContainer
            ? $"Version {r.Version} ist verfügbar. Im Container: zuerst Sicherung machen (Einstellungen > Sicherung), dann im Ordner der compose-Datei «docker compose pull» und «docker compose up -d» ausführen."
            : $"Version {r.Version} ist verfügbar. Updates aus der App gibt es nur unter Windows und macOS.")
        : r.AssetName is null ? $"Version {r.Version} enthält noch keine Setup-Datei mit Signatur für dieses System. Version {Installed} bleibt installiert."
        : $"Version {r.Version} ist verfügbar.";

    private UpdateRelease? Stored()
    {
        if (GetMeta(LatestKey) is not { } json) return null;
        try { return JsonSerializer.Deserialize<UpdateRelease>(json, Json); }
        catch (JsonException) { return null; }
    }

    // ---------- Installation ----------

    public async Task<UpdatePending> InstallLatestAsync(string user, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            EnsureIdle();
            var r = Stored();
            if (r is null || !Available(r) || r.AssetUrl is null || r.SigUrl is null)
                throw Reject(user, r?.Version ?? "?", "Keine neuere Version mit Signatur gefunden. Bitte zuerst nach Updates suchen.");
            if (!KeysConfigured) throw Reject(user, r.Version, "Kein vertrauter Update-Schlüssel eingerichtet. Updates sind deshalb abgeschaltet.");
            if (r.Size > MaxSetupBytes) throw Reject(user, r.Version, "Die Setup-Datei ist grösser als 1 GB.");

            PrepareDir();
            var settings = UpdateSettings.Load(db, env.Repository);
            var setup = Path.Combine(UpdatesDir, r.AssetName!);
            string sig;
            try
            {
                using var client = http(settings.Proxy);
                var token = Token().Token;
                sig = await DownloadText(client, r.SigUrl, token, ct);
                await Download(client, r.AssetUrl, setup, token, ct);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or UpdateException or UnauthorizedAccessException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                Backups.TryDelete(setup);
                throw Reject(user, r.Version, $"Download fehlgeschlagen: {e.Message}");
            }
            return Start(setup, sig, user);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Update per Datei (ohne Internet): Setup-Datei als Datenstrom, Inhalt der .sig-Datei als Text.</summary>
    public async Task<UpdatePending> InstallUploadAsync(Stream setupFile, string sigJson, string user, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            EnsureIdle();
            UpdateSignatureInfo info;
            try { info = UpdateSignature.Read(sigJson); }
            catch (UpdateException e) { throw Reject(user, "?", e.Message); }
            // Der Dateiname kommt aus der Signaturdatei: nur genau der erwartete Name für dieses System.
            if (!UpdatePlatform.Matches(env.Os, env.Arch, info.File, info.Version))
                throw Reject(user, info.Version, $"Die Datei «{info.File}» passt nicht zu diesem System. Erwartet wird {UpdatePlatform.AssetName(env.Os, env.Arch, info.Version)}.");
            PrepareDir();
            var setup = Path.GetFullPath(Path.Combine(UpdatesDir, info.File));
            if (!setup.StartsWith(Path.GetFullPath(UpdatesDir) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw Reject(user, info.Version, "Ungültiger Dateiname in der Signaturdatei.");
            try { await using var f = File.Create(setup); await CopyLimited(setupFile, f, ct); }
            catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException or BadHttpRequestException)
            {
                Backups.TryDelete(setup);
                throw Reject(user, info.Version, e is BadHttpRequestException ? "Die Datei ist grösser als 1 GB." : e is UpdateException ? e.Message : $"Die Datei konnte nicht gespeichert werden: {e.Message}");
            }
            return Start(setup, sigJson, user);
        }
        finally { Gate.Release(); }
    }

    private UpdatePending Start(string setup, string sigJson, string user)
    {
        UpdateSignatureInfo info;
        try
        {
            info = UpdateSignature.Verify(setup, sigJson, env.Keys);
            if (!UpdatePlatform.Matches(env.Os, env.Arch, info.File, info.Version))
                throw new UpdateException($"Die Datei «{info.File}» passt nicht zu diesem System.");
            if (!UpdatePlatform.IsNewer(env.Installed, info.Version))
                throw new UpdateException($"Version {info.Version} ist nicht neuer als die installierte Version {Installed}.");
        }
        catch (UpdateException e)
        {
            Backups.TryDelete(setup);
            throw Reject(user, SafeVersion(sigJson), e.Message);
        }

        // Sicherung vor dem Update, die letzten 5 bleiben.
        var safetyDir = Backups.SafetyDir(dataDir);
        Directory.CreateDirectory(safetyDir);
        var safety = Path.Combine(safetyDir, $"{SafetyPrefix}{DateTime.Now:yyyy-MM-dd_HHmmss}.rmbackup");
        try
        {
            using (var f = Backups.CreatePrivate(safety)) Backups.Create(db, dataDir, f, null);
            Backups.Prune(safetyDir, SafetyPrefix, 5);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BackupException)
        {
            Backups.TryDelete(safety);
            Backups.TryDelete(setup);
            throw Reject(user, info.Version, $"Die Sicherung vor dem Update ist fehlgeschlagen: {e.Message}");
        }

        var log = launcher.LogPath(info.Version);
        var pending = new UpdatePending(Installed, info.Version, user, DateTime.UtcNow, log);
        db.Write(tx =>
        {
            SetMeta(tx, PendingKey, JsonSerializer.Serialize(pending, Json));
            tx.Audit(user, "Update gestartet", $"{Installed} → {info.Version}, Echtheit geprüft (SHA-256 {info.Sha256[..16]}…), Sicherung {Path.GetFileName(safety)}");
            return 0;
        });
        try { launcher.Launch(setup, sigJson, user); }
        catch (Exception e)
        {
            db.Write(tx => tx.Exec("DELETE FROM meta WHERE key=$a", PendingKey));
            throw Reject(user, info.Version, $"Das Setup konnte nicht gestartet werden: {e.Message}");
        }
        return pending;
    }

    /// <summary>Nach dem Neustart (und danach jede Minute): Update abschliessen oder nach der Wartezeit als fehlgeschlagen melden.</summary>
    public void CompletePending(DateTime nowUtc)
    {
        if (Pending() is not { } p) return;
        var exit = ExitCode(p.Log, p.StartedUtc);
        if (UpdatePlatform.IsNewer(env.Installed, p.To) && exit is { } code && code != 0 && code != 3010)
            Finish(p, false, code == UpdateHelper.Rejected
                ? $"Der Update-Helfer hat das Update abgelehnt, Version {Installed} läuft weiter. Protokoll: {p.Log}"
                : $"Das Setup hat mit Fehler {code} abgebrochen, Version {Installed} läuft weiter. Protokoll: {p.Log}", "Update fehlgeschlagen");
        else if (!UpdatePlatform.IsNewer(env.Installed, p.To))
        {
            Finish(p, true, $"{p.From} → {Installed}", "Update abgeschlossen");
            foreach (var f in Directory.Exists(UpdatesDir) ? Directory.GetFiles(UpdatesDir, "ReleaseMaster-*") : [])
                Backups.TryDelete(f);
        }
        else if (nowUtc - p.StartedUtc > InstallTimeout)
            Finish(p, false, $"Nach {InstallTimeout.TotalMinutes:0} Minuten läuft noch Version {Installed}. Protokoll: {p.Log}", "Update fehlgeschlagen");
    }

    private void Finish(UpdatePending p, bool ok, string message, string action) => db.Write(tx =>
    {
        // Nur einmal abschliessen, auch wenn zwei Aufrufe gleichzeitig kommen.
        if (tx.Exec("DELETE FROM meta WHERE key=$a", PendingKey) == 0) return 0;
        AddRun(tx, p.From, p.To, p.User, ok, message);
        tx.Audit("System", action, message);
        return 0;
    });

    /// <summary>Rückgabewert des Setups, sobald es fertig ist: der Starter schreibt ihn in «Protokoll.exit».</summary>
    public static string ExitFile(string log) => log + ".exit";

    /// <summary>Ein Rückgabewert von einem früheren Versuch zählt nicht (den Status-Ordner kann nur der Helfer aufräumen).</summary>
    private static int? ExitCode(string log, DateTime startedUtc)
    {
        try
        {
            var f = new FileInfo(ExitFile(log));
            return f.Exists && f.LastWriteTimeUtc >= startedUtc.AddSeconds(-2) && int.TryParse(File.ReadAllText(f.FullName).Trim(), out var c) ? c : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public UpdatePending? Pending()
    {
        if (GetMeta(PendingKey) is not { } json) return null;
        try { return JsonSerializer.Deserialize<UpdatePending>(json, Json); }
        catch (JsonException) { return null; }
    }

    public List<UpdateRunDto> Runs() => db.Query(
        "SELECT ts, from_version, to_version, user, ok, message FROM update_runs ORDER BY id DESC LIMIT 30",
        r => new UpdateRunDto(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4) == 1, r.GetString(5)));

    // ---------- Hilfen ----------

    private void EnsureIdle()
    {
        if (!UpdatePlatform.Supported && env.Os is not ("windows" or "macos"))
            throw new UpdateException(UpdatePlatform.UnsupportedMessage);
        if (Pending() is { } p)
            throw new UpdateException($"Ein Update auf Version {p.To} läuft bereits (gestartet {p.StartedUtc.ToLocalTime():dd.MM.yyyy HH:mm}).");
    }

    private UpdateException Reject(string user, string version, string message)
    {
        db.Write(tx =>
        {
            AddRun(tx, Installed, version, user, false, message);
            tx.Audit(user, "Update abgelehnt", $"Version {version}: {message}");
            return 0;
        });
        return new UpdateException(message);
    }

    private static string SafeVersion(string sigJson)
    {
        try { return UpdateSignature.Read(sigJson).Version; }
        catch (UpdateException) { return "?"; }
    }

    private static void AddRun(Db.Tx tx, string from, string to, string user, bool ok, string message)
    {
        tx.Exec("INSERT INTO update_runs(ts, from_version, to_version, user, ok, message) VALUES($a,$b,$c,$d,$e,$f)",
            DateTime.UtcNow.ToString("o"), from, to.Length > 50 ? to[..50] : to, user, ok ? 1 : 0, message);
        tx.Exec("DELETE FROM update_runs WHERE id NOT IN (SELECT id FROM update_runs ORDER BY id DESC LIMIT 100)");
    }

    private void PrepareDir()
    {
        Directory.CreateDirectory(UpdatesDir);
        foreach (var f in Directory.GetFiles(UpdatesDir, "ReleaseMaster-*")) Backups.TryDelete(f);
        foreach (var f in Directory.GetFiles(UpdatesDir, "*.exit")) Backups.TryDelete(f);
    }

    private static async Task<string> DownloadText(HttpClient client, string url, string? token, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await DownloadTo(client, url, ms, MaxSigBytes, token, ct);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task Download(HttpClient client, string url, string target, string? token, CancellationToken ct)
    {
        await using var f = File.Create(target);
        await DownloadTo(client, url, f, MaxSetupBytes, token, ct);
    }

    public const string GitHubApi = "https://api.github.com/";
    public const int MaxRedirects = 5;

    /// <summary>Der Token geht nur an die GitHub-API, nie an eine andere Adresse und nie an das Ziel einer Weiterleitung.</summary>
    private static void Authorize(HttpRequestMessage req, string? token)
    {
        if (token is not null && req.RequestUri is { } u && u.AbsoluteUri.StartsWith(GitHubApi, StringComparison.Ordinal))
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
    }

    /// <summary>
    /// Lädt eine Datei. Adressen der GitHub-API (privates Repository) liefern die Datei mit «Accept: application/octet-stream» als
    /// Weiterleitung auf einen kurzlebigen Speicher-Link. Weiterleitungen folgen wir selbst: nur HTTPS, höchstens fünf, ohne Token.
    /// </summary>
    private static async Task DownloadTo(HttpClient client, string url, Stream target, long max, string? token, CancellationToken ct)
    {
        var uri = new Uri(url);
        for (var hop = 0; ; hop++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps) throw new HttpRequestException("Nur HTTPS-Adressen sind erlaubt.");
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd("ReleaseMaster-Update");
            if (hop == 0 && uri.AbsoluteUri.StartsWith(GitHubApi, StringComparison.Ordinal))
            {
                req.Headers.Accept.ParseAdd("application/octet-stream");
                Authorize(req, token);
            }
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } loc)
            {
                if (hop >= MaxRedirects) throw new HttpRequestException("Zu viele Weiterleitungen.");
                uri = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                continue;
            }
            if (res.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.NotFound && hop == 0 && uri.Host == "api.github.com")
                throw new HttpRequestException(token is null ? "GitHub verweigert den Download. Ist das Repository privat, braucht es einen Lese-Token."
                    : "GitHub verweigert den Download mit diesem Lese-Token (ungültig, abgelaufen oder ohne Zugriff).");
            res.EnsureSuccessStatusCode();
            await using var s = await res.Content.ReadAsStreamAsync(ct);
            await CopyLimited(s, target, ct, max);
            return;
        }
    }

    private static async Task CopyLimited(Stream source, Stream target, CancellationToken ct, long max = MaxSetupBytes)
    {
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += n;
            if (total > max) throw new UpdateException($"Die Datei ist grösser als {max / (1024 * 1024)} MB.");
            await target.WriteAsync(buffer.AsMemory(0, n), ct);
        }
    }

    private string? GetMeta(string key) => db.Query("SELECT value FROM meta WHERE key=$a", r => r.GetString(0), key).FirstOrDefault();

    private static void SetMeta(Db.Tx tx, string key, string value) =>
        tx.SetMeta(key, value);

    private sealed record GhAsset(string Name, [property: JsonPropertyName("browser_download_url")] string BrowserDownloadUrl, long Size,
        [property: JsonPropertyName("url")] string? ApiUrl = null)
    {
        /// <summary>Die API-Adresse funktioniert auch für private Repositories (mit Token); die Browser-Adresse nur für öffentliche.</summary>
        public string DownloadUrl => ApiUrl is { } u && u.StartsWith(GitHubApi + "repos/", StringComparison.Ordinal) ? u : BrowserDownloadUrl;
    }
    private sealed record GhRelease(
        [property: JsonPropertyName("tag_name")] string? TagName, string? Name, string? Body,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("published_at")] DateTime? PublishedAt, List<GhAsset>? Assets);
}

public sealed record UpdateRunDto(string Ts, string From, string To, string User, bool Ok, string Message);

/// <summary>Einstellungen (Tabelle settings): tägliche Suche, automatische Installation, Uhrzeit, Quelle, Proxy.</summary>
public sealed record UpdateSettings(bool Check, bool AutoInstall, TimeOnly Time, string Repository, string Proxy)
{
    public static UpdateSettings Load(Db db, string defaultRepository)
    {
        var v = db.Query("SELECT key, value FROM settings WHERE key LIKE 'Update:%'", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);
        return new UpdateSettings(
            v.GetValueOrDefault("Update:Check") != "false",
            v.GetValueOrDefault("Update:AutoInstall") == "true",
            TimeOnly.TryParseExact(v.GetValueOrDefault("Update:Time"), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : new TimeOnly(3, 0),
            v.GetValueOrDefault("Update:Repository") is { Length: > 0 } repo ? repo : defaultRepository,
            v.GetValueOrDefault("Update:Proxy") ?? "");
    }
}

/// <summary>
/// Lese-Token für Updates aus einem privaten GitHub-Repository. Gespeichert mit Data Protection geschützt (unter Windows mit DPAPI
/// des Computers), nie an den Browser zurückgegeben, nie ins Protokoll oder Audit geschrieben. Eine Sicherung enthält nur den
/// verschlüsselten Wert; auf einem anderen Server ist er nicht lesbar und muss neu eingetragen werden.
/// </summary>
public static partial class UpdateToken
{
    public const string Key = "Update:Token", Purpose = "ReleaseMaster.Update.Token";

    [GeneratedRegex("^[A-Za-z0-9_]{20,255}$")]
    private static partial Regex Pattern();

    public static bool Valid(string token) => Pattern().IsMatch(token);

    public static (string? Token, bool Unreadable) Load(Db db, IDataProtectionProvider dp)
    {
        var stored = db.Query("SELECT value FROM settings WHERE key=$a", r => r.GetString(0), Key).FirstOrDefault() ?? "";
        if (stored.Length == 0) return (null, false);
        try { return (dp.CreateProtector(Purpose).Unprotect(stored), false); }
        catch (System.Security.Cryptography.CryptographicException) { return (null, true); }
    }

    public static void Save(Db.Tx tx, IDataProtectionProvider dp, string token) =>
        tx.SetSetting(Key, dp.CreateProtector(Purpose).Protect(token));

    public static void Remove(Db.Tx tx) => tx.Exec("DELETE FROM settings WHERE key=$a", Key);
}
