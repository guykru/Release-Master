# Updates veröffentlichen

Release Master installiert Updates nur, wenn die Setup-Datei mit dem Update-Schlüssel des Herausgebers
signiert ist. So bleibt eine fremde oder veränderte Datei draussen, auch wenn jemand das GitHub-Konto oder
eine Download-Seite manipuliert.

## Wer installiert

Die App lädt das Update, prüft die Signatur und legt eine Sicherung an. Installieren darf sie selbst nicht:
Das übernimmt der **Update-Helfer**, dieselbe Programmdatei mit vollen Rechten (`ReleaseMaster updater`).

- Windows: Dienst «Release Master Update» (`ReleaseMasterUpdate`, LocalSystem, Start bei Bedarf).
- macOS: LaunchDaemon `ch.releasemaster.updater` (root), startet, sobald im Ordner `update-auftrag` des
  Datenverzeichnisses ein Auftrag liegt.

Der Auftrag enthält nur Dateiname, Signatur und Benutzer. Der Helfer kopiert das Setup in seinen eigenen Ordner,
prüft dort Signatur (eingebaute Schlüssel und `Update:TrustedKeys` aus `config.json`), System und Version noch
einmal und installiert erst dann. Protokolle: `C:\ProgramData\ReleaseMaster-Update\status` bzw.
`/Library/Application Support/ReleaseMaster-Update/status`.

## Privates Repository

Ist das Repository privat, liefert GitHub Release-Infos und Dateien nur mit Anmeldung. Die App holt sie dann über die
API (`/repos/…/releases/latest`, Dateien über `/releases/assets/{id}` mit `Accept: application/octet-stream`) und
sendet dazu einen **Lese-Token**:

1. Auf GitHub: Settings › Developer settings › Personal access tokens › **Fine-grained tokens** › Generate new token.
   Resource owner: Besitzer des Repositorys. Repository access: **Only select repositories**, nur dieses.
   Permissions: Repository › **Contents: Read-only** (Metadata: Read-only kommt automatisch). Sonst nichts. Ablaufdatum setzen.
2. In Release Master unter Einstellungen › Updates in «Lese-Token für privates Repository» einfügen und speichern.
3. «Jetzt suchen». Meldet die Suche «Lese-Token nötig» oder «kein Zugriff», passt der Token nicht zum Repository.

Schutz des Tokens:

- Gespeichert mit ASP.NET Data Protection in der Tabelle `settings` (unter Windows sind die Schlüssel mit DPAPI des
  Computers geschützt). Er wird nie an den Browser zurückgegeben; im Audit steht nur «Lese-Token gesetzt/entfernt».
- Gesendet wird er nur an `https://api.github.com/`. Die Datei selbst liefert GitHub als Weiterleitung auf einen
  kurzlebigen Speicher-Link; dieser Weiterleitung folgt die App selbst, nur über HTTPS und **ohne** Token.
- Eine Sicherung enthält nur den verschlüsselten Wert. Auf einem anderen Server ist er nicht lesbar; die Seite meldet
  das, und der Token muss neu eingetragen werden.
- Am Update-Helfer ändert sich nichts: Er bekommt die fertig geladene Datei und prüft die Signatur wie bisher.
  Ein Token öffnet nur den Download, er ersetzt keine Signaturprüfung.

Ohne Internet oder ohne Token geht weiterhin «Update per Datei» (Setup und `.sig` aus dem Release hochladen).

## Einmalig: Schlüssel erzeugen

Auf dem eigenen Rechner (macOS oder Linux, `openssl` ist dabei):

```
openssl ecparam -genkey -name prime256v1 -noout -out rm-update.pem
openssl ec -in rm-update.pem -pubout
```

1. Den Inhalt von `rm-update.pem` (privater Schlüssel) als Secret `UPDATE_SIGNING_KEY` der **Umgebung `release`**
   speichern (siehe «Signierschlüssel schützen» unten), nicht als Secret des ganzen Repositorys.
2. Die Datei `rm-update.pem` sicher aufbewahren (Passwort-Tresor, offline). Nie ins Repository, nie per Chat
   oder Mail.
3. Den öffentlichen Schlüssel (Ausgabe des zweiten Befehls, `-----BEGIN PUBLIC KEY-----` …) in
   `src/ReleaseMaster/Update/UpdateKeys.cs` unter `Embedded` eintragen. Ab der nächsten Version, die diesen
   Schlüssel enthält, sind Updates aus der App eingeschaltet.

## Eine Version veröffentlichen

