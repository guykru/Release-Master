using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Update;

/// <summary>
/// Auftrag des Dienstes an den Update-Helfer. Mehr als Dateiname, Signatur und Benutzer übernimmt der Helfer nicht.
/// Art «zertifikat»: Leserecht auf das in config.json eingetragene Zertifikat nachtragen (z. B. nach einer Erneuerung).
/// </summary>
public sealed record UpdateOrder(string File, string Sig, string User, string? Kind = null)
{
    public const string Certificate = "zertifikat";
}

/// <summary>Wo Dienst und Update-Helfer Aufträge, Arbeitskopien und Protokolle ablegen.</summary>
public static class UpdateHelperPaths
{
    public const string WindowsServiceName = "ReleaseMasterUpdate";
    public const string MacLabel = "ch.releasemaster.updater";
    public const string MacServicePlist = "/Library/LaunchDaemons/ch.releasemaster.service.plist";

    /// <summary>Ordner im Datenverzeichnis, in den der Dienst den Auftrag legt (macOS: launchd startet den Helfer, sobald er nicht leer ist).</summary>
    public static string OrderDir(string dataDir) => Path.Combine(dataDir, "update-auftrag");
    public static string OrderFile(string dataDir) => Path.Combine(OrderDir(dataDir), "auftrag.json");

    /// <summary>Eigener Ordner des Helfers. Der Dienst kann hier nichts schreiben.</summary>
    public static string DefaultRoot => OperatingSystem.IsMacOS()
        ? "/Library/Application Support/ReleaseMaster-Update"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ReleaseMaster-Update");

    /// <summary>Arbeitskopie des Setups: nur für den Helfer.</summary>
    public static string WorkDir(string root) => Path.Combine(root, "work");
    /// <summary>Protokolle und Rückgabewerte: für den Dienst lesbar.</summary>
    public static string StatusDir(string root) => Path.Combine(root, "status");
    public static string LogFile(string root, string version) => Path.Combine(StatusDir(root), $"update-{version}.log");
    public static string CertificateLog(string root) => Path.Combine(StatusDir(root), "zertifikat.log");
}

/// <summary>Startet das Setup und wartet auf das Ende. Gibt den Rückgabewert zurück.</summary>
public interface IInstallerRunner
{
    int Run(string setupPath, string logPath);
}

/// <summary>
/// Der Update-Helfer läuft mit vollen Rechten, der Dienst nicht. Er nimmt deshalb nichts ungeprüft vom Dienst an:
/// Er kopiert das Setup in seinen eigenen Ordner, prüft dort Signatur, Plattform und Version und installiert erst dann.
/// Selbst ein übernommener Dienst kann so höchstens eine echte, signierte, neuere Version installieren lassen.
/// </summary>
public sealed class UpdateHelper(string dataDir, string root, UpdateEnvironment env, IInstallerRunner installer, Func<string>? certificateFix = null)
{
    public const int MaxOrderBytes = 256 * 1024;
    /// <summary>Rückgabewert, wenn der Helfer den Auftrag ablehnt (das Setup lief nicht).</summary>
    public const int Rejected = -1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Arbeitet einen Auftrag ab. Gibt den Rückgabewert des Setups zurück, ohne Auftrag 0.</summary>
    public int Run()
    {
        // Ohne sichere eigene Ordner wird nichts angefasst, auch kein Protokoll geschrieben.
        try { PrepareDirs(); }
        catch (UpdateException) { return Rejected; }
        var orderFile = UpdateHelperPaths.OrderFile(dataDir);
        // Der Dienst kann im Datenverzeichnis Ordner ersetzen. Über einen Verweis wird weder gelesen noch gelöscht.
        if (IsLink(UpdateHelperPaths.OrderDir(dataDir)) || IsLink(Path.Combine(dataDir, "updates")))
        {
            WriteResult(UpdateHelperPaths.LogFile(root, "unbekannt"), Rejected, "Auftrag abgelehnt: Der Ordner ist ein Verweis.");
            return Rejected;
        }
        if (!File.Exists(orderFile) && !IsLink(orderFile)) return 0;

        string text;
        try { text = ReadOrder(orderFile); }
        catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException)
        {
            WriteResult(UpdateHelperPaths.LogFile(root, "unbekannt"), Rejected, $"Auftrag abgelehnt: {e.Message}");
            return Rejected;
        }
        finally { TryDelete(orderFile); }

