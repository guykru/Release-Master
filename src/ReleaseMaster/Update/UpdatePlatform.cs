using System.Runtime.InteropServices;

namespace ReleaseMaster.Update;

public static class UpdatePlatform
{
    public static string CurrentOs => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    public static string CurrentArch => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    public static bool Supported => CurrentOs is "windows" or "macos";

    private static Version? Parse(string v)
    {
        if (!Version.TryParse(v.Trim().TrimStart('v', 'V'), out var p)) return null;
        return new Version(p.Major, p.Minor, Math.Max(p.Build, 0), Math.Max(p.Revision, 0));
    }

    public static bool IsValidVersion(string v) => Parse(v) is not null;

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
        os is "windows" or "macos" && string.Equals(fileName, AssetName(os, arch, version), StringComparison.Ordinal);
}