**Automatisch nach jedem Merge (Entscheid Guy, 8.12.2026):** Jede gemergte Änderung auf `main` bekommt
von GitHub selbst eine neue Version, niemand muss ein Tag setzen. Der Job `version-tag` im Bau wartet auf die
Tests, nimmt das höchste Tag `vX.Y.Z` und setzt die nächste Patch-Nummer (z. B. `v0.2.0` → `v0.2.1`) auf den
Merge-Commit. Danach startet er den Bau für dieses Tag. Der erstellt das MSI und die Mac-Pakete mit dieser
Version, prüft sie wie immer, signiert sie mit `UPDATE_SIGNING_KEY` und legt ein GitHub-Release mit Setups und
`.sig`-Dateien an. Den Download-Link zeigt die Zusammenfassung des Laufs; die neueste Version liegt immer unter
`https://github.com/guykru/release-master/releases/latest`.

- Commits mit `[skip ci]` (README-Bilder) bekommen keine Version.
- Hat die Umgebung `release` «Required reviewers», wartet jedes Release weiter auf die Freigabe
  (Actions › Lauf › «Review deployments»).
- Beim Push auf `main` selbst laufen Windows- und Mac-Bau nicht mehr; sie laufen im Pull Request und im
  Versions-Lauf. So braucht jede Änderung den knappen Mac-Runner nur einmal nach dem Merge.
- Schlägt das Release fehl, bleibt das Tag stehen. Den Lauf unter Actions neu starten, oder mit der nächsten
  Änderung kommt die nächste Nummer.

Eine grössere Version (z. B. `v0.3.0` oder `v1.0.0`) setzt Guy von Hand; danach zählt die Automatik von dort
weiter:

```
git tag v0.3.0
git push origin v0.3.0
```

Ohne Secret bricht der Release-Schritt ab. Die Versionen aus Pull Requests heissen `0.1.<Laufnummer>`; ein Tag
muss höher sein (ab `v0.2.0`), sonst bieten installierte Versionen das Update nicht an.

Von Hand signieren (z. B. für einen eigenen Bau):

```
RM_UPDATE_SIGNING_KEY="$(cat rm-update.pem)" ReleaseMaster sign-update ReleaseMaster-0.2.0.msi 0.2.0
```

## Signierschlüssel schützen

Wer mit diesem Schlüssel signieren kann, kann auf allen installierten Servern Software mit vollen Rechten
ausführen. Deshalb liegt er nur in der Umgebung `release`, und nur der Release-Schritt des Baus bekommt ihn.
Einmalig in GitHub einzurichten (nur der Besitzer des Repositorys kann das):

1. Settings › Environments › `release` öffnen (neu anlegen, falls sie fehlt).
2. «Required reviewers» einschalten und sich selbst eintragen. Jeder Release-Lauf wartet dann auf eine Freigabe.
3. «Deployment branches and tags» auf «Selected branches and tags» stellen und eine Regel vom Typ **Tag** mit
   dem Muster `v*` hinzufügen. Läufe von Branches bekommen den Schlüssel dann nie.
4. Unter «Environment secrets» das Secret `UPDATE_SIGNING_KEY` mit dem Inhalt von `rm-update.pem` anlegen.
5. Danach unter Settings › Secrets and variables › Actions das gleichnamige **Repository**-Secret löschen.
   Solange es dort steht, kann jeder Lauf es lesen, auch von einem Branch.
6. Settings › Rules › Rulesets › New tag ruleset: Ziel `v*`, «Restrict creations», «Restrict updates» und
   «Restrict deletions» einschalten, sich selbst als Ausnahme (Bypass) eintragen. So legt niemand sonst ein
   Versions-Tag an. Weil die Tags nach einem Merge vom Bau selbst kommen, muss auch «GitHub Actions» als
   Ausnahme eingetragen sein; sonst bricht der Job `version-tag` ab und es entsteht keine Version.
7. Empfohlen: Settings › Rules › Ruleset für `main` mit «Require a pull request before merging», und unter
   Settings › Code security «Dependabot security updates» einschalten.

Prüfen: Ein Merge auf `main` (oder ein Tag von Hand) startet den Versions-Bau; der Schritt «release» zeigt «Waiting for review» und läuft erst
nach der Freigabe. Die übrigen Schritte laufen ohne Schlüssel.

## Schlüssel wechseln

Neuen Schlüssel zusätzlich in `Embedded` eintragen, eine Version mit beiden Schlüsseln (signiert mit dem
alten) veröffentlichen, danach das Secret auf den neuen Schlüssel umstellen und den alten aus `Embedded`
entfernen. Betreiber mit eigenem Bau können weitere öffentliche Schlüssel in `config.json` unter
`Update:TrustedKeys` (Liste) eintragen; über die Oberfläche geht das bewusst nicht.
