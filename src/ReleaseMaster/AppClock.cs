namespace ReleaseMaster;

/// <summary>
/// Eine Uhr für die ganze App. «Heute» und Ortszeit gelten in der Zeitzone aus Einstellungen › Allgemein
/// (Vorgabe Europe/Zurich), nicht in der Zeitzone des Servers: Ein Container läuft oft in UTC, dann wäre zwischen
/// Mitternacht und 1 Uhr (Sommer 2 Uhr) sonst noch gestern (Vorankündigung, Go-Live-Phase, Fristen).
/// Zeitstempel für Audit-Trail und Datenbank bleiben UTC.
/// </summary>
public static class AppClock
{
    public const string SettingKey = "General:TimeZone";
    public const string DefaultZone = "Europe/Zurich";

    private static TimeZoneInfo zone = Find(DefaultZone) ?? TimeZoneInfo.Local;

    /// <summary>Quelle der Zeit; Tests können eine eigene setzen.</summary>
    public static TimeProvider Provider { get; set; } = TimeProvider.System;

    public static TimeZoneInfo Zone => zone;

    public static DateTime UtcNow => Provider.GetUtcNow().UtcDateTime;

    /// <summary>Ortszeit in der eingestellten Zeitzone.</summary>
    public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(UtcNow, zone);

    public static DateOnly Today => DateOnly.FromDateTime(Now);

    /// <summary>Heute als «yyyy-MM-dd», wie Einführungsdaten gespeichert sind.</summary>
    public static string TodayIso => Today.ToString("yyyy-MM-dd");

    /// <summary>Zeitzone nach Kennung (IANA wie «Europe/Zurich» oder Windows wie «W. Europe Standard Time»), sonst null.</summary>
    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }

    /// <summary>Stellt die Zeitzone um. Unbekannte Kennungen ändern nichts und geben false zurück.</summary>
    public static bool Use(string? id)
    {
        if (Find(id) is not { } z) return false;
        zone = z;
        return true;
    }
}
