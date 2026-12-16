using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Tests;

/// <summary>Zwei-Faktor-Anmeldung für eigene Benutzer (Authenticator-App und Wiederherstellungscodes).</summary>
public sealed class TotpTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Schaltet Zwei-Faktor für die angemeldete Person ein. Gibt Schlüssel und Wiederherstellungscodes zurück.</summary>
    private static async Task<(string Secret, string[] Recovery)> Enable(HttpClient c)
    {
        var setup = await Json(await c.PostAsJsonAsync("/api/auth/totp/setup", new { password = AppFactory.Password }));
        var secret = setup.GetProperty("secret").GetString()!.Replace(" ", "");
        var code = Totp.Code(secret, Totp.Step(AppClock.UtcNow));
        var on = await Json(await c.PostAsJsonAsync("/api/auth/totp/enable", new { code }));
        return (secret, on.GetProperty("recovery").EnumerateArray().Select(x => x.GetString()!).ToArray());
    }

    /// <summary>Ein Code, der noch nicht verwendet wurde: Jeder Zeitschritt gilt nur einmal, darum hier den Merker zurücksetzen.</summary>
    private static string FreshCode(AppFactory app, string login, string secret)
    {
        app.Sql($"UPDATE users SET totp_last=0 WHERE login='{login}'");
        return Totp.Code(secret, Totp.Step(AppClock.UtcNow));
    }

    private static Task<HttpResponseMessage> Login(HttpClient c, string login, string? code = null) =>
        c.PostAsJsonAsync("/api/auth/login", new { login, password = AppFactory.Password, code });

    [Fact]
    public void Codes_stimmen_mit_RFC_6238_ueberein()
    {
        // Testvektoren aus RFC 6238 (SHA-1), auf 6 Ziffern gekürzt.
        var secret = Totp.Base32(Encoding.ASCII.GetBytes("12345678901234567890"));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", secret);
        Assert.Equal("287082", Totp.Code(secret, 59 / 30));
        Assert.Equal("081804", Totp.Code(secret, 1111111109 / 30));
        Assert.Equal("050471", Totp.Code(secret, 1111111111 / 30));
        Assert.Equal("005924", Totp.Code(secret, 1234567890 / 30));
        Assert.Equal("279037", Totp.Code(secret, 2000000000 / 30));
        Assert.Equal(Encoding.ASCII.GetBytes("12345678901234567890"), Totp.FromBase32(secret));
        // Ein Schritt Toleranz, aber kein Schritt, der schon verwendet wurde.
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111109);
        Assert.Equal(1111111109 / 30, Totp.Match(secret, "081804", now, 0));
        Assert.Equal(1111111109 / 30 - 1, Totp.Match(secret, Totp.Code(secret, 1111111109 / 30 - 1), now, 0));
        Assert.Null(Totp.Match(secret, Totp.Code(secret, 1111111109 / 30 - 2), now, 0));
        Assert.Null(Totp.Match(secret, "081804", now, 1111111109 / 30));
        Assert.Null(Totp.Match(secret, "12345", now, 0));
    }

    [Fact]
    public async Task Einschalten_und_mit_Code_anmelden()
    {
        using var app = new AppFactory();
        var tina = app.As("tina", "Autor");
        var off = await Json(await tina.GetAsync("/api/auth/totp"));
        Assert.True(off.GetProperty("available").GetBoolean());
        Assert.False(off.GetProperty("enabled").GetBoolean());

        // Ohne richtiges Passwort kein Schlüssel.
        Assert.Equal(HttpStatusCode.Forbidden, (await tina.PostAsJsonAsync("/api/auth/totp/setup", new { password = "falsch-falsch-falsch" })).StatusCode);
        var setup = await Json(await tina.PostAsJsonAsync("/api/auth/totp/setup", new { password = AppFactory.Password }));
        Assert.StartsWith("data:image/png;base64,", setup.GetProperty("qr").GetString());
        Assert.StartsWith("otpauth://totp/", setup.GetProperty("uri").GetString());
        var secret = setup.GetProperty("secret").GetString()!.Replace(" ", "");
        // Falscher erster Code: noch nicht eingeschaltet.
        Assert.Equal(HttpStatusCode.BadRequest, (await tina.PostAsJsonAsync("/api/auth/totp/enable", new { code = "000000" == Totp.Code(secret, Totp.Step(AppClock.UtcNow)) ? "111111" : "000000" })).StatusCode);
        Assert.False((await Json(await tina.GetAsync("/api/auth/totp"))).GetProperty("enabled").GetBoolean());
        var on = await Json(await tina.PostAsJsonAsync("/api/auth/totp/enable", new { code = Totp.Code(secret, Totp.Step(AppClock.UtcNow)) }));
        var recovery = on.GetProperty("recovery").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(10, recovery.Length);
        Assert.All(recovery, r => Assert.Matches("^[A-Z2-9]{5}-[A-Z2-9]{5}$", r));
        // Diese Sitzung bleibt, Schlüssel und Codes liegen nie im Klartext in der Datenbank.
        Assert.True((await Json(await tina.GetAsync("/api/auth/totp"))).GetProperty("enabled").GetBoolean());
        Assert.DoesNotContain(secret, app.Strings("SELECT totp_secret FROM users WHERE login='tina'").Single());
        Assert.DoesNotContain(recovery[0].Replace("-", ""), app.Strings("SELECT totp_recovery FROM users WHERE login='tina'").Single());
        Assert.Contains(app.Strings("SELECT action FROM audit"), a => a == "Zwei-Faktor eingeschaltet");

        // Passwort allein meldet nicht an: Die Seite fragt nach dem Code.
        var c = app.CreateClient();
        var first = await Json(await Login(c, "tina"));
        Assert.True(first.GetProperty("needCode").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(c, "tina", "000000" == Totp.Code(secret, Totp.Step(AppClock.UtcNow) + 1) ? "111111" : "000000")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);

        // Mit dem nächsten Code klappt es; derselbe Code ein zweites Mal nicht.
        var next = Totp.Code(secret, Totp.Step(AppClock.UtcNow) + 1);
        Assert.Equal(HttpStatusCode.OK, (await Login(c, "tina", next)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(app.CreateClient(), "tina", next)).StatusCode);

        // Wiederherstellungscode: gilt einmal, auch klein und ohne Bindestrich.
        var d = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(d, "tina", recovery[0].Replace("-", "").ToLowerInvariant())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(app.CreateClient(), "tina", recovery[0])).StatusCode);
        Assert.Equal(9, (await Json(await d.GetAsync("/api/auth/totp"))).GetProperty("recoveryLeft").GetInt32());
        Assert.Contains(app.Strings("SELECT detail FROM audit WHERE action='Angemeldet'"), x => x.Contains("Wiederherstellungscode, noch 9"));
    }

    [Fact]
    public async Task Ausschalten_und_neue_Codes_brauchen_Passwort_und_Code()
    {
        using var app = new AppFactory();
        var uwe = app.As("uwe", "Autor");
        var (secret, recovery) = await Enable(uwe);

        // Ohne Code oder mit falschem Passwort bleibt es an.
        Assert.Equal(HttpStatusCode.BadRequest, (await uwe.PostAsJsonAsync("/api/auth/totp/disable", new { password = AppFactory.Password, code = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await uwe.PostAsJsonAsync("/api/auth/totp/disable", new { password = "falsch-falsch-falsch", code = FreshCode(app, "uwe", secret) })).StatusCode);

        var fresh = await Json(await uwe.PostAsJsonAsync("/api/auth/totp/recovery", new { password = AppFactory.Password, code = recovery[1] }));
        var neu = fresh.GetProperty("recovery").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(10, neu.Length);
        // Die alten Codes gelten nicht mehr.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(app.CreateClient(), "uwe", recovery[2])).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await uwe.PostAsJsonAsync("/api/auth/totp/disable", new { password = AppFactory.Password, code = FreshCode(app, "uwe", secret) })).StatusCode);
        Assert.False((await Json(await uwe.GetAsync("/api/auth/totp"))).GetProperty("enabled").GetBoolean());
        Assert.Equal("", app.Strings("SELECT totp_secret FROM users WHERE login='uwe'").Single());
        Assert.Equal("", app.Strings("SELECT totp_recovery FROM users WHERE login='uwe'").Single());
        // Wieder nur mit Passwort.
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(c, "uwe")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Administrator_setzt_zurueck_bei_Administratoren_mit_zweiter_Person()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var vera = app.As("vera", "Autor");
        var zweit = app.As("zweit", "Administrator");
        var dritt = app.As("dritt", "Administrator");
        await Enable(vera);
        await Enable(zweit);
        var users = (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().ToList();
        long Id(string login) => users.Single(u => u.GetProperty("login").GetString() == login).GetProperty("id").GetInt64();
        Assert.True(users.Single(u => u.GetProperty("login").GetString() == "vera").GetProperty("totp").GetBoolean());

        // Nicht für sich selbst, nicht ohne Administratorrolle.
        Assert.Equal(HttpStatusCode.Conflict, (await zweit.PostAsync($"/api/users/{Id("zweit")}/totp-reset", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vera.PostAsync($"/api/users/{Id("zweit")}/totp-reset", null)).StatusCode);

        // Autorin: sofort, ihre Sitzung endet.
        var r = await Json(await admin.PostAsync($"/api/users/{Id("vera")}/totp-reset", null));
        Assert.False(r.GetProperty("pending").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await vera.GetAsync("/api/auth/me")).StatusCode);
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(c, "vera")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/auth/me")).StatusCode);

        // Administrator: wartet auf eine dritte Person; die beantragende und die betroffene bestätigen nicht.
        var p = await Json(await admin.PostAsync($"/api/users/{Id("zweit")}/totp-reset", null));
        Assert.True(p.GetProperty("pending").GetBoolean());
        Assert.True(Totp.Enabled(app.OpenDb(), "zweit"));
        var confirm = new { roles = Array.Empty<string>(), change = PendingChanges.Totp };
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/users/{Id("zweit")}/confirm", confirm)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await zweit.PostAsJsonAsync($"/api/users/{Id("zweit")}/confirm", confirm)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await dritt.PostAsJsonAsync($"/api/users/{Id("zweit")}/confirm", confirm)).StatusCode);
        Assert.False(Totp.Enabled(app.OpenDb(), "zweit"));
        Assert.Contains(app.Strings("SELECT detail FROM audit WHERE action='Änderung bestätigt'"), x => x.Contains("Zwei-Faktor zurücksetzen"));
    }

    [Fact]
    public async Task Neues_Passwort_ueber_Einmal_Code_meldet_mit_Zwei_Faktor_nicht_an()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var wim = app.As("wim", "Autor");
        var (secret, _) = await Enable(wim);
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().PostAsJsonAsync("/api/auth/forgot", new { login = "wim" })).StatusCode);
        var req = (await admin.GetFromJsonAsync<JsonElement>("/api/password-resets")).EnumerateArray().Single();
        var code = (await Json(await admin.PostAsync($"/api/password-resets/{req.GetProperty("id").GetInt64()}/code", null))).GetProperty("code").GetString();
        var c = app.CreateClient();
        var r = await Json(await c.PostAsJsonAsync("/api/auth/reset", new { login = "wim", code, @new = "ganz-neues-passwort-42" }));
        Assert.True(r.GetProperty("login").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // Anmelden geht mit neuem Passwort und Code.
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login", new { login = "wim", password = "ganz-neues-passwort-42", code = FreshCode(app, "wim", secret) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Schluessel_eines_fremden_Servers_ist_unlesbar_Wiederherstellungscode_hilft()
    {
        using var app = new AppFactory();
        var xaver = app.As("xaver", "Autor");
        var (secret, recovery) = await Enable(xaver);
        // Schlüssel aus einer Sicherung eines anderen Servers: nicht lesbar. Dann helfen Wiederherstellungscodes.
        app.Sql("UPDATE users SET totp_secret='CfDJ8-fremd' WHERE login='xaver'");
        var bad = await Login(app.CreateClient(), "xaver", FreshCode(app, "xaver", secret));
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        Assert.Contains("nicht lesbar", await bad.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await Login(app.CreateClient(), "xaver", recovery[0])).StatusCode);
    }
}
