using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Backup;

/// <summary>Was eine geprüfte Sicherung enthält. <c>DbPath</c> ist die geprüfte, bei Bedarf angepasste Kopie.</summary>
public sealed record BackupPreview(DateTime CreatedUtc, string Machine, string AppVersion, int Releases, int Users, int AuditEntries,
    string DbPath, string SettingsJson, bool OwnServer = false, bool Encrypted = false, int TotpUsers = 0);

/// <summary>
/// Sichern, prüfen und wiederherstellen. Eine Sicherung enthält einen Schnappschuss der Datenbank und aus config.json
/// die Anmeldung (Auth) und Allgemeines (General). Netzwerk, Zertifikat und Schlüssel gehören zum Server und bleiben dort.
/// </summary>
public static partial class Backups
{
    public const int Format = 1;
    public const string SafetyPrefix = "Vor-Wiederherstellung_";
    private const string DbEntry = "releasemaster.db", ManifestEntry = "manifest.json", SettingsEntry = "settings.json";
    private static readonly string[] CarriedSections = AppConfig.OverlaySections;

    public static string WorkDir(string dataDir) => Path.Combine(dataDir, "restore-tmp");
    public static string SafetyDir(string dataDir) => Path.Combine(dataDir, "backups");
    /// <summary>
    /// Schlüssel, mit dem dieser Server seine Sicherungen kennzeichnet. So lässt sich beim Wiederherstellen sagen, ob
    /// eine Datei unverändert von hier stammt. Eine Sicherung ohne Passwort ist sonst nicht gegen Veränderung geschützt:
    /// Ihr Prüfwert steht in derselben Datei und liesse sich mit ändern.
    /// </summary>
    private static byte[] OriginKey(string dataDir)
    {
        var file = Path.Combine(dataDir, "sicherung-herkunft.key");
        try
        {
            if (File.Exists(file) && File.ReadAllBytes(file) is { Length: 32 } existing) return existing;
            var key = RandomNumberGenerator.GetBytes(32);
            using (var f = CreatePrivate(file)) f.Write(key);
            return key;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Ohne Schlüsseldatei gilt jede Sicherung als fremd; das ist die vorsichtige Seite.
            return RandomNumberGenerator.GetBytes(32);
        }
    }

    private static string OriginMark(string dataDir, string dbSha256, string createdUtc, string settings) =>
        Convert.ToHexString(HMACSHA256.HashData(OriginKey(dataDir), System.Text.Encoding.UTF8.GetBytes($"{dbSha256}\n{createdUtc}\n{settings}")));

    public static string AppVersion => typeof(Db).Assembly.GetName().Version?.ToString() ?? "";

