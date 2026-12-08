using System.Diagnostics;
using System.Security;

namespace ReleaseMaster.Update;

/// <summary>Windows: msiexec als eigener Prozess. Das MSI hält den Dienst an, ersetzt die Dateien und startet ihn neu.</summary>
public sealed class WindowsUpdateLauncher : IUpdateLauncher
{
    public void Launch(string setupPath, string logPath)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "/i", setupPath, "/qn", "/norestart", "/l*v", logPath }) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new UpdateException("msiexec konnte nicht gestartet werden.");
        // Schlägt das Setup fehl, läuft dieser Dienst weiter und meldet den Fehler sofort statt nach der Wartezeit.
        _ = Task.Run(async () =>
        {
            using (p) await p.WaitForExitAsync();
            try { File.WriteAllText(UpdateService.ExitFile(logPath), p.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            catch (IOException) { }
        });
    }
}

/// <summary>
/// macOS: Ein Kindprozess würde mit dem Dienst beendet (das Paket hält ihn im preinstall an). Deshalb startet ein
/// eigener, einmaliger LaunchDaemon das Paket und entfernt sich danach selbst.
/// </summary>
public sealed class MacUpdateLauncher : IUpdateLauncher
{
    public const string Label = "ch.releasemaster.update";

    public void Launch(string setupPath, string logPath)
    {
        var dir = Path.GetDirectoryName(setupPath)!;
        var script = Path.Combine(dir, "run-update.sh");
        File.WriteAllText(script, $$"""
            #!/bin/sh
            # Von Release Master angelegt: installiert das geprüfte Update und entfernt diesen Auftrag danach.
            echo "$(date) Installation von $1" >> "$2"
            /usr/sbin/installer -pkg "$1" -target / >> "$2" 2>&1
            rc=$?
            echo "$(date) Ende, Rückgabewert $rc" >> "$2"
            echo "$rc" > "$2.exit"
            # Das Paket hält den Dienst vor der Installation an. Scheitert sie, läuft er sonst nicht mehr.
            if [ "$rc" -ne 0 ]; then /bin/launchctl bootstrap system /Library/LaunchDaemons/ch.releasemaster.service.plist 2>> "$2"; fi
            /bin/launchctl bootout system/{{Label}} 2>/dev/null
            """.Replace("\r\n", "\n"));
        var plist = Path.Combine(dir, Label + ".plist");
        File.WriteAllText(plist, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>{Label}</string>
              <key>ProgramArguments</key>
              <array><string>/bin/sh</string><string>{SecurityElement.Escape(script)}</string><string>{SecurityElement.Escape(setupPath)}</string><string>{SecurityElement.Escape(logPath)}</string></array>
              <key>RunAtLoad</key><true/>
            </dict>
            </plist>
            """);
        Run("/bin/launchctl", "bootout", "system/" + Label);
        if (Run("/bin/launchctl", "bootstrap", "system", plist) is var (code, output) && code != 0)
            throw new UpdateException($"launchctl bootstrap meldet {code}: {output}");
    }

    private static (int Code, string Output) Run(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        return p.WaitForExit(30_000) ? (p.ExitCode, output.Trim()) : (-1, "keine Antwort nach 30 Sekunden");
    }
}

public sealed class UnsupportedUpdateLauncher : IUpdateLauncher
{
    public void Launch(string setupPath, string logPath) => throw new UpdateException("Updates aus der App gibt es nur unter Windows und macOS.");
}

public static class UpdateHttp
{
    /// <summary>HttpClient für GitHub; mit Proxy aus den Einstellungen, sonst dem des Systems.</summary>
    public static HttpClient Create(string? proxy)
    {
        var h = new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        if (!string.IsNullOrWhiteSpace(proxy)) { h.Proxy = new System.Net.WebProxy(proxy); h.UseProxy = true; }
        return new HttpClient(h) { Timeout = TimeSpan.FromMinutes(30) };
    }
}
