using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;
using ReleaseMaster.Data;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>Gesamtprüfung vom 1.1.2027: Wiederherstellen bestätigt genau den angesehenen Antrag, Nachbetrachtung und Archiv
/// beim Go-Live, Kundennamen mit Umlauten, Empfängerlink zeigt die verteilte Fassung, Anmeldung (AD-Gruppe, feste
/// Kennung des Firmenkontos, Audit-Name, Bremse je Absender), Autorenregel für Änderungen am Release.</summary>
public sealed class Review13Tests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private Db Db => _app.Services.GetRequiredService<Db>();

    private static object Plan => new { steps = new object[] { new { time = "06:00", title = "Wartungsseite an", who = "IT-Betrieb" }, new { time = "07:00", title = "Version verteilen", who = "Betrieb" } } };

    private static async Task<string> Checked(HttpClient admin)
    {
        var dl = await admin.PostAsJsonAsync("/api/backup/download", new { password = "sicherung-passwort-1" });
        dl.EnsureSuccessStatusCode();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/backup/restore/check") { Content = new ByteArrayContent(await dl.Content.ReadAsByteArrayAsync()) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req.Headers.Add("X-Backup-Password", "sicherung-passwort-1");
        var check = await admin.SendAsync(req);
        check.EnsureSuccessStatusCode();
        return (await check.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    [Fact]
    public async Task Wiederherstellen_bestaetigt_nur_den_angesehenen_Antrag()
    {
        var admin = _app.Admin();
        var zweite = _app.As("zweite", "Administrator");
        await Flow.Release(admin, "Erste Sicherung");
        var first = await Checked(admin);
        (await admin.PostAsJsonAsync("/api/backup/restore", new { token = first, confirm = "WIEDERHERSTELLEN" })).EnsureSuccessStatusCode();
        await Flow.Release(admin, "Zweite Sicherung");
        var second = await Checked(admin);
        var seen = await zweite.GetFromJsonAsync<JsonElement>("/api/backup/restore/request");
        Assert.Equal(1, seen.GetProperty("releases").GetInt32());
        var request = seen.GetProperty("request").GetString();

        // Ohne Kennung des Antrags gibt es keine Bestätigung.
        Assert.Equal(HttpStatusCode.Conflict, (await zweite.PostAsJsonAsync("/api/backup/restore/request/confirm", new { confirm = "WIEDERHERSTELLEN" })).StatusCode);
        // Wer beantragt hat, tauscht die Sicherung aus: Die Bestätigung des angesehenen Antrags gilt nicht für die neue.
        (await admin.PostAsJsonAsync("/api/backup/restore", new { token = second, confirm = "WIEDERHERSTELLEN" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await zweite.PostAsJsonAsync("/api/backup/restore/request/confirm", new { confirm = "WIEDERHERSTELLEN", request })).StatusCode);
        Assert.Equal(2, (await admin.GetFromJsonAsync<JsonElement>("/api/releases")).GetArrayLength());
        // Der neue Antrag wartet weiter und lässt sich nach erneutem Ansehen bestätigen.
        var again = await zweite.GetFromJsonAsync<JsonElement>("/api/backup/restore/request");
        Assert.NotEqual(request, again.GetProperty("request").GetString());
        Assert.Equal(2, again.GetProperty("releases").GetInt32());
        (await zweite.PostAsJsonAsync("/api/backup/restore/request/confirm", new { confirm = "WIEDERHERSTELLEN", request = again.GetProperty("request").GetString() })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Neuer_Termin_nach_Rollback_setzt_die_Nachbetrachtung_zurueck()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Zweiter Anlauf");
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", Plan)).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/live/start", null)).EnsureSuccessStatusCode();
        (await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "Datenbank antwortet nicht" })).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Zurückgerollt", issues = "Datenbank" })).EnsureSuccessStatusCode();
        Assert.True(Kpi.Load(Db).Single(r => r.Id == rid).RolledBack);

        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2027-01-09" })).EnsureSuccessStatusCode();
        Assert.Equal("", _app.Strings($"SELECT review_result FROM releases WHERE id={rid}").Single());
        Assert.Single(_app.Strings("SELECT detail FROM audit WHERE action='Nachbetrachtung zurückgesetzt'"));
        // Neuer Anlauf: Der Rollback davor zählt in den Kennzahlen nicht mehr für dieses Release.
        Assert.False(Kpi.Load(Db).Single(r => r.Id == rid).RolledBack);
        // Nach dem neuen Go lässt sich nicht ohne neue Nachbetrachtung archivieren.
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsync($"/api/releases/{rid}/archive", null)).StatusCode);
    }

    [Fact]
    public async Task Archivieren_geht_nicht_waehrend_der_Go_Live_laeuft()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Läuft noch");
        var admin = _app.Admin();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/live/steps", Plan)).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/live/start", null)).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Erfolgreich" })).EnsureSuccessStatusCode();
        var no = await approver.PostAsync($"/api/releases/{rid}/archive", null);
        Assert.Equal(HttpStatusCode.Conflict, no.StatusCode);
        Assert.Contains("Go-Live läuft", await no.Content.ReadAsStringAsync());
        // Der Rollback bleibt möglich, danach geht auch das Archiv.
        (await approver.PostAsJsonAsync($"/api/releases/{rid}/live/rollback", new { reason = "Abbruch nach Fehler" })).EnsureSuccessStatusCode();
        (await approver.PutAsJsonAsync($"/api/releases/{rid}/review", new { result = "Zurückgerollt", issues = "Fehler" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/archive", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Kundenname_mit_Umlaut_in_anderer_Schreibweise_ist_derselbe_Kunde()
    {
        var admin = _app.Admin();
        await Flow.Release(admin, "Eins", customer: "Müller AG");
        var rid = await Flow.Release(admin, "Zwei", customer: "MÜLLER AG");
        Assert.Single(_app.Strings("SELECT name FROM customers WHERE name LIKE 'M%LLER AG'"));
        // Das zweite Release trägt die Schreibweise der Karteikarte.
        Assert.Equal("Müller AG", _app.Strings($"SELECT customer FROM releases WHERE id={rid}").Single());
        Assert.True(Customers.SameName("Müller AG ", "MÜLLER AG"));
    }

    [Fact]
    public void Umzug_meldet_Namen_die_sich_nur_in_Gross_und_Klein_unterscheiden()
    {
        using var c = new SqliteConnection("Data Source=:memory:");
        c.Open();
        void Run(string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        Run("CREATE TABLE customers(name TEXT); CREATE TABLE users(login TEXT); CREATE TABLE lists(name TEXT)");
        Run("INSERT INTO customers VALUES('Müller AG'),('Alpina'); INSERT INTO users VALUES('anna')");
        Assert.Null(DbCopy.CaseClash(c));
        Run("INSERT INTO customers VALUES('MÜLLER AG')");
        Assert.Contains("«Müller AG» und «MÜLLER AG»", DbCopy.CaseClash(c));
    }

    [Fact]
    public async Task Kunde_umbenennen_nimmt_Gelerntes_des_Autopiloten_mit()
    {
        var admin = _app.Admin();
        await Flow.Release(admin, "Lernt", customer: "Alpina");
        Db.Write(tx => { PilotLearn.Never(tx, "Alpina", ("kb", "Windows-Updates aus dem Inventar"), "admin"); return 0; });
        Assert.Single(PilotLearn.Rules(Db, "Alpina"));
        var id = _app.ScalarLong("SELECT id FROM customers WHERE name='Alpina'");
        (await admin.PutAsJsonAsync($"/api/customers/{id}/name", new { name = "Alpina Bank AG" })).EnsureSuccessStatusCode();
        Assert.Empty(PilotLearn.Rules(Db, "Alpina"));
        var rule = Assert.Single(PilotLearn.Rules(Db, "Alpina Bank AG")).Rule;
        Assert.Equal("Alpina Bank AG", rule.C);
    }

    [Fact]
    public async Task Alter_Empfaengerlink_zeigt_die_verteilte_Fassung()
    {
        var (rid, approver) = await Flow.SealedRelease(_app, "Verteilt");
        var admin = _app.Admin();
        (await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "IT Person", email = "it@firma.example", audience = "it" })).EnsureSuccessStatusCode();
        var sent = await (await admin.PostAsync($"/api/releases/{rid}/send", null)).Content.ReadFromJsonAsync<JsonElement>();
        var anon = _app.CreateClient();
        anon.DefaultRequestHeaders.Add("X-Access-Token", sent.GetProperty("links")[0].GetProperty("url").GetString()!.Split('#')[1]);
        var v1 = (await anon.GetFromJsonAsync<JsonElement>("/api/public/recipient")).GetProperty("release").GetProperty("version").GetString();

        // Neue Fassung mit anderem Termin, noch nicht verteilt.
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-21" })).EnsureSuccessStatusCode();
        (await approver.PostAsync($"/api/releases/{rid}/approve", null)).EnsureSuccessStatusCode();
        var old = (await anon.GetFromJsonAsync<JsonElement>("/api/public/recipient")).GetProperty("release");
        Assert.Equal(v1, old.GetProperty("version").GetString());
        Assert.Equal("2026-12-19", old.GetProperty("planned").GetString());
    }

    [Fact]
    public async Task Aenderung_am_Release_zaehlt_fuer_die_Autorenregel()
    {
        var (rid, _) = await Flow.ReadyRelease(_app, "Termin verschoben");
        var beides = _app.As("beides", "Autor", "Freigeber");
        (await beides.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-21" })).EnsureSuccessStatusCode();
        var no = await beides.PostAsync($"/api/releases/{rid}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode);
        Assert.Contains("mitgeschrieben", await no.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unbekannter_Anmeldename_mit_Formel_steht_nicht_im_Audit_Trail()
    {
        _app.Admin();
        var c = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/auth/login", new { login = "=HYPERLINK(\"http://x\")", password = "falsch-falsch" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/auth/login", new { login = "gibtsnicht", password = "falsch-falsch" })).StatusCode);
        var users = _app.Strings("SELECT user FROM audit WHERE action='Anmeldung fehlgeschlagen'");
        Assert.Contains("unbekannt", users);
        Assert.Contains("gibtsnicht", users);
        Assert.DoesNotContain(users, u => u.StartsWith('='));
        Assert.Equal("unbekannt", AuthApi.AuditName(null, "+41 44"));
        Assert.Equal("unbekannt", AuthApi.AuditName(null, "a\tb"));
        Assert.Equal("anna", AuthApi.AuditName(null, " anna "));
    }

    [Fact]
    public void Bremse_je_Konto_und_Absender_sperrt_andere_Absender_nicht()
    {
        var t = new LoginThrottle();
        var fremd = LoginThrottle.Pair("user:admin", "ip:203.0.113.9");
        var buero = LoginThrottle.Pair("user:admin", "ip:10.0.0.5");
        for (var i = 0; i < 5; i++) { t.Fail(fremd); t.Fail("user:admin"); }
        Assert.True(t.Blocked(fremd));
        Assert.False(t.Blocked(buero));
        // Über alle Absender zusammen greift erst die weitere Grenze.
        Assert.False(t.Blocked("user:admin", LoginThrottle.AccountLimit));
        for (var i = 0; i < LoginThrottle.AccountLimit; i++) t.Fail("user:admin");
        Assert.True(t.Blocked("user:admin", LoginThrottle.AccountLimit));
    }

    [Fact]
    public void AD_Gruppe_gibt_und_nimmt_die_Administratorrolle()
    {
        using var d = new TempData();
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:AdminGroup"] = "RM-Admins", ["Auth:InitialAdmin"] = "chef" }).Build();
        var loader = new RoleLoader(d.Db, cfg, new AuthState(AuthModes.Windows));
        d.Db.Write(tx =>
        {
            foreach (var (login, roles) in new[] { ("chef", "Administrator"), ("neu", "Autor"), ("weg", "Administrator,Autor") })
                tx.Exec("INSERT INTO users(login, display, roles) VALUES($a,$a,$b)", login, roles);
            return 0;
        });
        // Mitglied ohne Rolle: bekommt sie in der Datenbank, zählt damit als zweite administrierende Person.
        var neu = Users.Find(d.Db, "neu")!;
        Assert.Contains(Roles.Admin, loader.SyncAdminGroup(neu, Roles.Parse(neu.Roles).ToList(), member: true, "RM-Admins"));
        Assert.Contains(Roles.Admin, Roles.Parse(Users.Find(d.Db, "neu")!.Roles));
        // Nicht mehr Mitglied: Rolle weg, die übrigen bleiben.
        var weg = Users.Find(d.Db, "weg")!;
        Assert.Equal([Roles.Author], loader.SyncAdminGroup(weg, Roles.Parse(weg.Roles).ToList(), member: false, "RM-Admins"));
        Assert.Equal(Roles.Author, Users.Find(d.Db, "weg")!.Roles);
        // Die im Setup festgelegte Person behält sie auch ohne Gruppe.
        var chef = Users.Find(d.Db, "chef")!;
        Assert.Contains(Roles.Admin, loader.SyncAdminGroup(chef, Roles.Parse(chef.Roles).ToList(), member: false, "RM-Admins"));
        Assert.Equal(2, d.Db.Query("SELECT COUNT(*) FROM audit WHERE action LIKE 'Administratorrolle%'", r => r.GetInt64(0)).Single());
    }

    [Fact]
    public async Task Firmenkonto_ist_an_die_feste_Kennung_gebunden()
    {
        using var d = new TempData();
        var loader = new RoleLoader(d.Db, new ConfigurationBuilder().Build(), new AuthState(AuthModes.Oidc));
        d.Db.Write(tx => { tx.Exec("INSERT INTO users(login, display, roles) VALUES('anna@firma.example', 'Anna', 'Administrator')"); return 0; });
        static ClaimsPrincipal Token(string sub) => new(new ClaimsIdentity([new Claim("preferred_username", "anna@firma.example"), new Claim("sub", sub)], "oidc", "preferred_username", ClaimTypes.Role));

        Assert.True((await loader.TransformAsync(Token("sub-anna"))).IsInRole(Roles.Admin));
        Assert.True((await loader.TransformAsync(Token("sub-anna"))).IsInRole(Roles.Admin));
        // Jemand anderes trägt jetzt denselben Anmeldenamen: keine Rollen, kein aktives Konto.
        var other = await loader.TransformAsync(Token("sub-fremd"));
        Assert.False(other.IsInRole(Roles.Admin));
        Assert.DoesNotContain(other.Claims, c => c.Type == AuthSetup.ActiveClaim);
        Assert.Single(d.Db.Query("SELECT detail FROM audit WHERE action='Anmeldung abgelehnt'", r => r.GetString(0)));
        // Neu binden: die Bindung löschen (in der App: Konto sperren und wieder aktivieren).
        var id = Users.Find(d.Db, "anna@firma.example")!.Id;
        d.Db.Write(tx => { tx.Exec("DELETE FROM meta WHERE key=$a", RoleLoader.SubjectKey(id)); return 0; });
        Assert.True((await loader.TransformAsync(Token("sub-fremd"))).IsInRole(Roles.Admin));
    }

    [Fact]
    public void Tageszusammenfassung_ohne_Adresse_hat_keine_toten_Links()
    {
        var m = Notify.DigestText("Anna", [new("pruefen", 1, "Kernbank", 7, "Login neu", "Wartet auf eine zweite Person.", "#/eintrag/7")], "");
        Assert.DoesNotContain("#/eintrag", m!.Value.Body);
        Assert.Contains("Login neu", m.Value.Body);
    }

    [Fact]
    public void Sicherungsordner_und_Inventar_Schluessel_haben_Grenzen()
    {
        Assert.True(InventoryReader.AliasKey(new string('k', 200), new string('p', 300)).Length > InventoryReader.MaxAliasKey);
        Assert.NotNull(ReleaseMaster.Setup.ServiceAccount.BackupFolderProblem(Path.GetPathRoot(Path.GetTempPath())!));
    }
}
