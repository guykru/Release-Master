# Release Master als Docker-Container

Für Server mit Docker oder Kubernetes. Das Image enthält dieselbe Anwendung wie MSI und macOS-Paket, läuft aber
ohne root, ohne Update-Helfer und erwartet TLS in der Regel von einem Reverse Proxy davor.

Image: `ghcr.io/guykru/release-master` für `linux/amd64` und `linux/arm64`.
Tags: `0.2.43` (genau diese Version), `0.2` (neueste 0.2.x), `latest`.

## Anmeldung an GHCR (privates Image)

Das Image ist privat. Docker muss sich deshalb einmal pro Server bei `ghcr.io` anmelden:

1. Auf GitHub unter Settings › Developer settings › Personal access tokens › **Tokens (classic)** einen Token
   mit dem einzigen Recht **read:packages** anlegen, mit Ablaufdatum. (Fine-grained Tokens kann GHCR noch nicht.)
2. Auf dem Server, ohne dass der Token in der Shell-History landet:

   ```sh
   read -rs GHCR_TOKEN && echo "$GHCR_TOKEN" | docker login ghcr.io -u <github-benutzer> --password-stdin; unset GHCR_TOKEN
   ```

Docker legt die Anmeldung in `~/.docker/config.json` ab (oder im Credential-Helper). Danach gehen `docker compose pull`
und `up -d` wie gewohnt. Läuft der Token ab, meldet `pull` «denied» oder «unauthorized»: neuen Token anlegen und
noch einmal anmelden. Für Kubernetes denselben Token als `imagePullSecret` vom Typ `kubernetes.io/dockerconfigjson`.

## Schnellstart mit Compose

Vorlage: [deploy/docker/](../deploy/docker/) (Release Master und Caddy als Proxy).

1. `docker-compose.yml` und `Caddyfile` kopieren, `rm.firma.ch` durch den eigenen Namen ersetzen.
2. Zertifikat und Schlüssel als `certs/cert.pem` und `certs/key.pem` ablegen (PEM, Kette in `cert.pem`).
3. `docker compose up -d`
4. Code für die Ersteinrichtung lesen: `docker compose exec releasemaster cat /data/ersteinrichtung.txt`
5. `https://rm.firma.ch` öffnen. Der Assistent führt in fünf Schritten durch die Einrichtung (siehe unten).

### Geführte Ersteinrichtung im Browser

Solange es noch keinen Benutzer gibt, zeigt der Container beim ersten Aufruf einen Assistenten:

1. **Code** aus `ersteinrichtung.txt`. Ohne ihn zeigt der Assistent nichts über den Server. Nach 5 falschen Eingaben
   wartet er 5 Minuten (je Absender).
2. **Adresse** für Links in E-Mails (`General:BaseUrl`), vorgeschlagen ist die Adresse, mit der der Browser kommt.
3. **Anmeldeart**: eigene Benutzer, Firmenkonto (OIDC) oder Windows (Kerberos). Das Client-Secret und der erste
   Administrator (`Auth__InitialAdmin`) kommen aus der compose-Datei, nie über den Browser; fehlen sie, ist die Wahl
   gesperrt und der Assistent sagt, was fehlt. Eine andere Anmeldeart als eigene Benutzer gilt ab dem Neustart:
   Der Container beendet sich dafür selbst, `restart: unless-stopped` startet ihn neu. Ohne «restart:» in der
   compose-Datei `Setup__AutoRestart: "false"` setzen und von Hand neu starten.
4. **Datenbank**: zeigt, wo die Daten liegen. Für SQL Server die Angaben in die compose-Datei schreiben (Passwort als
   Datei) und den Container neu starten; die Ersteinrichtung beginnt dann auf dem SQL Server.
5. **Erster Administrator** (nur bei eigenen Benutzern).

