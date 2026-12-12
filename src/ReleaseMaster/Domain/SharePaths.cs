namespace ReleaseMaster.Domain;

/// <summary>
/// Netzwerkfreigaben (\\server\freigabe) als Ziel für Sicherung und Mail-Ablage. Greift der Dienst auf eine Freigabe zu,
/// meldet er sich dort mit dem Computerkonto an. Eine Adresse aus dem Web könnte diese Anmeldung an einen fremden Rechner
/// lenken (NTLM-Relay). Darum gelten Freigaben nur, wenn sie auf dem Server in config.json stehen
/// (<see cref="Key"/>), oder wenn die Einstellung schon vorher auf dieser Freigabe lag.
/// </summary>
public static class SharePaths
{
    public const string Key = "Network:AllowedShares";

    /// <summary>Wahr für \\server\freigabe, //server/freigabe, gemischte Trenner (/\) und NT-Pfade wie \??\UNC\…,
    /// die Windows ebenfalls als Netzwerkpfad öffnet.</summary>
    public static bool IsShare(string path)
    {
        var p = path.Replace('/', '\\');
        return p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal);
    }

    /// <summary>\\server\freigabe einer Adresse, klein geschrieben; leer, wenn keine gewöhnliche Freigabe.</summary>
    public static string Root(string path)
    {
        if (!IsShare(path)) return "";
        var parts = path.Replace('/', '\\').TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        // \\?\…, \\.\… und \??\… sind Gerätepfade, keine gewöhnlichen Freigaben.
        if (parts.Length < 2 || parts[0] is "?" or "." or "??") return "";
        return $@"\\{parts[0]}\{parts[1]}".ToLowerInvariant();
    }

    /// <summary>Fehlertext, wenn die Adresse eine nicht erlaubte Freigabe ist, sonst null.
    /// <paramref name="known"/>: bisherige Werte (Datenbank, config.json), deren Freigabe weiter gilt.</summary>
    public static string? Problem(string path, IConfiguration cfg, params string?[] known)
    {
        if (!IsShare(path)) return null;
        var root = Root(path);
        var allowed = (cfg[Key] ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(known.Where(k => !string.IsNullOrWhiteSpace(k))!).Select(k => Root(k!.Trim())).Where(r => r.Length > 0);
        if (root.Length > 0 && allowed.Contains(root)) return null;
        return $"Netzwerkfreigaben gelten nur, wenn sie auf dem Server in config.json unter «{Key}» eingetragen sind "
            + $"(z. B. \"{Key}\": \"\\\\\\\\server\\\\freigabe\"). So kann niemand über die Weboberfläche den Server bei einem fremden Rechner anmelden lassen.";
    }
}
