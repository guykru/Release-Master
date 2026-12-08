# Server-Setup Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ein MSI, das Einzelplatz oder Server einrichtet (Port, HTTPS, Firewall, Anmeldeart) und danach sofort läuft.

**Architecture:** Die Anwendung bekommt einen `configure`-Befehl, der `config.json` schreibt, und eine reine Funktion, die aus der Konfiguration die Kestrel-Bindungen ableitet. Das MSI sammelt die Angaben (Dialog oder Eigenschaften) und ruft `configure` vor dem Dienststart auf.

**Tech Stack:** .NET 8, ASP.NET Core Kestrel, xUnit, WiX 5 (UI- und Firewall-Erweiterung), GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-08-server-setup-design.md`

## Global Constraints

- Schlüsselnamen exakt: `Server:Mode`, `Server:Port`, `AllowedHosts`, `Https:CertificateThumbprint`, `Https:CertificatePath`, `Https:CertificatePassword`, `Auth:Mode`, `Auth:AdminGroup`, `Auth:InitialAdmin`.
- Werte exakt: `Server:Mode` ∈ {`Desktop`, `Server`}; `Auth:Mode` ∈ {`Windows`, `Oidc`, `Local`}.
- Standardports: Desktop 5080, Server 443.
- Netzbindung nur bei Server + ladbarem Zertifikat + `AuthAvailable == true`.
- Kein Überschreiben nicht übergebener Werte; Deinstallation lässt Datenverzeichnis stehen.
- Basis ist PR 1 (`db.Write`, `Limits`, Host-Filter, Tests unter `tests/ReleaseMaster.Tests`).

## Review Focus

- Update per MSI ohne Eigenschaften: `config.json` bleibt byte-gleich → Test `Configure_WithoutArgs_KeepsExistingFile`.
- Thumbprint mit Leerzeichen/Kleinbuchstaben (so kopiert aus der Zertifikatskonsole) → normalisiert, kein Abbruch → Test `ParseArgs_NormalizesThumbprint`.
- Servermodus, Zertifikatsdatei fehlt beim Start → kein Netz, kein HTTP-Fallback ins Netz, klare Meldung → Test `Resolve_Server_CertMissing_IsLocalOnlyWithError`.
- Benutzer ruft Server über Kurzname statt FQDN auf → Host-Filter lässt durch → Test `Configure_Server_AllowedHostsContainShortAndFqdn`.
- Ungültiger Port (0, 70000, Text) → Abbruch mit Meldung, Datei unverändert → Test `ParseArgs_RejectsInvalidPort`.

---

### Task 1: `configure`-Befehl

**Files:**
- Create: `src/ReleaseMaster/Setup/SetupOptions.cs`, `src/ReleaseMaster/Setup/ConfigureCommand.cs`, `src/ReleaseMaster/Setup/SelfSignedCert.cs`
- Modify: `src/ReleaseMaster/Program.cs` (Anfang: `if (args is ["configure", ..]) return ConfigureCommand.Run(args[1..], dataDir);`)
- Test: `tests/ReleaseMaster.Tests/ConfigureTests.cs`

**Interfaces:**
- Produces: `record SetupOptions(string? Mode, int? Port, string? HostName, string? CertThumbprint, string? CertPath, string? CertPassword, string? AuthMode, string? AdminGroup, string? InitialAdmin)`; `static SetupOptions SetupOptions.Parse(string[] args)` (wirft `SetupException` mit deutscher Meldung); `static int ConfigureCommand.Run(string[] args, string dataDir)` (0 ok, 1 Fehler, Meldung auf stderr); `static void ConfigureCommand.Apply(SetupOptions o, string dataDir, Func<string, bool> thumbprintExists, string machineFqdn)`; `static (string path, string password) SelfSignedCert.Create(string dataDir, IEnumerable<string> dnsNames)`; `static string AppConfig.PathIn(string dataDir)` → `<dataDir>/config.json`.

- [ ] Tests schreiben: `ParseArgs_RejectsInvalidPort` (0, 70000, "abc" → SetupException), `ParseArgs_RejectsUnknownMode`, `ParseArgs_RejectsUnknownAuth`, `ParseArgs_NormalizesThumbprint` ("aa bb…" → "AABB…", 40 Hex), `Configure_CreatesDesktopDefaults` (Mode Desktop, Port 5080, Auth Windows), `Configure_WithoutArgs_KeepsExistingFile` (Bytes gleich), `Configure_OnlyChangesGivenKeys`, `Configure_Server_WithoutCert_CreatesSelfSigned` (Datei existiert, Pfad + Passwort in config, Zertifikat hat SAN Hostname), `Configure_Server_UnknownThumbprint_Fails` (thumbprintExists → false), `Configure_Server_AllowedHostsContainShortAndFqdn`, `Configure_Server_DefaultPort443`, `Configure_LocalAuth_RequiresInitialAdmin`.
- [ ] `dotnet test --filter ConfigureTests` → rot.
- [ ] Implementieren. JSON mit `System.Text.Json.Nodes`, eingerückt. Thumbprint-Prüfung in `Run` über `X509Store(StoreName.My, StoreLocation.LocalMachine)` nur unter Windows, sonst false.
- [ ] `dotnet test` → alles grün.
- [ ] Commit.

### Task 2: Bindungen aus der Konfiguration

**Files:**
- Create: `src/ReleaseMaster/Setup/ListenPlan.cs`
- Modify: `src/ReleaseMaster/Program.cs` (config.json laden: `builder.Configuration.AddJsonFile(AppConfig.PathIn(dataDir), optional: true)` vor Umgebungsvariablen; `UseUrls` ersetzen durch `ConfigureKestrel` nach `ListenPlan`); `AllowedHosts` aus Konfiguration bleibt.
- Test: `tests/ReleaseMaster.Tests/ListenPlanTests.cs`

**Interfaces:**
- Consumes: Schlüssel aus Task 1.
- Produces: `record ListenPlan(bool AnyIp, int Port, X509Certificate2? Certificate, string? Warning)`; `static ListenPlan ListenPlan.Resolve(IConfiguration c, bool authAvailable, Func<string, X509Certificate2?> loadByThumbprint)`; `public static class AuthSupport { public const bool Available = false; }` (Thread «Neue Ideen» setzt auf true).

- [ ] Tests: `Resolve_Default_IsLocalHttp5080`, `Resolve_Server_WithCert_NoAuth_IsLocalHttpsWithWarning`, `Resolve_Server_WithCert_Auth_IsAnyIpHttps`, `Resolve_Server_CertMissing_IsLocalOnlyWithError` (kein Zertifikat, AnyIp false, Warning nicht leer), `Resolve_Server_CertFromPfxPath`.
- [ ] `dotnet test --filter ListenPlanTests` → rot.
- [ ] Implementieren; in Program `Warning` per Logger ausgeben.
- [ ] Bestehende `ApiTests`/`AuditTests` grün (AppFactory ohne config.json → Default).
- [ ] Commit.

### Task 3: MSI-Dialog, Eigenschaften, Firewall, Browser

**Files:**
- Modify: `installer/Package.wxs`
- Create: `installer/SetupDialogs.wxs`

**Interfaces:**
- Consumes: `ReleaseMaster.exe configure` mit `--mode --port --host --cert-thumbprint --cert-path --cert-password --auth --admin-group --initial-admin`.
- Produces: MSI-Eigenschaften `MODE`, `PORT`, `HOSTNAME`, `CERT_THUMBPRINT`, `CERT_PATH`, `CERT_PASSWORD` (Hidden), `AUTH`, `ADMIN_GROUP`, `INITIAL_ADMIN`.

- [ ] Deferred, nicht impersonierte Custom Action `RunConfigure` nach `InstallFiles`, vor `StartServices`; Argumente nur für nicht leere Eigenschaften (Bedingungen je Argument über Hilfseigenschaft `CONFIGURE_ARGS`, gebaut mit `SetProperty`-Kette). Fehler (Exitcode ≠ 0) bricht Installation ab.
- [ ] Firewall: `WixToolset.Firewall.wixext`, `FirewallException` Port `[PORT]`, Profile Domain+Private, Bedingung `MODE="Server"`.
  *Abweichung bei der Umsetzung:* Die Regel setzt `configure` per netsh, weil der Port aus einer bestehenden config.json stammen kann, die das MSI nicht lesen kann. Das MSI entfernt sie beim Deinstallieren. `CERT_PATH`/`CERT_PASSWORD` sind aus dem MSI entfernt (Passwort sonst auf der Befehlszeile sichtbar); PFX nur über `configure`.
- [ ] UI: `WixToolset.UI.wixext`, Ablauf Willkommen → Modus (Radio Einzelplatz/Server) → Server-Angaben (nur bei Server) → Bereit → Fertig mit Kontrollkästchen «Release Master öffnen» (WixShellExec auf `http://localhost:5080` bzw. `https://localhost:[PORT]`).
- [ ] Workflow: WiX-Erweiterungen installieren (`wix extension add -g WixToolset.UI.wixext/5.0.2 WixToolset.Firewall.wixext/5.0.2`), `-ext` beim Build.
- [ ] Commit.