    public static void Create(Db db, string dataDir, Stream output, string? password)
    {
        var tmp = Path.Combine(dataDir, "backup-tmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var dbFile = Path.Combine(tmp, DbEntry);
            db.SnapshotTo(dbFile);
            // Wie das Geheimnis des Firmenkontos: Die Teams-Adresse (mit Signatur) reist nur in einer Sicherung mit Passwort mit.
            if (string.IsNullOrEmpty(password)) StripSecrets(dbFile);
            var (releases, users, audit) = Counts(dbFile);
            var created = AppClock.UtcNow.ToString("o");
            var dbHash = Sha256(dbFile);
            // Das Geheimnis des Firmenkontos reist nur in einer Sicherung mit Passwort mit.
            var settings = CarriedSettings(dataDir, secrets: !string.IsNullOrEmpty(password)).ToJsonString();
            var manifest = new JsonObject
            {
                ["format"] = Format,
                ["createdUtc"] = created,
                ["machine"] = Environment.MachineName,
                ["appVersion"] = AppVersion,
                ["schemaVersion"] = Db.SchemaVersion,
                ["releases"] = releases,
                ["users"] = users,
                ["auditEntries"] = audit,
                ["dbSha256"] = dbHash,
                ["origin"] = OriginMark(dataDir, dbHash, created, settings),
            };
            var zipFile = Path.Combine(tmp, "content.zip");
            using (var zip = ZipFile.Open(zipFile, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(dbFile, DbEntry, CompressionLevel.Optimal);
                WriteEntry(zip, ManifestEntry, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                WriteEntry(zip, SettingsEntry, settings);
            }
            using var content = File.OpenRead(zipFile);
            BackupFile.Write(content, output, password);
        }
        finally { TryDelete(tmp); }
    }

    /// <summary>Entschlüsselt, entpackt und prüft eine Sicherung in <paramref name="workDir"/>. Der laufende Stand bleibt unberührt.</summary>
    public static BackupPreview Check(Stream input, string? password, string workDir)
    {
        var encrypted = input.CanSeek && BackupFile.IsEncrypted(input);
        Directory.CreateDirectory(workDir);
        CleanOld(workDir);
        var id = Guid.NewGuid().ToString("N");
        var zipFile = Path.Combine(workDir, id + ".zip");
        var dbFile = Path.Combine(workDir, id + ".db");
        try
        {
            using (var z = File.Create(zipFile)) BackupFile.Read(input, z, password);
            JsonNode manifest;
            string settings;
            using (var zip = ZipFile.OpenRead(zipFile))
            {
                manifest = JsonNode.Parse(ReadEntry(zip, ManifestEntry)) ?? throw Invalid();
                if ((int?)manifest["format"] is not { } format) throw Invalid();
                if (format > Format) throw new BackupException("Diese Sicherung stammt aus einer neueren Version von Release Master. Bitte zuerst aktualisieren.");
                settings = zip.GetEntry(SettingsEntry) is null ? "{}" : ReadEntry(zip, SettingsEntry);
                // Schon hier prüfen: Ein Fehler erst beim Wiederherstellen käme nach dem Austausch der Datenbank.
                if (JsonNode.Parse(settings) is not JsonObject) throw Invalid();
                ExtractLimited(zip.GetEntry(DbEntry) ?? throw Invalid(), dbFile);
            }
            if (!string.Equals(Sha256(dbFile), (string?)manifest["dbSha256"], StringComparison.OrdinalIgnoreCase))
                throw new BackupException("Die Datenbank in der Sicherung wurde verändert oder ist beschädigt.");

            var (version, integrity) = Inspect(dbFile);
            if (integrity != "ok") throw new BackupException("Die Datenbank in der Sicherung ist beschädigt.");
            if (version > Db.SchemaVersion)
                throw new BackupException("Diese Sicherung stammt aus einer neueren Version von Release Master. Bitte zuerst aktualisieren.");
            var copy = new Db(dbFile, pooling: false);
            copy.Init();
            var chain = copy.VerifyAudit();
            if (!chain.Ok)
                throw new BackupException($"Der Audit-Trail in der Sicherung ist nicht lückenlos (Eintrag {chain.BrokenAt}). Die Sicherung wird nicht verwendet.");
            VerifySchema(dbFile, workDir);
            VerifySeals(dbFile);
            var (releases, users, audit) = Counts(dbFile);
            var created = DateTime.TryParse((string?)manifest["createdUtc"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var c) ? c : DateTime.MinValue;
            var dataDir = Path.GetDirectoryName(Path.GetFullPath(workDir).TrimEnd(Path.DirectorySeparatorChar)) ?? workDir;
            var mark = (string?)manifest["origin"] ?? "";
            var own = mark.Length > 0 && CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(mark.ToUpperInvariant()),
                System.Text.Encoding.ASCII.GetBytes(OriginMark(dataDir, (string?)manifest["dbSha256"] ?? "", (string?)manifest["createdUtc"] ?? "", settings)));
            return new BackupPreview(created, (string?)manifest["machine"] ?? "", (string?)manifest["appVersion"] ?? "", releases, users, audit, dbFile, settings, own, encrypted,
                TotpUsers(dbFile));
        }
        catch (Exception e) when (e is not BackupException)
        {
            TryDelete(dbFile);
            throw e is InvalidDataException or JsonException or SqliteException or KeyNotFoundException or IOException
                or FormatException or InvalidOperationException or InvalidCastException
                ? Invalid() : e;
        }
        catch
        {
            TryDelete(dbFile);
            throw;
        }
        finally { TryDelete(zipFile); }
    }

    /// <summary>
    /// Ersetzt den Stand durch die geprüfte Sicherung. Vorher wird der jetzige Stand in <see cref="SafetyDir"/> gesichert.
    /// Gibt den Pfad dieser Sicherheitskopie zurück.
    /// </summary>
    public static string Restore(Db db, string dataDir, BackupPreview p, string user)
    {
        if (!File.Exists(p.DbPath)) throw new BackupException("Die geprüfte Sicherung ist abgelaufen. Bitte die Datei nochmals prüfen.");
        var dir = SafetyDir(dataDir);
        Directory.CreateDirectory(dir);
        var safety = Path.Combine(dir, $"{SafetyPrefix}{AppClock.Now:yyyy-MM-dd_HHmmss}.rmbackup");
        using (var f = CreatePrivate(safety)) Create(db, dataDir, f, null);
        Prune(dir, SafetyPrefix, 5);

        var before = db.Query("SELECT COUNT(*), COALESCE((SELECT hash FROM audit ORDER BY id DESC LIMIT 1), '') FROM audit", r => (Count: r.GetInt64(0), Head: r.GetString(1))).Single();
        db.ReplaceFrom(p.DbPath);
        // Zuerst der Eintrag im Audit-Trail: Er darf nicht fehlen, falls danach das Schreiben der Einstellungen scheitert.
        db.Write(tx =>
        {
            // Eine Sicherung aus der Zeit einer Demo trägt deren Merker: Ohne das hier ginge beim nächsten Neustart die Demo an.
            tx.Exec("DELETE FROM meta WHERE key IN ($a,$b)", DemoMode.ActiveKey, DemoMode.ByKey);
            tx.Audit(user, "Sicherung wiederhergestellt",
                $"Stand vom {p.CreatedUtc:yyyy-MM-dd HH:mm} UTC, Server {p.Machine}, Version {p.AppVersion}. Vorheriger Stand: {Path.GetFileName(safety)}. "
                + "Herkunft: " + (p.OwnServer ? "von diesem Server, unverändert" : p.Encrypted ? "anderer Server, mit Passwort geschützt" : "nicht prüfbar (anderer Server oder verändert, ohne Passwort)")
                + $". Ersetzter Audit-Trail: {before.Count} Einträge, letzter Prüfwert {before.Head}");
            return 0;
        });
        ApplySettings(dataDir, p.SettingsJson);
        TryDelete(p.DbPath);
        return safety;
    }

    /// <summary>Behält in <paramref name="folder"/> die <paramref name="keep"/> neuesten Dateien mit dem Präfix; andere Dateien bleiben.</summary>
    public static void Prune(string folder, string prefix, int keep)
    {
        // Nach dem Präfix muss direkt der Zeitstempel stehen. Sonst träfe «ReleaseMaster_SRV_» auch die Dateien von «SRV_2».
        var mine = Directory.GetFiles(folder, prefix + "*.rmbackup")
            .Where(f => Path.GetFileName(f) is { } n && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Stamp().IsMatch(n[prefix.Length..]))
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(keep);
        foreach (var f in mine) File.Delete(f);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{4}-\d{2}-\d{2}_\d{4}(\d{2})?\.rmbackup$")]
    private static partial System.Text.RegularExpressions.Regex Stamp();

    /// <summary>Legt eine Sicherungsdatei an, die unter macOS und Linux nur der Dienst lesen kann. Unter Windows gilt der Ordner.</summary>
    public static FileStream CreatePrivate(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static JsonObject CarriedSettings(string dataDir, bool secrets)
    {
        var result = new JsonObject();
        var root = AppConfig.ReadMerged(dataDir);
        foreach (var name in CarriedSections)
            if (root[name] is JsonObject section) result[name] = section.DeepClone();
        if (!secrets && result["Auth"]?["Oidc"] is JsonObject oidc) oidc.Remove("ClientSecret");
        return result;
    }

    /// <summary>Schreibt Anmeldung und Allgemeines nach config.app.json; config.json kann der Dienst nur lesen.</summary>
    private static void ApplySettings(string dataDir, string json)
    {
        if (JsonNode.Parse(json) is not JsonObject carried || carried.Count == 0) return;
        var current = AppConfig.ReadMerged(dataDir);
        var overlay = AppConfig.Read(AppConfig.OverlayIn(dataDir)) ?? new JsonObject();
        // Fehlt das Geheimnis in der Sicherung (ohne Passwort gesichert), bleibt das hier eingetragene stehen.
        var secret = current["Auth"]?["Oidc"]?["ClientSecret"]?.DeepClone();
        foreach (var name in CarriedSections)
            if (carried[name] is JsonObject section) overlay[name] = section.DeepClone();
        if (secret is not null && overlay["Auth"]?["Oidc"] is JsonObject oidc && oidc["ClientSecret"] is null) oidc["ClientSecret"] = secret;
        AppConfig.Write(AppConfig.OverlayIn(dataDir), overlay);
    }

    /// <summary>Grösste Datenbank, die aus einer Sicherung entpackt wird (Schutz gegen präparierte ZIP-Dateien).</summary>
    public const long MaxDbBytes = 8L * 1024 * 1024 * 1024;

    private static void ExtractLimited(ZipArchiveEntry entry, string target)
    {
        using var from = entry.Open();
        using var to = File.Create(target);
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = from.Read(buffer)) > 0)
        {
            total += n;
            if (total > MaxDbBytes) throw new BackupException("Die Datenbank in der Sicherung ist grösser als 8 GB und wird nicht entpackt.");
            to.Write(buffer, 0, n);
        }
    }

    /// <summary>
    /// Die Kopie muss genau den Aufbau haben, den diese Version selbst anlegt: dieselben Tabellen, Indizes und
    /// Trigger, die Sperren gegen Ändern und Löschen von Audit und Siegeln eingeschlossen, und nichts zusätzlich.
    /// Sonst könnte eine präparierte Sicherung z. B. einen Trigger einschleusen, der Rechte vergibt.
    /// </summary>
    private static void VerifySchema(string dbFile, string workDir)
    {
        var reference = Path.Combine(workDir, Guid.NewGuid().ToString("N") + ".schema.db");
        try
        {
            new Db(reference, pooling: false).Init();
            var expected = Schema(reference);
            var actual = Schema(dbFile);
            if (!expected.SetEquals(actual))
                throw new BackupException("Der Aufbau der Datenbank in der Sicherung weicht ab (zusätzliche oder fehlende Tabellen oder Trigger). Die Sicherung wird nicht verwendet.");
        }
        finally { TryDelete(reference); }
    }

    private static HashSet<string> Schema(string dbFile)
    {
        using var c = OpenPlain(dbFile);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT type, name, tbl_name, sql FROM sqlite_master";
        using var r = cmd.ExecuteReader();
        var set = new HashSet<string>();
        while (r.Read())
        {
            var type = r.GetString(0);
            // Bei Tabellen genügt der Name (ältere Stände wurden per ALTER TABLE ergänzt), Trigger und Sichten müssen wörtlich stimmen.
            var sql = type is "trigger" or "view" && !r.IsDBNull(3) ? r.GetString(3) : "";
            set.Add($"{type}|{r.GetString(1)}|{r.GetString(2)}|{sql}");
        }
        return set;
    }

    private static void VerifySeals(string dbFile)
    {
        using var c = OpenPlain(dbFile);
        using var cmd = c.CreateCommand();
        cmd.CommandText = Domain.Seal.ChainSql;
        using var r = cmd.ExecuteReader();
        var prev = "";
        while (r.Read())
        {
            if (!Domain.Seal.LinkOk(prev, r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetString(3)))
                throw new BackupException($"Die Kette der versiegelten Fassungen in der Sicherung ist nicht lückenlos (Fassung {r.GetInt64(0)}). Die Sicherung wird nicht verwendet.");
            prev = r.GetString(2);
        }
    }

    private static (int Releases, int Users, int Audit) Counts(string dbFile)
    {
        using var c = OpenPlain(dbFile);
        int Count(string table)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        return (Count("releases"), Count("users"), Count("audit"));
    }

    /// <summary>Konten mit Zwei-Faktor-Anmeldung. Ihr Schlüssel ist mit dem Schlüssel dieses Servers verschlüsselt und reist
    /// nicht mit: Auf einem anderen Server kommen sie danach nur noch mit Wiederherstellungscodes hinein.</summary>
    private static int TotpUsers(string dbFile)
    {
        using var c = OpenPlain(dbFile);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM users WHERE totp_secret<>''";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static (long Version, string Integrity) Inspect(string dbFile)
    {
        using var c = OpenPlain(dbFile);
        using var v = c.CreateCommand();
        v.CommandText = "PRAGMA user_version";
        var version = (long)v.ExecuteScalar()!;
        using var i = c.CreateCommand();
        i.CommandText = "PRAGMA integrity_check";
        return (version, i.ExecuteScalar() as string ?? "");
    }

    /// <summary>Einstellungen, die wie ein Passwort wirken und darum nicht in eine Sicherung ohne Passwort gehören.</summary>
    public static readonly string[] SecretSettings = [Domain.Notify.Teams];

    private static void StripSecrets(string dbFile)
    {
        using var c = OpenPlain(dbFile);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM settings WHERE key=$k";
        var k = cmd.Parameters.Add("$k", SqliteType.Text);
        foreach (var key in SecretSettings) { k.Value = key; cmd.ExecuteNonQuery(); }
    }

    private static SqliteConnection OpenPlain(string file)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        c.Open();
        // Die Datei kommt von aussen: Funktionen in ihrem Aufbau nicht vertrauen.
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA trusted_schema = OFF";
        cmd.ExecuteNonQuery();
        return c;
    }

    private static string Sha256(string file)
    {
        using var f = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open());
        w.Write(text);
    }

    private static string ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw Invalid();
        if (entry.Length > 1024 * 1024) throw Invalid();
        using var r = new StreamReader(entry.Open());
        return r.ReadToEnd();
    }

    private static BackupException Invalid() => new("Die Sicherungsdatei ist unvollständig oder beschädigt.");

    /// <summary>Beim Start: Reste abgebrochener Sicherungen, Downloads und Prüfungen entfernen (können Klartext enthalten).</summary>
    public static void Sweep(string dataDir)
    {
        if (!Directory.Exists(dataDir)) return;
        TryDelete(WorkDir(dataDir));
        foreach (var d in Directory.GetDirectories(dataDir, "backup-tmp-*")) TryDelete(d);
        foreach (var f in Directory.GetFiles(dataDir, "download-*.rmbackup")) TryDelete(f);
    }

    /// <summary>Reste abgebrochener Prüfungen, älter als ein Tag.</summary>
    private static void CleanOld(string workDir)
    {
        foreach (var f in Directory.GetFiles(workDir))
            if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) TryDelete(f);
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
