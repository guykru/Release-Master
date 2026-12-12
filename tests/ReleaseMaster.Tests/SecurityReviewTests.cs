using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Auth;
using ReleaseMaster.Update;

namespace ReleaseMaster.Tests;

/// <summary>Zweiter Teil der unabhängigen Prüfung vom 8.12.2026; der erste steht in HardeningTests.cs.</summary>
public sealed class SecurityReviewApiTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Einstellung_ohne_Wert_gibt_400_statt_500()
    {
        var r = await app.Admin().PutAsync("/api/settings", new StringContent("{\"General:BaseUrl\":null}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }
}

public sealed class SecurityReviewTests
{
    [Fact]
    public void Automatisches_Update_nur_im_Zeitfenster_nach_der_Uhrzeit()
    {
        var s = new UpdateSettings(true, true, new TimeOnly(3, 0), "a/b", "");
        var day = new DateTime(2026, 12, 8);
        Assert.True(UpdateScheduler.InstallDue(s, day.AddHours(3), null, true, false));
        Assert.True(UpdateScheduler.InstallDue(s, day.AddHours(4).AddMinutes(59), null, true, false));
        // Tagsüber gefundene Version: nicht mitten in der Arbeitszeit installieren.
        Assert.False(UpdateScheduler.InstallDue(s, day.AddHours(10), null, true, false));
        // Fenster über Mitternacht.
        var late = s with { Time = new TimeOnly(23, 30) };
        Assert.True(UpdateScheduler.InstallDue(late, day.AddMinutes(45), null, true, false));
        Assert.False(UpdateScheduler.InstallDue(late, day.AddHours(2), null, true, false));
    }

    private static async Task<bool> BecomesAdmin(TempData d, Dictionary<string, string?> cfg, string login)
    {
        var loader = new RoleLoader(d.Db, new ConfigurationBuilder().AddInMemoryCollection(cfg).Build(), new AuthState(AuthModes.Windows));
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, login)], "Test"));
        return (await loader.TransformAsync(user)).IsInRole(Roles.Admin);
    }

    [Fact]
    public async Task Erster_Besucher_wird_nicht_Administrator_wenn_eine_Admin_Gruppe_festgelegt_ist()
    {
        using var d = new TempData();
        Assert.False(await BecomesAdmin(d, new() { ["Auth:AdminGroup"] = @"BANK\RM-Admins" }, @"BANK\irgendwer"));
    }

    [Fact]
    public async Task Ohne_Vorgabe_wird_der_erste_Besucher_weiterhin_Administrator()
    {
        using var d = new TempData();
        Assert.True(await BecomesAdmin(d, new(), @"BANK\erste"));
        Assert.False(await BecomesAdmin(d, new(), @"BANK\zweite"));
    }

    [Fact]
    public async Task Auf_einem_Server_wird_der_erste_Besucher_ohne_Vorgabe_nicht_Administrator()
    {
        // Im Container gibt es kein Setup, das eine Gruppe verlangt: Sonst wäre die erste Person der Domäne Administrator.
        using var d = new TempData();
        Assert.False(await BecomesAdmin(d, new() { ["Server:Mode"] = "Server" }, "erste@BANK.CH"));
        Assert.True(await BecomesAdmin(d, new() { ["Server:Mode"] = "Server", ["Auth:InitialAdmin"] = "chefin@BANK.CH" }, "chefin@BANK.CH"));
    }
}
