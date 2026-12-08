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

**Standardregel (Entscheid Guy, 8.12.2026):** Nach jeder gemergten Änderung auf `main` wird eine neue Version getaggt (nächste Patch-Nummer, z. B. `v0.2.1`), damit sich das Update in der App jederzeit testen lässt. Den Tag setzt Guy oder, nach seinem Go, Claude; die Umgebung der Cloud-Sitzungen blockiert Tag-Pushes teils.

```
git tag v0.2.0
git push origin v0.2.0
```

Der Bau erstellt das MSI und beide Mac-Pakete mit dieser Version, prüft sie wie immer, signiert sie mit
`UPDATE_SIGNING_KEY` und legt ein GitHub-Release mit Setups und `.sig`-Dateien an. Ohne Secret bricht der
Release-Schritt ab. Die Versionen von `main` heissen `0.1.<Laufnummer>`; ein Tag muss höher sein (z. B. ab
`v0.2.0`), sonst bieten installierte Versionen das Update nicht an.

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
   Versions-Tag an.
7. Empfohlen: Settings › Rules › Ruleset für `main` mit «Require a pull request before merging», und unter
   Settings › Code security «Dependabot security updates» einschalten.

Prüfen: Ein Tag wie `v0.2.0` startet den Bau; der Schritt «release» zeigt «Waiting for review» und läuft erst
nach der Freigabe. Die übrigen Schritte laufen ohne Schlüssel.

## Schlüssel wechseln

Neuen Schlüssel zusätzlich in `Embedded` eintragen, eine Version mit beiden Schlüsseln (signiert mit dem
alten) veröffentlichen, danach das Secret auf den neuen Schlüssel umstellen und den alten aus `Embedded`
entfernen. Betreiber mit eigenem Bau können weitere öffentliche Schlüssel in `config.json` unter
`Update:TrustedKeys` (Liste) eintragen; über die Oberfläche geht das bewusst nicht.