        UpdateOrder? order;
        try { order = JsonSerializer.Deserialize<UpdateOrder>(text, Json); }
        catch (JsonException) { order = null; }
        if (order?.Kind == UpdateOrder.Certificate) return FixCertificate();
        UpdateSignatureInfo info;
        try
        {
            if (order is null || order.Kind is not null || string.IsNullOrEmpty(order.File) || string.IsNullOrEmpty(order.Sig)) throw new UpdateException("Auftrag unvollständig.");
            info = UpdateSignature.Read(order.Sig);
            // Die Angaben sind noch ungeprüft und stammen vom Dienstkonto. Bevor daraus ein Pfad wird,
            // müssen Version (drei Zahlen) und Dateiname (festes Muster, kein Pfad) stimmen.
            if (!UpdatePlatform.IsValidVersion(info.Version) || info.File != Path.GetFileName(info.File)
                || order.File != info.File || !UpdatePlatform.Matches(env.Os, env.Arch, info.File, info.Version))
                throw new UpdateException("Die Datei passt nicht zu diesem System.");
        }
        catch (UpdateException e)
        {
            WriteResult(UpdateHelperPaths.LogFile(root, "unbekannt"), Rejected, $"Auftrag abgelehnt: {e.Message}");
            return Rejected;
        }

