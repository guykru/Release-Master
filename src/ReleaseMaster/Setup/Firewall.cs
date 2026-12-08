using System.Diagnostics;

namespace ReleaseMaster.Setup;

/// <summary>Windows-Firewallregel für den Servermodus. Wird bei jeder Einrichtung neu gesetzt, damit sie zum Port passt.</summary>
public static class Firewall
{
    public const string RuleName = "Release Master";

    public static void Apply(bool isServer, int port)
    {
        if (!OperatingSystem.IsWindows()) return;
        Netsh($"advfirewall firewall delete rule name=\"{RuleName}\"", mustSucceed: false);
        if (isServer)
            Netsh($"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow protocol=TCP localport={port} profile=domain,private", mustSucceed: true);
    }

    private static void Netsh(string arguments, bool mustSucceed)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (mustSucceed && p.ExitCode != 0)
            throw new SetupException($"Firewallregel konnte nicht angelegt werden: {output.Trim()}");
    }
}
