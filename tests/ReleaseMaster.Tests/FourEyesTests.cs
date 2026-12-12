using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReleaseMaster.Auth;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

/// <summary>Zweite Prüfrunde vom 8.12.2026: Vier-Augen-Prinzip bei Administratoren, Sitzungen, Sichtbarkeit.</summary>
public sealed class FourEyesTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<JsonElement> UserRow(HttpClient admin, string login) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().Single(x => x.GetProperty("login").GetString() == login);

    private async Task<long> Uid(HttpClient admin, string login) => (await UserRow(admin, login)).GetProperty("id").GetInt64();

    [Fact]
    public async Task Anderen_Administrator_sperren_braucht_eine_zweite_Person()
    {
        var admin = app.Admin();
        var b = app.As("b-admin", "Administrator");
        var uid = await Uid(admin, "b-admin");
        var r = await admin.PutAsJsonAsync($"/api/users/{uid}", new { roles = new[] { "Administrator" }, active = false });
        Assert.Equal(PendingChanges.Deactivate, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingChange").GetString());
        // Bis zur Bestätigung bleibt alles wie es war: b ist aktiv, und admin ist nicht «allein».
        Assert.True((await UserRow(admin, "b-admin")).GetProperty("active").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync($"/api/users/{uid}/confirm", null)).StatusCode);
        var neu = await admin.PostAsJsonAsync("/api/users", new { login = "c-neu", roles = new[] { "Administrator" }, password = AppFactory.Password });
        Assert.Equal(1, (await neu.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetArrayLength());
        // Eine dritte administrierende Person bestätigt: jetzt ist b gesperrt und seine Sitzung beendet.
        var c = app.As("c-admin", "Administrator");
        Assert.Equal(HttpStatusCode.OK, (await Flow.ConfirmUser(c, uid)).StatusCode);
        Assert.False((await UserRow(admin, "b-admin")).GetProperty("active").GetBoolean());
        Assert.NotEqual(HttpStatusCode.OK, (await b.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Administratorrolle_entziehen_wartet_und_laesst_sich_verwerfen()
    {
        var admin = app.Admin();
        var d = app.As("d-admin", "Administrator", "Autor");
        var uid = await Uid(admin, "d-admin");
        await admin.PutAsJsonAsync($"/api/users/{uid}", new { roles = new[] { "Autor" }, active = true });
        var row = await UserRow(admin, "d-admin");
        Assert.Contains("Administrator", row.GetProperty("roles").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(PendingChanges.RemoveAdmin, row.GetProperty("pendingChange").GetString());
        // Die betroffene Person darf den Antrag verwerfen.
        Assert.Equal(HttpStatusCode.OK, (await d.PostAsync($"/api/users/{uid}/reject", null)).StatusCode);
        Assert.Equal("", (await UserRow(admin, "d-admin")).GetProperty("pendingChange").GetString());
    }

    [Fact]
    public async Task Passwort_eines_anderen_Administrators_setzt_niemand_allein()
    {
        var admin = app.Admin();
        app.As("e-admin", "Administrator");
        var uid = await Uid(admin, "e-admin");
        var r = await admin.PostAsJsonAsync($"/api/users/{uid}/password", new { @new = "ganz-neues-passwort-1" });
        Assert.True((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pending").GetBoolean());
        // Das alte Passwort gilt weiter, das neue noch nicht.
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { login = "e-admin", password = "ganz-neues-passwort-1" })).StatusCode);
        var e = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await e.PostAsJsonAsync("/api/auth/login", new { login = "e-admin", password = AppFactory.Password })).StatusCode);
        // Die betroffene Person bestätigt nicht selbst (die beantragende kennt das Passwort), eine dritte schon: jetzt gilt das neue.
        Assert.Equal(HttpStatusCode.Forbidden, (await Flow.ConfirmUser(e, uid)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Flow.ConfirmUser(app.As("e-dritte", "Administrator"), uid)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { login = "e-admin", password = "ganz-neues-passwort-1" })).StatusCode);
    }

    [Fact]
    public async Task Abmelden_macht_auch_ein_kopiertes_Cookie_ungueltig()
    {
        app.As("f-leser", "Leser");
        var raw = app.CreateDefaultClient();
        var login = await raw.PostAsJsonAsync("/api/auth/login", new { login = "f-leser", password = AppFactory.Password });
        var cookie = login.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        HttpRequestMessage Req(HttpMethod m, string url) { var q = new HttpRequestMessage(m, url); q.Headers.Add("Cookie", cookie); return q; }
        Assert.Equal(HttpStatusCode.OK, (await raw.SendAsync(Req(HttpMethod.Get, "/api/auth/me"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await raw.SendAsync(Req(HttpMethod.Post, "/api/auth/logout"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await raw.SendAsync(Req(HttpMethod.Get, "/api/auth/me"))).StatusCode);
    }

    [Fact]
    public async Task Passwortwechsel_beendet_andere_Sitzungen_aber_nicht_die_eigene()
    {
        var one = app.As("g-autor", "Autor");
        var two = app.CreateClient();
        await two.PostAsJsonAsync("/api/auth/login", new { login = "g-autor", password = AppFactory.Password });
        var r = await one.PostAsJsonAsync("/api/auth/password", new { current = AppFactory.Password, @new = "noch-ein-langes-passwort" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await one.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await two.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Audit_Trail_und_Empfaenger_sind_nichts_fuer_Leser()
    {
        var rid = await Flow.Release(app.Admin(), "Sichtbarkeit");
        var leser = app.As("h-leser", "Leser");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.GetAsync("/api/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.GetAsync("/api/audit/verify")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.GetAsync($"/api/releases/{rid}/recipients")).StatusCode);
        var autor = app.As("h-autor", "Autor");
        Assert.Equal(HttpStatusCode.Forbidden, (await autor.GetAsync("/api/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await autor.GetAsync($"/api/releases/{rid}/recipients")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.As("h-pruefer", "Prüfer").GetAsync("/api/audit")).StatusCode);
    }

    [Fact]
    public async Task Bearbeiten_hebt_die_Freigabe_des_Eintrags_auf()
    {
        var admin = app.Admin();
        var rid = await Flow.Release(admin, "Nachträglich geändert");
        var eid = await Flow.Entry(admin, rid);
        (await admin.PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "In Prüfung" })).EnsureSuccessStatusCode();
        (await app.As("i-pruefer", "Prüfer").PostAsJsonAsync($"/api/entries/{eid}/move", new { status = "Freigegeben" })).EnsureSuccessStatusCode();
        var e = await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}");
        var r = await admin.PutAsJsonAsync($"/api/entries/{eid}", new { category = "Sicherheit", title = "Etwas ganz anderes", rev = e.GetProperty("rev").GetInt64() });
        Assert.Equal("In Prüfung", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        Assert.Equal("In Prüfung", (await admin.GetFromJsonAsync<JsonElement>($"/api/entries/{eid}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Zweite_Freigabe_ohne_Aenderung_erzeugt_keine_weitere_Fassung()
    {
        var (rid, approver) = await Flow.SealedRelease(app, "Doppelklick");
        var again = await approver.PostAsJsonAsync($"/api/releases/{rid}/approve", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var release = await app.Admin().GetFromJsonAsync<JsonElement>($"/api/releases/{rid}");
        Assert.Equal(1, release.GetProperty("seals").GetArrayLength());
    }

    [Fact]
    public async Task Empfaengerlink_laeuft_nach_90_Tagen_ab()
    {
        var (rid, approver) = await Flow.SealedRelease(app, "Alter Link");
        var admin = app.Admin();
        (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "Eva", email = "eva@musterbank.example", audience = "fach" })).EnsureSuccessStatusCode();
        var sent = await (await admin.PostAsync($"/api/releases/{rid}/send", null)).Content.ReadFromJsonAsync<JsonElement>();
        var token = sent.GetProperty("links")[0].GetProperty("url").GetString()!.Split('#')[1];
        async Task<HttpStatusCode> Open() { var q = new HttpRequestMessage(HttpMethod.Get, "/api/public/recipient"); q.Headers.Add("X-Access-Token", token); return (await app.CreateClient().SendAsync(q)).StatusCode; }
        Assert.Equal(HttpStatusCode.OK, await Open());
        app.Sql($"UPDATE recipients SET token_at='{DateTime.UtcNow.AddDays(-91):o}' WHERE release_id={rid}");
        Assert.Equal(HttpStatusCode.Unauthorized, await Open());
    }

    [Fact]
    public async Task Anmeldeart_wechseln_ohne_noetige_Angaben_wird_abgelehnt()
    {
        var admin = app.Admin();
        var r = await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:Mode"] = "Windows", ["Auth:AdminGroup"] = "" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        r = await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["Auth:Mode"] = "Oidc", ["Auth:Oidc:Authority"] = "https://login.example/v2.0", ["Auth:Oidc:ClientId"] = "abc" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Geheimnis", await r.Content.ReadAsStringAsync());
        r = await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { ["General:BaseUrl"] = "javascript:alert(1)" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }
}

public sealed class EmergencyAdminTests
{
    [Fact]
    public void Notfallzugang_macht_Administrator_setzt_Passwort_und_steht_im_Audit_Trail()
    {
        using var d = new TempData();
        d.Db.Write(tx => tx.Exec("INSERT INTO users(login, display, roles, active, pending_change) VALUES('anna','Anna','Leser',0,'Sperren')"));
        d.Db.Write(tx => tx.Exec("INSERT INTO settings(key, value) VALUES('Auth:Mode','Oidc')"));
        var output = new StringWriter();
        Assert.Equal(0, AdminCommand.Run(["notfall-admin", "anna", "--anmeldung-aus-datei"], d.Dir, output));
        var u = Users.Find(d.Db, "anna")!;
        Assert.True(u.Active);
        Assert.Contains(Roles.Admin, Roles.Parse(u.Roles));
        Assert.Equal("", u.PendingChange);
        var password = output.ToString().Split('\n').First(l => l.StartsWith("Neues Passwort")).Split(": ")[1].Trim();
        Assert.True(Passwords.Verify(password, u.PasswordHash));
        Assert.Empty(d.Db.Query("SELECT 1 FROM settings WHERE key LIKE 'Auth:%'", r => 1));
        Assert.Equal(2, d.Db.Query("SELECT COUNT(*) FROM audit WHERE action='Notfallzugang'", r => r.GetInt32(0)).Single());
        Assert.Equal(2, AdminCommand.Run(["notfall-admin"], d.Dir, new StringWriter()));
    }

    [Fact]
    public async Task Firmenkonto_ohne_Vorgabe_macht_den_ersten_Besucher_nicht_zum_Administrator()
    {
        using var d = new TempData();
        var loader = new RoleLoader(d.Db, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), new AuthState(AuthModes.Oidc));
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "irgendwer@firma.example")], "Test"));
        Assert.False((await loader.TransformAsync(user)).IsInRole(Roles.Admin));
    }

    [Fact]
    public void Firmenkonto_im_Setup_verlangt_den_ersten_Administrator()
    {
        var dir = Directory.CreateTempSubdirectory("rm-cfg-").FullName;
        try
        {
            Assert.Throws<SetupException>(() => ConfigureCommand.Apply(SetupOptions.Parse(["--mode", "Server", "--auth", "Oidc"]), dir, _ => true, "srv.example"));
            ConfigureCommand.Apply(SetupOptions.Parse(["--mode", "Server", "--auth", "Oidc", "--initial-admin", "anna@firma.example"]), dir, _ => true, "srv.example");
        }
        finally { Directory.Delete(dir, true); }
    }
}
