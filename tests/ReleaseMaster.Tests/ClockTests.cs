using System.Net;
using System.Net.Http.Json;

namespace ReleaseMaster.Tests;

/// <summary>«Heute» gilt in der eingestellten Zeitzone, nicht in der des Servers; die Tests haben eine feste Uhr.</summary>
public sealed class ClockTests
{
    [Fact]
    public void Tests_laufen_am_15_Dezember_2026_in_Zuerich()
    {
        Assert.Equal(new DateOnly(2026, 12, 15), AppClock.Today);
        Assert.Equal("2026-12-15", AppClock.TodayIso);
        // 07:00 UTC ist im Winter 08:00 in Zürich, unabhängig von der Zeitzone des Rechners, auf dem die Tests laufen.
        Assert.Equal(TimeSpan.FromHours(1), AppClock.Zone.GetUtcOffset(TestClock.Start.UtcDateTime));
        Assert.InRange(AppClock.Now.Hour, 8, 11);
    }

    [Theory]
    [InlineData("Europe/Zurich")]
    [InlineData(" Europe/Zurich ")]
    public void Bekannte_Zeitzone_wird_gefunden(string id) => Assert.NotNull(AppClock.Find(id));

    [Theory]
    [InlineData("")]
    [InlineData("Mars/Olympus")]
    public void Unbekannte_Zeitzone_aendert_nichts(string id)
    {
        var before = AppClock.Zone;
        Assert.False(AppClock.Use(id));
        Assert.Same(before, AppClock.Zone);
    }

    [Fact]
    public async Task Einstellung_mit_unbekannter_Zeitzone_wird_abgelehnt()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var r = await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [AppClock.SettingKey] = "Mars/Olympus" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Zeitzone", await r.Content.ReadAsStringAsync());
        // Der gespeicherte Wert darf unverändert wieder gesendet werden, auch wo das System ihn nicht kennt.
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [AppClock.SettingKey] = AppClock.DefaultZone })).EnsureSuccessStatusCode();
    }
}
