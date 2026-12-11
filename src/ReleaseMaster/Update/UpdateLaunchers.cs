using System.ComponentModel;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text.Json;
using ReleaseMaster.Backup;

namespace ReleaseMaster.Update;

/// <summary>
/// Übergibt das geprüfte Setup an den Update-Helfer, der mit vollen Rechten installiert. Der Auftrag wird zuerst
/// daneben geschrieben und dann in den Auftragsordner verschoben, damit der Helfer nie eine halbe Datei liest.
/// </summary>
public sealed class HelperLauncher(string dataDir, string helperRoot, Action trigger) : IUpdateLauncher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string LogPath(string version) => UpdateHelperPaths.LogFile(helperRoot, version);

    public void Launch(string setupPath, string sigJson, string user)
    {
        var dir = UpdateHelperPaths.OrderDir(dataDir);
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(Path.GetDirectoryName(setupPath)!, "auftrag.tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(new UpdateOrder(Path.GetFileName(setupPath), sigJson, user), Json));
        File.Move(tmp, UpdateHelperPaths.OrderFile(dataDir), overwrite: true);
        try { trigger(); }
        catch
        {
            Backups.TryDelete(UpdateHelperPaths.OrderFile(dataDir));
            throw;
        }
    }

    /// <summary>
    /// Bittet den Helfer, das Leserecht auf das eingetragene Zertifikat nachzutragen. Höchstens einmal pro Stunde,
    /// damit ein dauerhaft fehlender Schlüssel nicht zu einem Neustart nach dem anderen führt.
    /// </summary>
    public bool RequestCertificateFix(DateTime nowUtc)
    {
        var last = new FileInfo(UpdateHelperPaths.CertificateLog(helperRoot));
        if (last.Exists && nowUtc - last.LastWriteTimeUtc < TimeSpan.FromHours(1)) return false;
        if (File.Exists(UpdateHelperPaths.OrderFile(dataDir))) return false;
        Directory.CreateDirectory(UpdateHelperPaths.OrderDir(dataDir));
        var tmp = Path.Combine(dataDir, "auftrag.tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(new UpdateOrder("", "", "System", UpdateOrder.Certificate), Json));
        File.Move(tmp, UpdateHelperPaths.OrderFile(dataDir), overwrite: true);
        trigger();
        return true;
    }

    /// <summary>Windows: den Helfer-Dienst starten. Läuft er schon, holt er den Auftrag selbst ab.</summary>
    [SupportedOSPlatform("windows")]
    public static void StartWindowsHelper()
    {
        using var sc = new ServiceController(UpdateHelperPaths.WindowsServiceName);
        try { sc.Start(); }
        catch (InvalidOperationException e) when (e.InnerException is Win32Exception { NativeErrorCode: 1056 }) { }
        catch (InvalidOperationException e)
        {
            throw new UpdateException($"Der Dienst «{UpdateHelperPaths.WindowsServiceName}» lässt sich nicht starten: {e.InnerException?.Message ?? e.Message}");
        }
    }

    /// <summary>macOS: launchd startet den Helfer selbst, sobald der Auftragsordner nicht leer ist.</summary>
    public static void NoTrigger() { }
}

public sealed class UnsupportedUpdateLauncher : IUpdateLauncher
{
    public string LogPath(string version) => "";
    public void Launch(string setupPath, string sigJson, string user) => throw new UpdateException(UpdatePlatform.UnsupportedMessage);
}

public static class UpdateHttp
{
    /// <summary>HttpClient für GitHub; mit Proxy aus den Einstellungen, sonst dem des Systems.
    /// Weiterleitungen folgt der UpdateService selbst, damit der Lese-Token nie an ein Weiterleitungsziel geht.</summary>
    public static HttpClient Create(string? proxy)
    {
        var h = new SocketsHttpHandler { AllowAutoRedirect = false };
        if (!string.IsNullOrWhiteSpace(proxy)) { h.Proxy = new System.Net.WebProxy(proxy); h.UseProxy = true; }
        return new HttpClient(h) { Timeout = TimeSpan.FromMinutes(30) };
    }
}
