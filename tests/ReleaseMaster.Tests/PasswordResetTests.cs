using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReleaseMaster.Api;
using ReleaseMaster.Auth;

namespace ReleaseMaster.Tests;

/// <summary>«Passwort vergessen» für eigene Benutzer: Antrag an Administratoren mit Einmal-Code, optional Link per Mail.</summary>
public sealed class PasswordResetTests
{
    private const string NewPassword = "ganz-neues-passwort-42";

    private static async Task<JsonElement[]> Requests(HttpClient admin) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/password-resets")).EnumerateArray().ToArray();

    private static async Task<HttpResponseMessage> Forgot(AppFactory app, string login) =>
        await app.CreateClient().PostAsJsonAsync("/api/auth/forgot", new { login });

    private static async Task<HttpResponseMessage> Redeem(HttpClient c, string login, string code, string pw = NewPassword) =>
        await c.PostAsJsonAsync("/api/auth/reset", new { login, code, @new = pw });

    private static async Task<HttpStatusCode> Login(AppFactory app, string login, string password) =>
        (await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { login, password })).StatusCode;

    private static async Task<string> MakeCode(HttpClient admin, long id)
    {
        var r = await admin.PostAsync($"/api/password-resets/{id}/code", null);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task Antrag_Code_und_neues_Passwort_ohne_dass_der_Admin_es_kennt()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var anna = app.As("anna", "Autor");

        // Bekannt und unbekannt: gleiche Antwort, nichts verrät, welche Konten es gibt.
        var known = await Forgot(app, "anna");
        var unknown = await Forgot(app, "gibt-es-nicht");
        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());

        var req = Assert.Single(await Requests(admin));
        Assert.Equal("anna", req.GetProperty("login").GetString());
        Assert.Equal(PasswordResets.Open, req.GetProperty("state").GetString());
        // Bis jetzt gilt das alte Passwort weiter, und die laufende Sitzung bleibt.
        Assert.Equal(HttpStatusCode.OK, await Login(app, "anna", AppFactory.Password));

        var code = await MakeCode(admin, req.GetProperty("id").GetInt64());
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}$", code);
        // Nur der Prüfwert liegt in der Datenbank, nie der Code.
        Assert.DoesNotContain(app.Strings("SELECT code_hash FROM password_resets"), h => h.Contains(code.Replace("-", "")));
        Assert.DoesNotContain(app.Strings("SELECT detail FROM audit"), d => d.Contains(code));

        var person = app.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await Redeem(person, "anna", "AAAA-AAAA")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Redeem(person, "anna", code, "zu-kurz")).StatusCode);
        // Klein geschrieben und ohne Bindestrich geht auch: am Telefon diktiert.
        // Aus dem Chat kopiert: unsichtbare Zeichen davor und dazwischen stören nicht.
        var ok = await Redeem(person, "anna", "\u200B" + code.Replace("-", " \u00A0").ToLowerInvariant() + "\uFEFF");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await person.GetAsync("/api/auth/me")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, await Login(app, "anna", NewPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, await Login(app, "anna", AppFactory.Password));
        // Andere Sitzungen sind beendet, der Code ist verbraucht, der Antrag weg.
        Assert.NotEqual(HttpStatusCode.OK, (await anna.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Redeem(app.CreateClient(), "anna", code, "noch-ein-anderes-pw-1")).StatusCode);
        Assert.Empty(await Requests(admin));
        var audit = app.Strings("SELECT action FROM audit");
        Assert.Contains("Passwort vergessen: Antrag an Administratoren", audit);
        Assert.Contains("Passwort vergessen: Einmal-Code erstellt", audit);
        Assert.Contains("Passwort vergessen: neues Passwort gesetzt", audit);
        Assert.Contains("Passwort vergessen: Antrag ohne Folge", audit);
        Assert.True(app.OpenDb().VerifyAudit().Ok);
    }

    [Fact]
    public async Task Administratoren_brauchen_eine_zweite_Person_fuer_den_Code()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("b-admin", "Administrator");
        var c = app.As("c-admin", "Administrator");
        (await Forgot(app, "b-admin")).EnsureSuccessStatusCode();
        var id = (await Requests(admin)).Single().GetProperty("id").GetInt64();
        var r = await admin.PostAsync($"/api/password-resets/{id}/code", null);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("pending").GetBoolean());
        var code = body.GetProperty("code").GetString()!;

        // Vor der Bestätigung gilt der Code nicht. Wer ihn erstellt hat, kann nicht selbst bestätigen.
        Assert.Equal(HttpStatusCode.BadRequest, (await Redeem(app.CreateClient(), "b-admin", code)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync($"/api/password-resets/{id}/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/api/password-resets/{id}/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Redeem(app.CreateClient(), "b-admin", code)).StatusCode);
        Assert.Contains(app.Strings("SELECT detail FROM audit WHERE action='Passwort vergessen: neues Passwort gesetzt'"), d => d.Contains("bestätigt von c-admin"));
    }

    [Fact]
    public async Task Eigener_Antrag_und_fremde_Antraege_ohne_Adminrechte()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var anna = app.As("anna", "Autor");
        (await Forgot(app, "admin")).EnsureSuccessStatusCode();
        var id = (await Requests(admin)).Single().GetProperty("id").GetInt64();
        // Den Code für das eigene Konto erstellt nie man selbst.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/password-resets/{id}/code", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.GetAsync("/api/password-resets")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.PostAsync($"/api/password-resets/{id}/code", null)).StatusCode);
    }

    [Fact]
    public async Task Fuenf_Fehlversuche_oder_Ablauf_machen_den_Code_ungueltig()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("anna", "Autor");
        app.As("bert", "Leser");
        (await Forgot(app, "anna")).EnsureSuccessStatusCode();
        (await Forgot(app, "bert")).EnsureSuccessStatusCode();
        var list = await Requests(admin);
        var annaCode = await MakeCode(admin, list.Single(x => x.GetProperty("login").GetString() == "anna").GetProperty("id").GetInt64());
        var bertCode = await MakeCode(admin, list.Single(x => x.GetProperty("login").GetString() == "bert").GetProperty("id").GetInt64());

        // Jeder Versuch von einer anderen Adresse wäre gleich; hier zählt die Grenze pro Code.
        for (var i = 0; i < PasswordResets.MaxTries; i++)
            Assert.NotEqual(HttpStatusCode.OK, (await Redeem(app.CreateClient(), "anna", "ZZZZ-ZZZZ")).StatusCode);
        Assert.Equal(PasswordResets.Expired, app.Strings("SELECT r.state FROM password_resets r JOIN users u ON u.id=r.user_id WHERE u.login='anna'").Single());
        Assert.NotEqual(HttpStatusCode.OK, (await Redeem(app.CreateClient(), "anna", annaCode)).StatusCode);

        app.Sql($"UPDATE password_resets SET expires_at='{AppClock.UtcNow.AddMinutes(-1):o}' WHERE user_id=(SELECT id FROM users WHERE login='bert')");
        Assert.Equal(HttpStatusCode.BadRequest, (await Redeem(app.CreateClient(), "bert", bertCode)).StatusCode);
        Assert.Empty(await Requests(admin));
    }

    [Fact]
    public async Task Zu_viele_Antraege_fuer_einen_Namen_werden_gebremst()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("anna", "Autor");
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await Forgot(app, "anna")).StatusCode);
        Assert.Equal((HttpStatusCode)429, (await Forgot(app, "anna")).StatusCode);
        // Wiederholte Anträge legen keinen zweiten an.
        Assert.Single(await Requests(admin));
    }

    [Fact]
    public async Task Admin_setzt_Passwort_direkt_erledigt_den_Antrag()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        app.As("anna", "Autor");
        (await Forgot(app, "anna")).EnsureSuccessStatusCode();
        var req = (await Requests(admin)).Single();
        var code = await MakeCode(admin, req.GetProperty("id").GetInt64());
        (await admin.PostAsJsonAsync($"/api/users/{req.GetProperty("userId").GetInt64()}/password", new { @new = NewPassword })).EnsureSuccessStatusCode();
        Assert.Empty(await Requests(admin));
        Assert.Equal(HttpStatusCode.BadRequest, (await Redeem(app.CreateClient(), "anna", code, "anderes-passwort-123")).StatusCode);
    }

    [Fact]
    public async Task Link_per_Mail_nur_wenn_eingeschaltet_und_nie_fuer_Administratoren()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var dir = Path.Combine(app.DataDir, "mail-out");
        Directory.CreateDirectory(dir);
        app.As("anna", "Autor");
        app.As("b-admin", "Administrator");
        var users = (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().ToArray();
        long Uid(string l) => users.Single(u => u.GetProperty("login").GetString() == l).GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/users/{Uid("anna")}", new { email = "kein-mail" })).StatusCode);
        (await admin.PutAsJsonAsync($"/api/users/{Uid("anna")}", new { email = "anna@bank.example" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{Uid("b-admin")}", new { roles = new[] { "Administrator" }, email = "b@bank.example" })).EnsureSuccessStatusCode();
        Assert.Equal("anna@bank.example", (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().Single(u => u.GetProperty("login").GetString() == "anna").GetProperty("email").GetString());
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string>
        {
            ["Mail:PickupDirectory"] = dir, ["Mail:From"] = "release@firma.example", ["General:BaseUrl"] = "https://release.firma.example",
        })).EnsureSuccessStatusCode();

        // Ausgeschaltet (Vorgabe): Antrag an die Administratoren, keine Mail an die Person.
        (await Forgot(app, "anna")).EnsureSuccessStatusCode();
        Assert.Equal("admin", (await Requests(admin)).Single().GetProperty("kind").GetString());
        (await admin.PostAsync($"/api/password-resets/{(await Requests(admin)).Single().GetProperty("id").GetInt64()}/reject", null)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [PasswordResets.MailSetting] = "vielleicht" })).StatusCode);
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string> { [PasswordResets.MailSetting] = "an" })).EnsureSuccessStatusCode();
        (await Forgot(app, "anna")).EnsureSuccessStatusCode();
        var mail = await WaitForMail(dir, "passwort-neu");
        Assert.Contains("anna@bank.example", mail);
        var link = Regex.Match(mail, @"https://release\.firma\.example/#/passwort-neu\?u=anna&t=([A-Za-z0-9_-]{40,})");
        Assert.True(link.Success, mail);
        var token = link.Groups[1].Value;
        Assert.Equal("mail", (await Requests(admin)).Single().GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Redeem(app.CreateClient(), "anna", token.ToUpperInvariant())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Redeem(app.CreateClient(), "anna", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Login(app, "anna", NewPassword));

        // Administratoren bekommen nie einen Link, auch mit Mailadresse: Antrag an die Administratoren.
        (await Forgot(app, "b-admin")).EnsureSuccessStatusCode();
        var req = (await Requests(admin)).Single();
        Assert.Equal("admin", req.GetProperty("kind").GetString());
        Assert.True(req.GetProperty("privileged").GetBoolean());
        // Nur der Hinweis an die übrigen Administratoren mit Mailadresse (hier keine), kein Link an b-admin.
        await Task.Delay(500);
        Assert.Single(Directory.GetFiles(dir, "*.eml").Select(f => Decode(File.ReadAllText(f))), m => m.Contains("passwort-neu"));
    }

    [Fact]
    public async Task Ohne_feste_Adresse_des_Tools_kein_Link_per_Mail()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var dir = Path.Combine(app.DataDir, "mail-out");
        Directory.CreateDirectory(dir);
        app.As("anna", "Autor");
        var uid = (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().Single(u => u.GetProperty("login").GetString() == "anna").GetProperty("id").GetInt64();
        (await admin.PutAsJsonAsync($"/api/users/{uid}", new { email = "anna@bank.example" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync("/api/settings", new Dictionary<string, string>
        {
            ["Mail:PickupDirectory"] = dir, ["Mail:From"] = "release@firma.example", [PasswordResets.MailSetting] = "an",
        })).EnsureSuccessStatusCode();
        // Ein Link aus der Host-Kopfzeile könnte auf einen fremden Server zeigen. Ohne General:BaseUrl geht der Antrag an die Admins.
        (await Forgot(app, "anna")).EnsureSuccessStatusCode();
        Assert.Equal("admin", (await Requests(admin)).Single().GetProperty("kind").GetString());
        await Task.Delay(300);
        Assert.Empty(Directory.GetFiles(dir, "*.eml"));
    }

    private static async Task<string> WaitForMail(string dir, string containing)
    {
        for (var i = 0; i < 50; i++)
        {
            foreach (var f in Directory.GetFiles(dir, "*.eml"))
            {
                string text;
                try { text = Decode(File.ReadAllText(f)); } catch (IOException) { continue; }
                if (text.Contains(containing, StringComparison.Ordinal)) return text;
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("Keine passende Mail im Ablageordner.");
    }

    /// <summary>Kopf bleibt, der Inhalt wird aus Base64 oder Quoted-Printable zurückgeholt.</summary>
    internal static string Decode(string eml)
    {
        var split = eml.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (split < 0) return eml;
        var head = eml[..split];
        var body = eml[(split + 4)..];
        if (head.Contains("Content-Transfer-Encoding: base64", StringComparison.OrdinalIgnoreCase))
            body = Encoding.UTF8.GetString(Convert.FromBase64String(Regex.Replace(body, @"\s", "")));
        else if (head.Contains("quoted-printable", StringComparison.OrdinalIgnoreCase))
        {
            body = Regex.Replace(body, "=\r\n", "");
            var bytes = new List<byte>();
            for (var i = 0; i < body.Length; i++)
            {
                if (body[i] == '=' && i + 2 < body.Length && Uri.IsHexDigit(body[i + 1]) && Uri.IsHexDigit(body[i + 2]))
                { bytes.Add(Convert.ToByte(body.Substring(i + 1, 2), 16)); i += 2; }
                else bytes.AddRange(Encoding.UTF8.GetBytes(body[i].ToString()));
            }
            body = Encoding.UTF8.GetString(bytes.ToArray());
        }
        return head + "\n\n" + body;
    }
}