        // Ab hier ist die Version gültig (drei Zahlen) und taugt als Teil des Dateinamens.
        var log = UpdateHelperPaths.LogFile(root, info.Version);
        TryDelete(log);
        TryDelete(UpdateService.ExitFile(log));
        var work = Path.Combine(UpdateHelperPaths.WorkDir(root), info.File);
        try
        {
            var source = Path.Combine(dataDir, "updates", info.File);
            if (IsLink(source) || !File.Exists(source)) throw new UpdateException($"Setup-Datei {info.File} fehlt.");
            CopyLimited(source, work);
            UpdateSignature.Verify(work, order.Sig, env.Keys);
            if (!UpdatePlatform.IsNewer(env.Installed, info.Version))
                throw new UpdateException($"Version {info.Version} ist nicht neuer als die installierte Version {UpdatePlatform.Display(env.Installed)}.");
        }
        catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException)
        {
            TryDelete(work);
            WriteResult(log, Rejected, $"Update auf {info.Version} abgelehnt: {e.Message}");
            return Rejected;
        }

        Append(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Echtheit geprüft, installiere {info.File} (angestossen von {Clean(order.User)}).");
        int code;
        try { code = installer.Run(work, log); }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Append(log, $"Setup konnte nicht gestartet werden: {e.Message}");
            code = Rejected;
        }
        TryDelete(work);
        WriteResult(log, code, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Ende, Rückgabewert {code}.");
        return code;
    }

    /// <summary>Das Zertifikat steht in config.json, die der Dienst nicht schreiben kann; er kann nur um das Nachtragen bitten.</summary>
    private int FixCertificate()
    {
        var log = UpdateHelperPaths.CertificateLog(root);
        TryDelete(log);
        if (certificateFix is null) { Append(log, "Unter diesem System nicht nötig."); return 0; }
        try
        {
            Append(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {certificateFix()}");
            return 0;
        }
        catch (Exception e)
        {
            Append(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Fehler: {e.Message}");
            return Rejected;
        }
    }

    private void PrepareDirs()
    {
        var workDir = UpdateHelperPaths.WorkDir(root);
        var statusDir = UpdateHelperPaths.StatusDir(root);
        // Ein vorab angelegter Verweis (Junction, Symlink) würde Löschen und Installieren in einen fremden Ordner lenken.
        foreach (var d in new[] { root, workDir, statusDir })
            if (IsDirLink(d)) throw new UpdateException($"Der Ordner {d} ist ein Verweis. Bitte entfernen und das Setup erneut ausführen.");
        if (OperatingSystem.IsWindows()) ServiceAccount.PrepareHelperDir(root, new System.Security.Principal.SecurityIdentifier(ServiceAccount.Sid));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(statusDir);
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode open = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            File.SetUnixFileMode(root, open);
            File.SetUnixFileMode(statusDir, open);
            File.SetUnixFileMode(workDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        foreach (var f in Directory.GetFiles(workDir)) TryDelete(f);
    }

    /// <summary>Liest den Auftrag, aber nie über einen Verweis (Symlink, Junction) und nie mehr als 256 KB.</summary>
    private static string ReadOrder(string path)
    {
        if (IsLink(path)) throw new UpdateException("Der Auftrag ist ein Verweis.");
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (f.Length > MaxOrderBytes) throw new UpdateException("Der Auftrag ist zu gross.");
        using var r = new StreamReader(f);
        return r.ReadToEnd();
    }

    private static bool IsLink(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.LinkTarget is not null || (fi.Exists && fi.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch (IOException) { return true; }
    }

    private static bool IsDirLink(string path)
    {
        try
        {
            var di = new DirectoryInfo(path);
            return di.LinkTarget is not null || (di.Exists && di.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch (IOException) { return true; }
    }

    private static void CopyLimited(string source, string target)
    {
        using var s = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (s.Length > UpdateService.MaxSetupBytes) throw new UpdateException("Die Datei ist grösser als 1 GB.");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var t = new FileStream(target, options);
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = s.Read(buffer)) > 0)
        {
            total += n;
            if (total > UpdateService.MaxSetupBytes) throw new UpdateException("Die Datei ist grösser als 1 GB.");
            t.Write(buffer, 0, n);
        }
    }

    private static void WriteResult(string log, int code, string message)
    {
        Append(log, message);
        try
        {
            var exit = UpdateService.ExitFile(log);
            if (IsLink(exit)) return;
            File.WriteAllText(exit, code.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Append(string log, string line)
    {
        try
        {
            // Nie über einen Verweis schreiben: das Protokoll liegt in einem Ordner, den alle lesen.
            if (IsLink(log)) return;
            File.AppendAllText(log, line + System.Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string Clean(string? s) => new((s ?? "").Where(c => !char.IsControl(c)).Take(100).ToArray());

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Windows: msiexec ohne Oberfläche. Das MSI hält Dienst und Helfer an, ersetzt die Dateien und startet den Dienst neu.</summary>
public sealed class MsiInstallerRunner : IInstallerRunner
{
    public int Run(string setupPath, string logPath)
    {
        var setupLog = Path.ChangeExtension(logPath, ".msi.log");
        File.AppendAllText(logPath, $"Protokoll von msiexec: {setupLog}{Environment.NewLine}");
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "/i", setupPath, "/qn", "/norestart", "/l*v", setupLog }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("msiexec konnte nicht gestartet werden.");
        p.WaitForExit();
        return p.ExitCode;
    }
}

/// <summary>macOS: installer. Scheitert das Paket, nachdem es den Dienst angehalten hat, wird er wieder gestartet.</summary>
public sealed class PkgInstallerRunner : IInstallerRunner
{
    public int Run(string setupPath, string logPath)
    {
        var (code, output) = Exec("/usr/sbin/installer", "-pkg", setupPath, "-target", "/");
        File.AppendAllText(logPath, output + Environment.NewLine);
        if (code != 0)
        {
            var (_, again) = Exec("/bin/launchctl", "bootstrap", "system", UpdateHelperPaths.MacServicePlist);
            File.AppendAllText(logPath, again + Environment.NewLine);
        }
        return code;
    }

    private static (int Code, string Output) Exec(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{file} konnte nicht gestartet werden.");
        var stderr = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, (stdout + stderr.Result).Trim());
    }
}

/// <summary>
/// <c>ReleaseMaster updater</c>: unter Windows der Dienst «ReleaseMasterUpdate» (LocalSystem, Start bei Bedarf),
/// unter macOS der LaunchDaemon ch.releasemaster.updater (root). Arbeitet den Auftrag ab und beendet sich.
/// </summary>
public static class UpdateHelperCommand
{
    public static int Run(string[] args)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine("Der Update-Helfer braucht volle Rechte (LocalSystem bzw. root).");
            return 1;
        }
        var cfg = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables();
        var dataDir = cfg.Build()["DataDir"] ?? DataDir.Default;
        // Zusätzliche Schlüssel nur aus einer config.json, die vom Setup stammt, nie aus einer, die der Dienst angelegt hat.
        if (AppConfig.IsFromSetup(AppConfig.PathIn(dataDir))) AppConfig.AddTo(cfg, AppConfig.PathIn(dataDir));
        var env = new UpdateEnvironment(UpdatePlatform.CurrentOs, UpdatePlatform.CurrentArch,
            typeof(Db).Assembly.GetName().Version?.ToString() ?? "0.0.0", UpdateKeys.Trusted(cfg.Build()), "");
        IInstallerRunner runner = OperatingSystem.IsWindows() ? new MsiInstallerRunner() : new PkgInstallerRunner();
        var helper = new UpdateHelper(dataDir, UpdateHelperPaths.DefaultRoot, env, runner,
            OperatingSystem.IsWindows() ? () => OperatingSystem.IsWindows() ? FixWindowsCertificate(dataDir) : "" : null);

        if (OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
        {
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], ContentRootPath = AppContext.BaseDirectory });
            builder.Services.AddWindowsService(o => o.ServiceName = UpdateHelperPaths.WindowsServiceName);
            builder.Services.AddSingleton(helper);
            builder.Services.AddHostedService<HelperWorker>();
            builder.Build().Run();
            return 0;
        }
        return helper.Run() is 0 or 3010 ? 0 : 1;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string FixWindowsCertificate(string dataDir)
    {
        var result = ServiceAccount.GrantCertificate(dataDir, new System.Security.Principal.SecurityIdentifier(ServiceAccount.Sid));
        // Der Dienst lädt das Zertifikat nur beim Start.
        using var sc = new System.ServiceProcess.ServiceController(ServiceAccount.ServiceName);
        if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped)
        {
            sc.Stop();
            sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromMinutes(1));
        }
        sc.Start();
        return result + ", Dienst neu gestartet.";
    }

    /// <summary>Als Windows-Dienst: Auftrag abarbeiten, dann den Dienst beenden. Hält das MSI den Dienst an, läuft msiexec weiter.</summary>
    private sealed class HelperWorker(UpdateHelper helper, IHostApplicationLifetime life) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(() =>
        {
            try { helper.Run(); }
            finally { life.StopApplication(); }
        }, CancellationToken.None);
    }
}