Werte aus der compose-Datei (z. B. `General__BaseUrl`, `Auth__Mode`, `Auth__Oidc__Authority`) gelten zuerst und
lassen sich im Assistenten nicht ändern. Danach ist er gesperrt, der Code gelöscht und alles im Audit-Trail. Wer sich
mit einer falschen Anmeldeart ausgesperrt hat: `docker compose stop releasemaster`, dann
`docker compose run --rm releasemaster notfall-admin <Anmeldename> --anmeldung-aus-datei` und wieder `docker compose up -d`.

## So ist das Image gebaut

| Punkt | Umsetzung |
|---|---|
| Basis | `mcr.microsoft.com/dotnet/aspnet:10.0` (Ubuntu 24.04), Sicherheitsupdates beim Bau eingespielt |
| Benutzer | `app` (UID 1654), nie root. Läuft auch mit `read_only: true`, `cap_drop: [ALL]`, `no-new-privileges` |
| Daten | Volume `/data`: Datenbank, `config.json`, `config.app.json`, `keys/`, `sicherung-herkunft.key`, Sicherungen |
| Port | 8080 (HTTP, nur für den Proxy). Mit TLS im Container frei wählbar, z. B. 8443 |
| Zustand | `HEALTHCHECK` mit `ReleaseMaster healthcheck` (fragt `/api/health` über 127.0.0.1) |
| Prüfung im CI | Start ohne root, Zugriff nur über Proxy mit HTTPS, Healthcheck, Scan mit Trivy (bricht bei hohen und kritischen Lücken ab) |

Nur **ein** Container pro Datenvolume (SQLite). Das Volume nicht auf NFS oder SMB legen.

## Konfiguration

Alles über Umgebungsvariablen (`:` wird zu `__`). Die Schlüssel sind dieselben wie in `config.json` (siehe README,
Abschnitte «Anmeldung einstellen» und «Betrieb»). Vorgaben im Image:

| Variable | Vorgabe | Bedeutung |
|---|---|---|
| `DataDir` | `/data` | Datenordner |
| `Server__Mode` | `Server` | Servermodus: Anmeldung immer verlangt, Ersteinrichtung nur mit Code |
| `Server__BehindProxy` | `true` | TLS am Proxy, Container lauscht HTTP auf 8080 |
| `Server__TrustedProxies` | *(leer, Pflicht)* | Adresse(n) des Proxys, z. B. `172.30.0.10`. Mehrere mit `;` trennen, Netze als `10.1.2.0/24` (höchstens /8) |
| `AllowedHosts` | *(Pflicht)* | Name(n), unter denen der Dienst aufgerufen wird, z. B. `rm.firma.ch` |
| `TZ` | – | Zeitzone für Zeitpläne (Sicherung, Heat), z. B. `Europe/Zurich` |

### Geheimnisse aus Dateien

Geheimnisse nicht als Umgebungsvariable setzen (sie sind mit `docker inspect` lesbar), sondern als Datei:

| Variable | Statt |
|---|---|
| `Auth__Oidc__ClientSecret_FILE=/run/secrets/oidc_client_secret` | `Auth__Oidc__ClientSecret` |
| `Https__CertificatePassword_FILE=/run/secrets/cert_password` | `Https__CertificatePassword` |
| `Database__Password_FILE=/run/secrets/db_password` | `Database__Password` |

Fehlt die angegebene Datei, startet der Container nicht (statt still ohne Geheimnis zu laufen).

## Datenbank

Ohne Angabe liegt die Datenbank lokal (SQLite) im Volume `/data`. Für Microsoft SQL Server, auch auf einer anderen
Maschine:

| Variable | Beispiel | Bedeutung |
|---|---|---|
| `Database__Provider` | `SqlServer` | `Sqlite` (Standard) oder `SqlServer` |
| `Database__Server` | `sqlhost.firma.ch`, `sqlhost\INST`, `sqlhost,1433` | SQL Server |
| `Database__Name` | `ReleaseMaster` | Datenbank (wird beim ersten Start eingerichtet, muss leer sein) |
| `Database__Auth` | `Sql` | Im Container SQL-Login empfohlen; `Windows` braucht Kerberos mit Keytab |
| `Database__User` | `relmaster` | SQL-Login |
| `Database__Password_FILE` | `/run/secrets/db_password` | Passwort aus einer Datei |
| `Database__Encrypt` | `Mandatory` | `Mandatory` (Standard) oder `Strict` (TDS 8) |