### Task 4: Bau prüft beide Varianten, README

**Files:**
- Modify: `.github/workflows/build.yml` (Windows-Prüfschritt), `README.md`, `docs/SIGNIERUNG.md` nicht.

- [ ] Prüfung 1 (bestehend, Einzelplatz) unverändert grün.
- [ ] Prüfung 2: `msiexec /i … /qn MODE=Server PORT=8443 HOSTNAME=rm-test AUTH=Windows ADMIN_GROUP=RM-Admins` als Update über Prüfung 1; dann: `https://127.0.0.1:8443/api/health` antwortet (`-SkipCertificateCheck`), `http://127.0.0.1:5080` antwortet nicht, Firewall-Regel für 8443 existiert, Releases aus Prüfung 1 noch vorhanden.
- [ ] Prüfung 3: erneutes `msiexec /i` ohne Eigenschaften (Reparatur/Update) → `config.json` unverändert (Hash vorher/nachher).
- [ ] Prüfung 4: Deinstallieren → Firewall-Regel weg, `C:\ProgramData\ReleaseMaster\releasemaster.db` noch da.
- [ ] README: Abschnitt «Installation auf einem Server» mit Dialog und msiexec-Beispiel, Hinweis Netzfreigabe erst mit Anmeldung.
- [ ] Push Branch, Lauf grün, PR.
