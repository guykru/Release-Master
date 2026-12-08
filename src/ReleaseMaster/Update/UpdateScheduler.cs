using System.Globalization;

namespace ReleaseMaster.Update;

/// <summary>Schliesst Updates nach dem Neustart ab, sucht täglich nach neuen Versionen und installiert sie auf Wunsch nachts.</summary>
public sealed class UpdateScheduler(UpdateService svc, Db db, ILogger<UpdateScheduler> log) : BackgroundService
{
    public const string AutoUser = "System (automatisches Update)";
    private const string AutoAttemptKey = "update_auto_attempt";

    public static bool CheckDue(UpdateSettings s, DateTime nowUtc, DateTime? checkedUtc) =>
        s.Check && (checkedUtc is null || nowUtc - checkedUtc.Value >= TimeSpan.FromHours(24));

    /// <summary>Wie lange nach der eingestellten Uhrzeit noch installiert wird. Danach wartet das Update bis zum nächsten Tag.</summary>
    public static readonly TimeSpan InstallWindow = TimeSpan.FromHours(2);

    /// <summary>
    /// Höchstens ein Versuch pro Tag, und nur im Zeitfenster ab der eingestellten Uhrzeit. Ohne das Fenster würde eine
    /// tagsüber gefundene Version sofort installiert und der Dienst mitten in der Arbeitszeit neu gestartet.
    /// </summary>
    public static bool InstallDue(UpdateSettings s, DateTime nowLocal, DateTime? lastAttemptLocal, bool available, bool pending) =>
        s.AutoInstall && available && !pending
        && TimeOnly.FromDateTime(nowLocal).IsBetween(s.Time, s.Time.Add(InstallWindow))
        && (lastAttemptLocal is null || lastAttemptLocal.Value.Date < nowLocal.Date);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                svc.CompletePending(DateTime.UtcNow);
                var s = UpdateSettings.Load(db, svc.Environment.Repository);
                var status = svc.Status();
                if (CheckDue(s, DateTime.UtcNow, status.CheckedUtc))
                {
                    status = await svc.CheckAsync(stop);
                    log.LogInformation("Update-Suche: {Message}", status.Message);
                }
                var now = DateTime.Now;
                if (InstallDue(s, now, Meta(AutoAttemptKey), status.Available, svc.Pending() is not null))
                {
                    db.Write(tx => tx.Exec("INSERT INTO meta(key, value) VALUES($a,$b) ON CONFLICT(key) DO UPDATE SET value=excluded.value", AutoAttemptKey, now.ToString("o")));
                    try { await svc.InstallLatestAsync(AutoUser, stop); }
                    catch (UpdateException e) { log.LogError("Automatisches Update abgelehnt: {Message}", e.Message); }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Update-Prüfung fehlgeschlagen");
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    private DateTime? Meta(string key) =>
        db.Query("SELECT value FROM meta WHERE key=$a", r => r.GetString(0), key).FirstOrDefault() is { } v
        && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;
}