Die Verbindung ist immer verschlüsselt und das Zertifikat des SQL Servers wird geprüft. Ist es von einer internen
Zertifizierungsstelle, deren Stammzertifikat ins Image legen oder `Database__TrustServerCertificate: "true"` nur für
Tests setzen. Verbindung prüfen: `docker compose run --rm releasemaster db-test`. Einrichtung auf dem SQL Server
(Login, Rechte, Firewall): [SQLSERVER.md](SQLSERVER.md).

## TLS

### Empfohlen: am Reverse Proxy

Der Container nimmt im Proxy-Modus nur Anfragen an,

- die von einer Adresse aus `Server__TrustedProxies` kommen (alle anderen: 403, auch mit gefälschtem `X-Forwarded-For`),
- und für die der Proxy `X-Forwarded-Proto: https` meldet (sonst 403).

Ausgewertet werden nur `X-Forwarded-For` (Adresse für Sperren bei falschen Passwörtern und Protokolle) und
`X-Forwarded-Proto`. Den `Host` muss der Proxy unverändert weitergeben; `X-Forwarded-Host` wird bewusst ignoriert.

- **Caddy**: siehe Vorlage, macht das von selbst.
- **nginx**: `proxy_set_header Host $host; proxy_set_header X-Forwarded-For $remote_addr; proxy_set_header X-Forwarded-Proto https;`
- **Traefik**: setzt beides von selbst; `Server__TrustedProxies` = Adresse des Traefik-Containers.
- **IIS/ARR, F5, NetScaler**: X-Forwarded-For und X-Forwarded-Proto einschalten, Host-Kopfzeile erhalten.

Wichtig: Den Port 8080 des Containers **nicht** veröffentlichen (kein `ports:`), und in `Server__TrustedProxies`
die feste Adresse des Proxys eintragen, nicht das ganze Docker-Netz. Sonst kann sich jeder, der den Port erreicht,
als Proxy ausgeben.

### Alternative: TLS im Container

```yaml
environment:
  Server__BehindProxy: "false"
  Server__Port: "8443"
  Https__CertificatePath: /run/secrets/cert.pfx
  Https__CertificatePassword_FILE: /run/secrets/cert_password
ports:
  - "443:8443"
```

## Anmeldung

- **Lokal** und **OIDC (Entra ID)** funktionieren ohne Weiteres. Rückruf-Adresse: `https://rm.firma.ch/signin-oidc`.
  Für Container wird OIDC empfohlen.
- **Windows (Kerberos)** geht, ist aber aufwendiger: Dienstkonto im AD mit SPN `HTTP/rm.firma.ch`, Keytab dazu
  (`ktpass`), dann
  ```yaml
  environment:
    Auth__Mode: Windows
    Auth__InitialAdmin: vorname.name@FIRMA.CH
    KRB5_KTNAME: /run/secrets/rm.keytab
    KRB5_CONFIG: /etc/krb5.conf
  volumes:
    - ./krb5.conf:/etc/krb5.conf:ro
  ```
  Unter Linux liest der Container keine AD-Gruppen: `Auth__AdminGroup` greift hier nicht. Den ersten
  Administrator darum mit `Auth__InitialAdmin` festlegen (Schreibweise `benutzer@REALM`), weitere Rollen in der App
  vergeben. Ohne diese Angabe wird auf einem Server niemand automatisch Administrator.
  Hinter einem Proxy nur, wenn dieser die Anmeldung durchreicht (TCP/TLS-Passthrough); ein normaler HTTP-Proxy
  bricht Kerberos.

## Updates

