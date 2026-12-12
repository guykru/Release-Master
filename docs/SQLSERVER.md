# Release Master mit Microsoft SQL Server

Im Servermodus liegt die Datenbank wahlweise

- **lokal** auf dem Release-Master-Server (SQLite, Standard, keine weitere Einrichtung), oder
- auf einem **Microsoft SQL Server**, auch auf einer anderen Maschine (SQL Server 2019 oder neuer, 2022 empfohlen).

Alle Funktionen sind mit beiden gleich: Audit-Kette, Siegel, Sicherung und Wiederherstellung aus der App.

## 1. Vorbereitung beim DBA

1. **Leere Datenbank** anlegen, z. B. `ReleaseMaster` (Wiederherstellungsmodell `FULL` für Sicherungen mit
   Zeitpunkt). Release Master legt beim ersten Start seine Tabellen selbst an und weigert sich, eine Datenbank zu
   verwenden, in der schon fremde Tabellen liegen.
2. **TLS**: Die Verbindung ist immer verschlüsselt, und Release Master prüft das Zertifikat des SQL Servers. Das
   Zertifikat muss auf den Namen lauten, unter dem der SQL Server angesprochen wird (z. B. `sqlhost.bank.local`),
   und von einer Stelle stammen, der der Release-Master-Server vertraut (interne CA).
3. **Firewall**: TCP **1433** (oder der feste Port der Instanz) vom Release-Master-Server zum SQL Server. Bei
   einer benannten Instanz besser einen festen Port setzen als den SQL Browser (UDP 1434) zu öffnen.

## 2. Anmeldung am SQL Server

Release Master braucht auf **seiner** Datenbank die Rolle `db_owner` (Tabellen anlegen und bei Updates ändern,
Wiederherstellung einer Sicherung). Auf dem SQL Server selbst sind keine Rechte nötig, also kein `sysadmin`.

### a) Windows: Computerkonto (einfachster Weg mit Active Directory)

Der Dienst läuft als `NT SERVICE\ReleaseMaster`. Im Netz meldet er sich mit dem **Computerkonto** des
Release-Master-Servers an, z. B. `BANK\RMSERVER01$`:

```sql
CREATE LOGIN [BANK\RMSERVER01$] FROM WINDOWS;
USE ReleaseMaster;
CREATE USER [BANK\RMSERVER01$] FOR LOGIN [BANK\RMSERVER01$];
ALTER ROLE db_owner ADD MEMBER [BANK\RMSERVER01$];
```

Gut zu wissen: Jeder andere Dienst auf diesem Server, der als Computerkonto ins Netz geht (z. B. «Netzwerkdienst»,
«Lokales System»), erhält damit ebenfalls Zugriff. Steht auf dem Server sonst nichts, ist das in Ordnung; sonst
ein eigenes Dienstkonto (gMSA) verwenden.

**Kerberos**: Für den SQL-Dienst muss ein SPN existieren, z. B. `MSSQLSvc/sqlhost.bank.local:1433` (prüfen mit
`setspn -Q MSSQLSvc/sqlhost.bank.local*`). Fehlt er, meldet der Verbindungstest «Anmeldung für ANONYMOUS LOGON
fehlgeschlagen» oder eine Anmeldung über NTLM.

### b) Windows: eigenes Dienstkonto (gMSA)

Ein gruppenverwaltetes Dienstkonto gehört nur Release Master; das Passwort verwaltet das AD selbst.

Beim AD-Admin:

```powershell
New-ADServiceAccount -Name svc-relmaster -DNSHostName svc-relmaster.bank.local `
  -PrincipalsAllowedToRetrieveManagedPassword "RMSERVER01$"
