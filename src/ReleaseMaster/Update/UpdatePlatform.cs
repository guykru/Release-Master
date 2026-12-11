using System.Runtime.InteropServices;

namespace ReleaseMaster.Update;

public static class UpdatePlatform
{
    public static string CurrentOs => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    public static string CurrentArch => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    public static bool Supported => CurrentOs is "windows" or "macos";

    /// <summary>Läuft im Container (die offiziellen .NET-Images setzen DOTNET_RUNNING_IN_CONTAINER).</summary>
    public static bool InContainer => string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Warum es hier kein Update aus der App gibt.</summary>
    public static string UnsupportedMessage => InContainer
        ? "Im Container wird nicht aus der App aktualisiert: Bitte das neue Image beziehen (docker compose pull, dann docker compose up -d)."
        : "Updates aus der App gibt es nur unter Windows und macOS.";

    private static Version? Parse(string v)
    {
        v = v.Trim().TrimStart('v', 'V');
        if (!System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{1,9}\.\d{1,9}\.\d{1,9}(\.\d{1,9})?$")) return null;
        if (!Version.TryParse(v, out var p)) return null;
        return new Version(p.Major, p.Minor, Math.Max(p.Build, 0), Math.Max(p.Revision, 0));
    }

    /// <summary>Genau drei Zahlen (wie in Tags und Dateinamen), z. B. 1.2.3.</summary>
    public static bool IsValidVersion(string v) => System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{1,9}\.\d{1,9}\.\d{1,9}$");

    /// <summary>Version mit drei Stellen für die Anzeige, z. B. 0.1.142.</summary>
    public static string Display(string v) => Parse(v) is { } p ? $"{p.Major}.{p.Minor}.{p.Build}" : v;

    public static bool IsNewer(string installed, string offered)
    {
        var a = Parse(installed);
        var b = Parse(offered);
        return a is not null && b is not null && b > a;
    }

    public static string AssetName(string os, string arch, string version) => os switch
    {
        "windows" => $"ReleaseMaster-{version}.msi",
        "macos" => $"ReleaseMaster-{version}-osx-{arch}.pkg",
        _ => throw new UpdateException("Updates gibt es nur für Windows und macOS."),
    };

    public static bool Matches(string os, string arch, string fileName, string version) =>
        os is "windows" or "macos" && IsValidVersion(version)
        && string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal)
        && string.Equals(fileName, AssetName(os, arch, version), StringComparison.Ordinal);
}