Im Container ersetzt sich die App nicht selbst: Der Hinweis «Version … ist verfügbar» erscheint weiterhin, installiert
wird aber durch ein neues Image. Damit die Suche das private Repository sieht, unter Einstellungen › Updates einen
Lese-Token eintragen (siehe [UPDATES.md](UPDATES.md#privates-repository)); das ist ein anderer Token als der für GHCR.

```sh
docker compose pull && docker compose up -d
```

### Update-Knopf (optional, Watchtower)

Mit dem Helfer `updater` aus `deploy/docker/docker-compose.yml` zeigt Einstellungen › Updates «Container jetzt aktualisieren».
Release Master legt zuerst eine Sicherung an und bittet dann Watchtower per Web-Aufruf (mit Token) um das neue Image. Der
Docker-Zugriff liegt nur beim Helfer, nicht bei Release Master. Watchtower erneuert nur Container mit dem Label
`com.centurylinklabs.watchtower.enable=true` und hört nur im internen Netz. Mit einem festen Tag wie `0.2` holt es
die neueste 0.2.x. Einrichten: `updater` und die zwei Zeilen `Update__Watchtower…` einkommentieren, in beiden dasselbe Passwort.

Achtung: Wer den Docker-Socket hat, hat auf dem Server faktisch Root-Rechte. Deshalb ist der Helfer optional, auf ein
Image per Digest festgelegt (`nickfedor/watchtower`, gepflegter Fork; das ursprüngliche `containrrr/watchtower` wird seit
2024 nicht mehr aktualisiert) und das Image bewusst nur von Hand zu ändern. Der Docker-Socket sollte nur eingehängt werden,
wenn der Update-Knopf gebraucht wird.

Die Datenbank wird beim Start wie bei jedem Update angepasst. Vorher eine Sicherung machen (Einstellungen ›
Sicherung oder `docker compose exec releasemaster dotnet /app/ReleaseMaster.dll backup …`).

### Herkunft des Images prüfen

Jedes veröffentlichte Image ist mit [cosign](https://docs.sigstore.dev/cosign/) schlüsselos signiert (Identität des
GitHub-Actions-Laufs, Eintrag im öffentlichen Sigstore-Protokoll) und trägt eine SBOM sowie eine Build-Provenienz.
Es gibt keinen Schlüssel zu verwalten. Voraussetzung: cosign installiert (und `docker login ghcr.io`, falls das Paket privat ist):

```sh
cosign verify \
  --certificate-identity-regexp '^https://github.com/(?i:guykru/release-master)/\.github/workflows/build\.yml@refs/tags/v' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  ghcr.io/guykru/release-master:0.2.43
```

Ohne erfolgreiche Prüfung das Image nicht einsetzen. Zusätzlich lässt sich das Image per Digest
(`ghcr.io/guykru/release-master@sha256:…`) fest einbinden. Der Veröffentlichungslauf signiert mit bis zu 5 Versuchen
und bricht ab, wenn Sigstore nicht erreichbar ist (dann den Lauf wiederholen).

## Sichern

- Sicherungen aus der App landen im Volume (`/data/…`) oder in einem eigenen Volume, das als Ziel eingetragen wird.
- Zusätzlich das ganze Volume `rm-data` sichern, am besten bei gestopptem Container.
- `keys/` (Cookie-Schlüssel) liegt unverschlüsselt im Volume, geschützt nur durch die Rechte des Volumes; der Start
  meldet das mit der Warnung «No XML encryptor configured». Wer das Volume lesen kann, kann Sitzungen fälschen:
  Zugriff auf den Docker-Host entsprechend beschränken.

## Image selbst bauen

```sh
docker build --build-arg VERSION=0.2.43 -t release-master .
tools/container-smoke.sh release-master
```

## Beschreibung und Logo des Images

Das Image trägt Titel, Beschreibung, Quelle und Link zu dieser Anleitung als OCI-Labels (`docker inspect`). Auf der GHCR-Paketseite erscheinen Beschreibung und Quell-Repository (das Paket wird so mit dem Repository verknüpft). Ein eigenes Logo gibt es für ein gewöhnliches Image weder in Docker Desktop noch bei GHCR; Docker Desktop zeigt Logos nur bei Docker-Erweiterungen und Docker-Hub-Repositories.