```

Auf dem Release-Master-Server (als Administrator):

```powershell
Install-ADServiceAccount svc-relmaster
Test-ADServiceAccount svc-relmaster        # muss True liefern
```

Dann im Setup im Schritt «Datenbank» bei Windows-Anmeldung das Dienstkonto `BANK\svc-relmaster$` eintragen, oder
ohne Dialog:

```powershell
msiexec /i ReleaseMaster.msi SERVICE_ACCOUNT=BANK\svc-relmaster$ ...
ReleaseMaster.exe configure --service-account 'BANK\svc-relmaster$'   # bestehende Installation, danach:
ReleaseMaster.exe dienstkonto
Restart-Service ReleaseMaster
```

Das Setup trägt das Konto beim Dienst ein, gibt ihm das Recht «Als Dienst anmelden» und behält die eingebaute
Dienst-SID (`NT SERVICE\ReleaseMaster`) im Token. Darum gelten alle Rechte auf Datenordner, Zertifikat und
Sicherungsordner unverändert. Das Konto steht in `config.json` und bleibt bei Updates erhalten. Zurück zum
eingebauten Konto: `--service-account Standard`.

Beim Einrichten kann das Setup (als SYSTEM) nicht als gMSA prüfen; es prüft dann nur Name und Port. Die Anmeldung
prüft der Dienst beim Start: Fehler stehen im Ereignisprotokoll (Quelle «ReleaseMaster»), und `/api/health`
meldet 503.

Bei Anmeldeart «Windows» für die Benutzer (Kerberos im Browser) gehört der SPN `HTTP/releases.bank.local` dann auf
das gMSA statt auf das Computerkonto.

Beim DBA wie unter a), nur mit `[BANK\svc-relmaster$]` statt des Computerkontos.

### c) SQL-Login (ohne Active Directory, Docker, Linux)

```sql
CREATE LOGIN relmaster WITH PASSWORD = '<langes, zufälliges Passwort>', CHECK_POLICY = ON;
USE ReleaseMaster;
CREATE USER relmaster FOR LOGIN relmaster;
ALTER ROLE db_owner ADD MEMBER relmaster;
```

Das Passwort steht nie im Klartext in der Konfiguration: Setup und `configure` legen es verschlüsselt ab
(Schlüssel im Datenordner, unter Windows zusätzlich mit DPAPI des Computers geschützt). Im Container kommt es aus
einer Secret-Datei (`Database__Password_FILE`). Es erscheint auch nicht im Installationsprotokoll.

## 3. Release Master einrichten

### Mit dem Installer

Servermodus wählen, im Schritt **Datenbank** «Microsoft SQL Server» ankreuzen und eintragen:

| Feld | Beispiel |
|---|---|
| SQL Server | `sqlhost.bank.local`, `sqlhost\INSTANZ` oder `sqlhost,1433` |
| Datenbank | `ReleaseMaster` (leer = `ReleaseMaster`) |
| Anmeldung | Windows (Computerkonto oder gMSA) oder SQL-Login mit Passwort |
| TLS nach TDS 8 | nur ankreuzen, wenn der SQL Server `Strict` verlangt (ab SQL Server 2022) |
| Zertifikat nicht prüfen | nur für Tests; im Betrieb nie |

Vor dem Start prüft das Setup die Verbindung Schritt für Schritt (Name, Port, Zertifikat, Anmeldung, Datenbank,
Rechte). Scheitert ein Schritt, bricht die Installation ab und nimmt die Einrichtung zurück; der Grund mit
Lösungshinweis steht in `C:\ProgramData\ReleaseMaster\setup.log`.

### Ohne Installer

```powershell
ReleaseMaster.exe configure --db SqlServer --db-server sqlhost.bank.local --db-name ReleaseMaster --db-auth Windows
ReleaseMaster.exe configure --db SqlServer --db-server sqlhost.bank.local --db-auth Sql --db-user relmaster --db-password "<Passwort>"
Restart-Service ReleaseMaster
```

Weitere Schalter: `--db-encrypt Mandatory|Strict`, `--db-trust-cert true` (nur Tests). Zurück auf lokal:
`configure --db Sqlite`. Ein Wechsel allein nimmt die Daten **nicht** mit (siehe Umzug); die bisherige Datenbank bleibt unverändert.

### Bestehende lokale Daten übernehmen (Umzug)

Läuft Release Master schon mit der lokalen Datenbank, nimmt der Wechsel auf SQL Server die Daten nicht von selbst
mit. Übernehmen so (als Administrator auf dem Server):

```powershell
Stop-Service ReleaseMaster
ReleaseMaster.exe configure --db SqlServer --db-server sqlhost.bank.local --db-auth Windows
ReleaseMaster.exe db-umzug
Start-Service ReleaseMaster
```

`db-umzug` prüft die lokalen Daten wie beim Wiederherstellen einer Sicherung (Aufbau, Audit-Kette, Siegelkette),
kopiert sie mit denselben IDs auf den SQL Server und prüft dort noch einmal Ketten und Anzahl. Es geht nur in eine
leere Datenbank. Der Umzug steht im Audit-Trail («Datenbank umgezogen»). Die lokale Datei bleibt unverändert
liegen; mit `configure --db Sqlite` arbeitet Release Master wieder mit ihr. Im Container:
`docker compose run --rm releasemaster db-umzug`.

Den Stand zeigt die App unter Einstellungen › Datenbank und Sicherung › Datenbank.

### Verbindung prüfen

```powershell
ReleaseMaster.exe db-test
```

Prüft mit den eingetragenen Angaben, als das Konto, das den Befehl startet. Um genau wie der Dienst zu prüfen,
den Befehl als dieses Konto ausführen (z. B. mit `psexec -s` für das Computerkonto). Zeigt pro Schritt «ok» oder
den Fehler mit Lösung, bei Windows-Anmeldung auch, ob Kerberos verwendet wird.

### Docker

Siehe [DOCKER.md](DOCKER.md#datenbank): `Database__Provider`, `Database__Server`, `Database__Name`,
`Database__Auth: Sql`, `Database__User`, `Database__Password_FILE`.

## 4. Betrieb

- **Sicherung**: Die Sicherung in der App (Admin › Sicherung) funktioniert auch mit SQL Server und erzeugt eine
  portable Kopie (Datei im Sicherungsordner, mit Herkunftsnachweis). Zusätzlich sichert der DBA die Datenbank wie
  gewohnt (Full + Log).
- **Wiederherstellen** aus der App ersetzt den Inhalt der SQL-Server-Datenbank durch die Sicherung und prüft danach
  die Audit- und Siegelkette.
- **Eine Instanz pro Datenbank**: Mehrere Release-Master-Server auf derselben Datenbank (Web-Farm) werden nicht
  unterstützt.
- `/api/health` meldet 503, solange der SQL Server nicht erreichbar ist (für Überwachung und Load Balancer).

## 5. Häufige Fehler

| Meldung | Ursache und Lösung |
|---|---|
| Anmeldung für `NT AUTHORITY\ANONYMOUS LOGON` fehlgeschlagen | SPN `MSSQLSvc/…` fehlt oder ist doppelt (`setspn -X`). |
| Anmeldung für `BANK\RMSERVER01$` fehlgeschlagen (18456) | Login fehlt auf dem SQL Server (Abschnitt 2). |
| Datenbank kann nicht geöffnet werden (4060) | Datenbank fehlt oder Benutzer fehlt in der Datenbank. |
| Zertifikatskette nicht vertrauenswürdig | Stammzertifikat der internen CA auf dem Release-Master-Server installieren. Name im Zertifikat muss zum Servernamen passen. |
| Server nicht gefunden / Zeitüberschreitung | Name, Port oder Firewall; bei Instanz festen Port angeben (`sqlhost,1433`). |
| Datenbank enthält fremde Tabellen | Leere Datenbank verwenden. |
