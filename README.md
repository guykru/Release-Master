<img src="docs/logo.svg" width="72" alt="Logo von Release Master: Schild mit Zeitleiste">

# Release Master

**Release Notes, Freigabe und Prüfnachweis in einem Werkzeug, das vollständig bei Ihnen läuft.**

Release Master ersetzt Release Notes aus Word und PDF durch ein gemeinsames Board im Browser. Ein Release
wird gesammelt, geprüft, mit Vier-Augen-Prinzip freigegeben, versiegelt, an die richtigen Leute verteilt und
bleibt für die Revision nachweisbar. Alles läuft als Dienst mit eigener Datenbank auf Ihrem Server oder
Rechner (Windows oder macOS). Es braucht keine Cloud und keinen Datenbankserver, und keine Daten verlassen
Ihr Netz.

Gebaut für IT-Dienstleister mit ISO 27001 und Bankkunden unter FINMA. Dort zählt nicht nur, *was* sich
ändert, sondern auch, *wer* es geprüft und freigegeben hat und *wer* es zur Kenntnis genommen hat.

![Release-Cockpit mit Gates, Bereitschaft und offenen Aufgaben](docs/screenshots/cockpit.png)

## Warum Release Master

| Bisher | Mit Release Master |
|---|---|
| Word-Dokument per Mail, mehrere Fassungen im Umlauf | Ein Board, eine Fassung; jede Änderung mit Name und Zeit im Audit-Trail |
| Freigabe per «OK» in einer Mail | Go erst, wenn alle Gates erfüllt sind, durch eine zweite Person, versiegelt mit SHA-256 |
| PDF im Anhang, niemand weiss, wer es gelesen hat | Persönlicher Link je Empfänger, Fassung je Zielgruppe, Bestätigung «gelesen und verstanden» |
| Für die Revision Unterlagen zusammensuchen | Prüfer-Modus mit Nachweis-Paket (ZIP mit Prüfsummen) und befristetem Lese-Link |

Vergleichbare Werkzeuge decken jeweils einen Teil ab: Release Notes (z. B. LaunchNotes, Beamer), Freigabe-Gates
(Azure DevOps, ServiceNow) oder Prüfnachweise (GitLab Release Evidence). Release Master bringt alles zusammen
und läuft on-premise.

## Ablauf eines Release

1. **Sammeln:** Einträge auf dem Board erfassen oder aus Word, Excel und CSV importieren; betroffene Applikationen aus der Applikationsliste verknüpfen.
2. **Bearbeiten:** Ein Klick auf eine Karte öffnet das Detail-Panel mit den Texten für IT-Betrieb,
   Fachbereich und Management, dem Überblick und den Kommentaren.
3. **Planen:** Im Kalender ein Datum ausserhalb der Freeze-Fenster wählen; Konflikte meldet die App vorher.
4. **Gates erfüllen:** Das Cockpit zeigt, was vor dem Go fehlt und wer es erledigen muss.
5. **Go oder No-Go:** Eine Person mit der Rolle Freigeber erteilt das Go. Die Fassung wird eingefroren und versiegelt.
6. **Verteilen:** Jeder Empfänger erhält einen persönlichen Link zu seiner Fassung. Der Link gilt 90 Tage.
7. **Kenntnisnahme:** Empfänger bestätigen «gelesen und verstanden» oder stellen eine Frage.
8. **Nachweisen:** Prüfer-Modus mit Kette prüfen, Nachweis-Paket und Zeitreise.

<table>
<tr><td><img src="docs/screenshots/board-panel.png" alt="Board mit Detail-Panel und Texten je Zielgruppe"><br><sub>Board mit Detail-Panel</sub></td>
<td><img src="docs/screenshots/kalender.png" alt="Change-Kalender mit Freeze-Fenster und Konfliktprüfung"><br><sub>Change-Kalender mit Freeze-Fenster</sub></td></tr>
<tr><td><img src="docs/screenshots/verteilen.png" alt="Verteilen mit Stand der Kenntnisnahme je Zielgruppe"><br><sub>Verteilen und Kenntnisnahme</sub></td>
<td><img src="docs/screenshots/empfang.png" alt="Seite für Empfänger mit Bestätigung"><br><sub>Was der Empfänger sieht (ohne Anmeldung)</sub></td></tr>
<tr><td><img src="docs/screenshots/release-notes.png" alt="Fertige Release Notes mit PDF-Knopf bei jedem Release"><br><sub>Fertige Release Notes</sub></td>
<td><img src="docs/screenshots/release-notes-pdf.png" alt="Erste Seite des PDF im neuen Design"><br><sub>So sieht das PDF aus</sub></td></tr>
<tr><td><img src="docs/screenshots/pruefer.png" alt="Prüfer-Modus mit Zeitreise und Nachweis-Paket"><br><sub>Prüfer-Modus</sub></td>
<td><img src="docs/screenshots/befehlspalette.png" alt="Suche mit Strg K"><br><sub>Suchen mit Strg K</sub></td></tr>
</table>

## Funktionen

### Planen und freigeben

| | |
|---|---|
| **Release-Cockpit** | Beantwortet die Frage «Dürfen wir live gehen?»: Bereitschaft in Prozent, Ablauf in sechs Phasen, eine Liste «Zu tun» (was das Go blockiert, Neues vom Autopiloten, Warnungen, Aufgaben mit Namen; Filter «Nur meine»), Risiko nach betroffenem System. |
| **Release-Gates** | Vor dem Go müssen erfüllt sein: alle Einträge vollständig, Rollback bei hohem Risiko getestet, alle Einträge von einer zweiten Person geprüft, Einführungsdatum ausserhalb jedes Freeze-Fensters, Texte für alle Zielgruppen. Mit Ticket-System zusätzlich: alle Changes der Einträge vom CAB genehmigt. Einzelne Einträge dürfen als begründete Ausnahme ohne CAB-Freigabe ins Release; das Gate nennt sie, der Audit-Trail und die versiegelte Fassung halten Begründung, Person und Zeit fest. |
| **Entwürfe löschen** | Im Cockpit, als Autor oder Administrator, mit Eingabe des Namens zur Bestätigung. Nur solange das Release nie versiegelt wurde; der Audit-Trail behält den Vermerk. Versiegelte Releases bleiben als Nachweis erhalten und werden archiviert. |
| **Go und No-Go** | Das Go versiegelt die Fassung. Ein No-Go braucht eine Begründung, die im Audit-Trail steht. Wird das Einführungsdatum nach dem Go verschoben, ist das Release wieder offen und braucht ein neues Go. |
| **Vier-Augen-Prinzip** | Wer mitgeschrieben hat, darf nicht freigeben, auch nicht als Administrator. Unter Einstellungen › Freigabe einstellbar: «Streng» (Standard), «Mit Begründung» oder «Aus». Jede Ausnahme steht im Audit-Trail und im Siegel; eine Lockerung bestätigt eine zweite administrierende Person. Für Bankkunden unter FINMA ist «Streng» meist Pflicht. |
| **Einfacher Modus** | Unter Einstellungen › Arbeitsweise umschaltbar: nur Releases anlegen, Einträge mit Titel und Beschreibung erfassen und mit «Als PDF veröffentlichen» eine versiegelte Fassung ins Archiv legen. Zwei Phasen (Entwurf, Veröffentlicht); Gates, Vier-Augen-Freigabe, Go-Live, Verteilen und Prüfer-Modus sind ausgeblendet, nicht gelöscht. Veröffentlichen darf jeder Autor; PDF und Siegel vermerken «einfacher Modus». Einschalten bestätigt eine zweite administrierende Person, zurück zum vollen Ablauf gilt sofort. Für Bankkunden unter FINMA meist nicht geeignet. |
| **Demo-Modus** | Unter Einstellungen › Demo-Modus (nur Administratoren, Bestätigung durch Eintippen von «DEMO»): Alle arbeiten mit erfundenen Beispieldaten in einer eigenen Demo-Datenbank (Ordner `demo` im Datenverzeichnis). Die sieben Dateien aus `tools/beispiele/ReleaseMaster-Testdaten.zip` laufen durch die normalen Importe; dazu kommen drei Releases (versiegelt, in Prüfung, Entwurf), «Immer dabei»-Applikationen, Kurznamen und ein Freeze-Fenster. Die echte Datenbank, ihre Audit-Kette, Siegel und Kundenkartei bleiben unberührt; Sicherungen, Abgleich mit dem Ticket-System und Vorankündigungen laufen im Hintergrund auf den echten Daten weiter. Aus der Demo gehen keine E-Mails, Anfragen ans Ticket-System oder an die KI hinaus, Sicherung und Updates sind gesperrt, jede Seite trägt ein oranges Band und jedes PDF das Wasserzeichen «DEMO». Nur Ein- und Ausschalten steht im echten Audit-Trail. |
| **Risiko-Ampel** | Aus Auswirkung, Unterbrechung und Rollback: Niedrig, Mittel oder Hoch. |
| **Vollständigkeits-Check** | Ticket, Testnachweis, verantwortliche Person und Rollback je Eintrag. |
| **Testnachweis per Klick** | Menü «Einfügen» am Feld: Ticket des Eintrags (Vorschlag, wenn eines eingetragen ist), heutiges Datum (sonst Vorschlag), ein anderes Ticket suchen oder ein Dokument hochladen. Dokumente: PDF, PNG, JPG, Word und Excel ohne Makros, Text und Mail (EML), höchstens 20 MB je Datei und 5 je Eintrag; geprüft wird der Inhalt, nicht nur die Endung. Sie liegen in der Datenbank und reisen so mit Sicherung, Wiederherstellung, Umzug und SQL Server mit. Hochladen, Herunterladen und Entfernen stehen mit Prüfsumme im Audit-Trail; Hochladen oder Entfernen hebt eine Freigabe des Eintrags auf, im archivierten Release ist beides gesperrt. Download immer als Anhang; nie in Kundenansicht, Empfänger- oder Prüfer-Links oder KI-Daten. |
| **Speziell zu testen** | Häkchen mit Testhinweis pro Eintrag, auch beim Anhängen aus dem Ticket-System. Erscheint hervorgehoben im Cockpit, in den Release Notes und im PDF. |
| **Kurznamen für Tickets** | Lange Titel aus dem Ticket-System bekommen einen kurzen Namen (was und warum). Eine Regel schlägt ihn vor (ohne «_ », Service-Request-Nummer und Serverlisten), die KI auf Klick, eine Person bestätigt. Der Originaltitel bleibt aufklappbar und steht im Anhang der vollständigen PDF-Fassung. |
| **Change-Kalender** | Releases aller Kunden, Freeze-Fenster, Wartungstage und eigene Termine auf einer Fläche. Vor dem Verschieben prüft die App Freeze, Wartungstag und andere Releases desselben Kunden. |
| **Kundenkartei** | Bibliothek › Kunden: pro Kunde Kurzname, Namen im Ticket-System, Kontakte und Empfänger, eigene Freeze-Fenster, Release-Rhythmus, Logo für das PDF, Applikationen, Prüfer-Links und Inventar. Bestehende Kunden aus Releases, Applikationsliste und Prüfer-Links übernimmt die App beim Update selbst; der Kundenname bleibt überall gültig. Ein neues Release bekommt Kontakte und Vorankündigung aus der Kartei. |
| **Release-Rhythmus** | Pro Kunde z. B. «jeden 3. Donnerstag, Anlage 21 Tage vorher». Die App legt jeden Termin genau einmal selbst an, mit «Immer dabei»-Applikationen, Kontakten und Autopilot-Entwurf. |
| **Release-Autopilot** | Stellt den Entwurf selbst zusammen: vom CAB genehmigte Changes im Zeitfenster seit dem letzten Release des Kunden, Applikationen «Immer dabei» ohne Eintrag, neue Updates und Versionen aus dem Server-Inventar, gelöste Incidents. Zeigt auch, was er bewusst weggelassen hat (nicht genehmigt, ohne Datum, anderer Kunde). Testnachweis und Rollback übernimmt er nie aus früheren Releases. |
| **Autopilot im Cockpit** | Der Autopilot läuft jede Stunde still mit. In der Liste «Zu tun» im Cockpit steht «Neu vom Autopiloten» mit der Begründung je Vorschlag; «Übernehmen» legt den Eintrag an und gilt als Bestätigung, «Nicht dabei» blendet ihn aus (bei Inventar-Vorschlägen auf Wunsch «Nie mehr für diesen Kunden»). Ändert jemand Art, Auswirkung, Unterbrechung oder Verantwortlich eines Autopilot-Eintrags, merkt er sich das pro Kunde und Applikation; was er gelernt hat, lässt sich ansehen und vergessen. |
| **Bis Go fehlt noch** | Eine Liste statt Ampeln: jede Lücke mit ihrer Lösung, z. B. Verantwortliche Person oder Testnachweis aus dem Change übernehmen, alle vollständigen Einträge zur Prüfung geben, Einführung auf den nächsten freien Tag nach dem Freeze verschieben. Ein Klick nutzt die gewohnten Schnittstellen mit ihren Rechten und ihrem Audit. |
| **Aufpassen, aus der Geschichte** | Warnt mit Beleg, wenn dieselbe Applikation beim Kunden nach früheren Updates zurückgerollt wurde, Incidents in der Hypercare oder Abweichungen im Soll/Ist hatte, wenn es bei einem anderen Kunden kürzlich Probleme gab oder ein Windows-Update anderswo Ärger machte. Ein Klick setzt «Speziell testen» mit Hinweis. Dazu Konflikte am Einführungstag. |
| **Hypercare-Wächter** | Nach dem Go-Live (bis «Hypercare bis», sonst 72 Stunden) erscheinen neue Incidents zu Applikationen des Release und des Kunden von selbst im Cockpit. Ab zwei offenen kommt ein wichtiger Tipp «Rollback prüfen?». «Gehört nicht dazu» löst die Zuordnung. |
| **Ihre Woche** | Oben auf «Mein Tag»: welche Releases in den nächsten 14 Tagen blockiert oder bereit sind, neue Vorschläge des Autopiloten, Incidents nach dem Go-Live, Soll/Ist der letzten Woche und kommende Freeze-Fenster. Nur Regeln, keine KI. |
| **Release Notes für 3 Leser (KI)** | Im Cockpit unter ⋯ «Release Notes mit KI entwerfen»: ein Klick erstellt mit dem eigenen KI-Schlüssel Entwürfe für Kunde und Fachbereich, IT-Betrieb und Geschäftsleitung. Namen werden vorher maskiert, Prüfungen zeigen fehlende Unterbrüche oder Ticketnummern im Kundentext. «Mit KI entwerfen» in der Liste «Zu tun» füllt fehlende Fachtexte, nur leere Felder, erst nach Anhaken. |
| **Fragen Sie das Release (KI)** | Frage in Alltagssprache («Was blockiert das Go?», «Was ging beim letzten Update schief?»). Die Antwort nennt ihre Quellen (Eintrag, Bis Go fehlt noch, frühere Releases) und schlägt höchstens eine Aktion vor, die erst mit Klick ausgeführt wird. Nur Daten dieses Release und der letzten drei Releases des Kunden, maskiert. |
| **Nur bestätigen** | Vorschläge des Autopiloten kommen als Stapel: Enter bestätigt, E bearbeitet, S überspringt. Ein eigenes Gate hält das Go (und im einfachen Modus das Veröffentlichen) zurück, bis jeder Vorschlag von einer Person bestätigt ist; die bestätigende Person wird Autor und darf ihn nicht selbst freigeben. |
| **Soll/Ist nach Go-Live** | Vergleicht geplante Versionen und KBs mit dem Inventar nach der Einführung: Abweichung, ungeplante Änderung, fehlt. Prüfer oder Freigeber versiegeln das Ergebnis als Nachweis (verkettet, unveränderlich); es liegt im Nachweis-Paket. |

### Schreiben und zusammenarbeiten

| | |
|---|---|
| **Board** | Spalten Entwurf, In Prüfung, Freigegeben. Jede Karte zeigt Risiko, Vollständigkeit, Kommentare und wer gerade daran arbeitet. Filter nach Zielgruppe und «Nur Änderungen seit Freigabe». |
| **Detail-Panel** | Texte für IT-Betrieb, Fachbereich und Management nebeneinander, dazu Überblick und Kommentare, ohne die Seite zu verlassen. |
| **Assistent** | Schlägt Fach- und Management-Texte aus dem IT-Text vor. Entweder mit einem Sprachmodell-Server in Ihrem Netz (z. B. Ollama oder vLLM) oder über das Firmenkonto bei Claude (Anthropic), Azure OpenAI oder OpenAI. Bei einem Anbieter hinterlegt jede Person ihren eigenen Schlüssel; private Konten sind nicht vorgesehen. Ohne Einrichtung ist er ausgeblendet. |
| **Import** | Word (.docx), Excel (.xlsx) und CSV werden auf dem Server gelesen. Jeder erkannte Eintrag erhält eine Ampel für die Sicherheit der Erkennung. |
| **Kommentare und Präsenz** | Kommentare mit `@Benutzername`. Sperre während der Bearbeitung, Revisionen gegen Überschreiben, Anzeige, wer gerade aktiv ist. |
| **Release-Diff und Zeitleiste** | Was sich seit der letzten Freigabe geändert hat; alle Releases eines Kunden in zeitlicher Folge. |
| **Suchen mit Strg K** | Releases, Einträge, Applikationen, Listen und Seiten finden, auf dem Mac mit Cmd K. |

### Applikationsliste und eigene Listen

| | |
|---|---|
| **Inventar** | Alle Applikationen je Kunde mit Version, Verantwortlichen, Kritikalität (sehr hoch, hoch, mittel, tief), Status, Lieferant, Datenklasse, Betriebszeit und Beschreibung. Spalten ohne eigenes Feld bleiben als «Weitere Angaben» erhalten und sind durchsuchbar. |
| **Version nach dem Release** | Schon beim Hinzufügen einer Applikation zum Release fragt ein Popup nach der neuen Version (vorbelegt mit der Zielversion; leer, wenn sie gleich bleibt). Sie steht im Cockpit, in Release Notes und PDF («24.4 → 24.10») und gehört zur versiegelten Fassung. Nach der Nachbetrachtung (erfolgreich oder mit Problemen) schreibt die App sie ohne Rückfrage in die Applikationsliste zurück; für Applikationen ohne festgehaltene Version fragt das Cockpit. Jede Applikation zeigt «Zuletzt aktualisiert in» mit Release und Datum und einen Versionsverlauf. Ein Rollback (Go-Live oder Nachbetrachtung) setzt übernommene Versionen auf den Stand davor zurück, sofern sie seither niemand geändert hat. |
| **Ganze Datei importieren** | Eine Excel- oder Word-Datei wird mit allen Blättern, Tabellen und Spalten gelesen. Je Blatt wählen Sie das Ziel: Applikationsliste, eigene Liste, Formular oder überspringen; Release Master schlägt es vor. Alle Blätter werden in einem Schritt gespeichert: scheitert eines, bleibt alles wie vorher. «Datei entfernen» verwirft eine geladene Datei, ohne etwas zu speichern. |
| **Eigene Listen** | Tabellen wie Server oder Kontakte mit allen Spalten der Datei, unter «Listen» durchsuchbar. Mit Schlüsselspalte erkennt ein späterer Import Zeilen wieder (neue kommen dazu, leere Zellen ändern nichts), ohne Schlüssel ersetzt er den Inhalt. |
| **Formulare** | Tabellen mit nur einer Zeile, etwa ein Unterzeichnungsblatt, werden als Feld und Wert gespeichert («Leiter Betrieb: Peter Gerber»). Absätze in Word-Zellen bleiben erhalten. |
| **Import in die Applikationsliste** | In vier Schritten: Datei und Ziele wählen (Excel, Word, CSV), Spalten zuordnen mit Vorschlag und Übersetzung eigener Stufen («Stufe 1» → sehr hoch), Vorschau mit Neu, Geändert (alt → neu) und Fehlern, Speichern. Name und Kunde erkennen eine Applikation wieder: ein zweiter Import aktualisiert, statt doppelt anzulegen; leere Zellen überschreiben nichts. Die Zuordnung lässt sich als Vorlage merken. Fehlt eine Applikation in der Datei, bleibt sie unverändert oder wird auf Wunsch ausser Betrieb gesetzt, aber nur beim Kunden der Datei. |
| **Export nach Excel und PDF** | Die angezeigte Liste (Suche, Kunde, ausser Betrieb) mit allen Feldern herunterladen. In Excel ist jede «Weitere Angabe» eine eigene Spalte, die Spaltentitel entsprechen den Feldern: die Datei lässt sich bearbeiten und wieder importieren. Das PDF ist im Querformat, mit Beschreibung und weiteren Angaben unter jeder Applikation. Jeder Export steht im Audit-Trail. |
| **Verknüpfung mit Releases** | Im Cockpit hält «Betroffene Applikationen» fest, was ein Release betrifft. Das Detail einer Applikation zeigt ihre Releases und woher jeder Wert stammt (Datei, Blatt, Zeile). Jedes importierte Blatt ist ein Eintrag im Audit-Trail mit Prüfsumme der Datei. |

<table>
<tr><td><img src="docs/screenshots/applikationen.png" alt="Applikationsliste mit Detail und verknüpften Releases"><br><sub>Applikationsliste mit Detail</sub></td>
<td><img src="docs/screenshots/app-import-spalten.png" alt="Import: Spalten zuordnen und Werte übersetzen"><br><sub>Import: Spalten zuordnen</sub></td></tr>
<tr><td><img src="docs/screenshots/app-import-vorschau.png" alt="Import: Vorschau mit neuen, geänderten und fehlerhaften Zeilen"><br><sub>Import: Vorschau vor dem Speichern</sub></td>
<td><img src="docs/screenshots/app-import-datei.png" alt="Import: Ziel je Tabellenblatt wählen"><br><sub>Import: Ziel je Blatt wählen</sub></td></tr>
<tr><td><img src="docs/screenshots/import-word.png" alt="Word-Datei mit drei Tabellen: Liste, Applikationsliste und Formular"><br><sub>Word: Unterzeichnung als Formular</sub></td>
<td><img src="docs/screenshots/import-liste.png" alt="Eigene Liste mit Name und Schlüsselspalte"><br><sub>Eigene Liste mit Schlüsselspalte</sub></td></tr>
<tr><td><img src="docs/screenshots/listen.png" alt="Übersicht der eigenen Listen und Formulare"><br><sub>Listen</sub></td>
<td><img src="docs/screenshots/formular.png" alt="Formular aus einem Unterzeichnungsblatt"><br><sub>Formular mit Feld und Wert</sub></td></tr>
</table>

### Verteilen und nachweisen

| | |
|---|---|
| **Fassungen je Zielgruppe** | IT-Fassung mit technischen Details, Fachfassung für die Bank, Management-Kurzfassung mit den Einträgen ab mittlerem Risiko und allen Breaking Changes. |
| **Kenntnisnahme** | Empfänger je Zielgruppe erfassen, nach dem Go verteilen. Jeder Link ist persönlich und wird nur als Prüfwert gespeichert. Erinnern erzeugt einen neuen Link, der alte wird ungültig. Eine neue Fassung wird neu verteilt; frühere Bestätigungen zählen dann nicht mehr. Versand über Ihren Mailserver oder einen Ablageordner, sonst zeigt die App die Links zum Kopieren. |
| **Versiegeltes Archiv** | Jede Fassung wird mit SHA-256 versiegelt und mit der vorherigen verkettet. Download als PDF/A (geprüft mit veraPDF) oder HTML. |
| **Fertige Release Notes und PDF** | Ansicht im neuen Design mit Kennzahlen, «Was Sie tun müssen» und Einträgen nach Art (Neu, Sicherheit, Behoben, Aktion nötig), umschaltbar für Fachbereich, IT und Management. Jedes Release hat immer einen PDF-Knopf (Übersicht, Cockpit, Zeitleiste, Ansicht): veröffentlicht die versiegelte Fassung als PDF/A, vorher ein Entwurf mit Wasserzeichen. Das PDF gibt es vollständig oder pro Zielgruppe. |
| **Audit-Trail** | Jede Änderung mit Person und Zeit, als Hash-Kette, die sich nur ergänzen lässt. |
| **Prüfer-Modus** | Siegel und Kette prüfen, Nachweis-Paket als ZIP (versiegelter Stand, Fassungen je Zielgruppe, Audit-Trail, Freigaben, Kenntnisnahmen, Verlauf, `SHA256SUMS.txt`), Zeitreise zu jedem früheren Stand. |
| **Zugang für externe Prüfer** | Administratoren erstellen einen Lese-Link für einen Kunden, gültig höchstens 90 Tage und jederzeit widerrufbar. Der Prüfer sieht nur die versiegelten Releases dieses Kunden; jeder Aufruf steht im Audit-Trail. |
| **Schutz der Nachweise** | Das Nachweis-Paket laden nur Prüfer, Freigeber und Administratoren. Ein gesperrtes Konto wieder zu aktivieren oder ein neues Passwort zu vergeben, bestätigt eine zweite administrierende Person. Ein archiviertes Release ist gesperrt. Wird eine Applikation nach dem Go geändert, ist das Release wieder offen und braucht ein neues Go. Die Vorankündigung geht erst, wenn alle Vorschläge des Autopiloten bestätigt sind. |
| **Archivierte Releases löschen** | Nur Administrierende, im Vier-Augen-Prinzip: Eine Person beantragt die Löschung mit Grund und Namen des Releases, eine zweite administrierende Person bestätigt (oder lehnt ab). Im Archiv bleibt pro Fassung ein Platzhalter mit Prüfwert, damit die Siegel-Kette prüfbar bleibt; der Audit-Trail behält Antrag und Bestätigung. |

**Archivierte Releases löschen**

<table>
<tr><td><img src="docs/screenshots/archiv-loeschen-antrag.png" alt="Löschung eines archivierten Releases beantragen, mit Grund und Namen"><br><sub>1. Antrag mit Grund</sub></td>
<td><img src="docs/screenshots/archiv-loeschen-bestaetigen.png" alt="Zweite administrierende Person bestätigt die Löschung"><br><sub>2. Zweite Person bestätigt</sub></td></tr>
</table>

### Betreiben

| | |
|---|---|
| **Anmeldung** | Windows (Active Directory), SSO über Entra ID oder einen anderen OpenID-Connect-Anbieter, oder eigene Benutzer. |
| **Sicherung** | Herunterladen oder jede Nacht automatisch in einen Ordner, wahlweise mit AES-256 verschlüsselt. Wiederherstellen mit Vorschau, Umzug auf einen neuen Server. |
| **Updates** | Neue Versionen direkt aus dem GitHub-Repository installieren, auf Knopfdruck oder nachts automatisch, oder per Datei ohne Internet. Nur signierte Setups, vorher eine Sicherung. |
| **Ticket-System** | Unter Einstellungen › Ticket-System das Tool wählen: Ivanti Service Manager (Heat), ServiceNow, Jira Service Management, BMC Helix ITSM / Remedy, TOPdesk, Freshservice, ManageEngine ServiceDesk Plus, Znuny / OTRS oder «Anderes Tool» mit eigener Spaltenzuordnung. Jedes Tool bringt Spaltennamen, Nummernform (z. B. «CHG0030001», «ITSM-12», «C2312-045») und Vorgaben für die genehmigten Status mit. Direkt angebunden (nur lesend) sind Ivanti (API-Schlüssel, ab 2017.3), ServiceNow (Table-API mit REST-API-Schlüssel oder technischem Benutzer) und Jira Service Management (Cloud mit E-Mail und API-Token, Data Center mit Zugriffstoken). Ein Assistent führt in vier Schritten durch Adresse, Checkliste für den Admin des Tools, Zugangsdaten und Verbindungstest. Schlüssel werden verschlüsselt gespeichert, nie angezeigt und nur an Tool und Adresse gesendet, für die sie gespeichert wurden. Für alle Tools: Export als CSV oder Excel importieren, mit allen Spalten; jedes Ticket merkt sich sein Tool. |
| **Tickets: Changes, Incidents, Problems** | Unter Bibliothek › Tickets alle gespeicherten Changes und Incidents mit Status, Betreff und jeder Spalte des Exports, durchsuchbar und filterbar, mit dem Release, in dem sie verwendet werden. Einen oder mehrere auswählen und direkt als Einträge an ein Release hängen (Titel, Beschreibung, Verantwortlich, Ticket). Beim Import erkennt das Tool selbst, ob die Datei Changes oder Incidents enthält, und zeigt das in der Vorschau. Incidents zählen nicht für das Gate. |
| **Einstellungen** | Benutzer und Rollen, Freigabe, Anmeldung, Zertifikate, E-Mail, Kalender, Assistent, Ticket-System, Import, Archiv, Datenbank und Sicherung, Updates. Jede Änderung steht im Audit-Trail. |
| **Anleitung** | In der App unter «Anleitung», mit dem Ablauf in acht Schritten und häufigen Fragen. |

## Rollen

| Rolle | Darf |
|---|---|
| Leser | Releases, Einträge und Archiv sehen und kommentieren (ohne Audit-Trail und Empfängerliste) |
| Autor | Releases und Einträge erfassen, im einfachen Modus veröffentlichen, Empfänger pflegen und verteilen, Einführung verschieben, Applikationen erfassen, importieren und mit Releases verknüpfen |
| Prüfer | Einträge auf dem Board als zweite Person freigeben, Audit-Trail lesen |
| Freigeber | Go oder No-Go für ein ganzes Release, archivieren |
| Administrator | Einstellungen, Benutzer, Freeze-Fenster, Termine, Prüfer-Links, Applikationen löschen |

Eine Person kann mehrere Rollen haben. Sobald es zwei Administratoren gibt, wird eine neue Freigeber- oder
Administratorrolle erst wirksam, wenn die andere Person sie bestätigt. Dasselbe gilt, wenn eine andere
administrierende Person gesperrt wird, die Rolle verliert oder ein neues Passwort bekommt: Niemand kann sich
allein zum einzigen Administrator machen. Den Audit-Trail lesen Prüfer, Freigeber und Administratoren.

Wird ein freigegebener Eintrag bearbeitet, geht er zurück in die Prüfung.

## Compliance-Hinweise

Die App liefert Nachweise; ob sie für Ihre Prüfung genügen, entscheidet Ihre Compliance-Stelle. Der
Prüfer-Modus zeigt eine Zuordnung zu ISO/IEC 27001:2022 (Anhang A 8.32 Änderungssteuerung, A 5.37
Dokumentierte Betriebsabläufe) und zum FINMA-Rundschreiben 2023/1 (IKT-Risiken). Diese Zuordnung ist ein
Vorschlag und noch nicht von Compliance bestätigt.

Was die App sicherstellt:

- Freigaben nach dem Vier-Augen-Prinzip; Ausnahmen nur nach Einstellung, begründet und protokolliert.
- Audit-Trail und Siegel als Hash-Ketten, die sich nachrechnen lassen.
- Kenntnisnahme pro versiegelter Fassung, mit Zeitpunkt.
- Daten nur auf Ihrem Server; der Import arbeitet im eigenen Netz. Der Assistent auch, ausser Sie wählen bewusst einen KI-Anbieter.

<details>
<summary>Weitere Bilder</summary>

<table>
<tr><td><img src="docs/screenshots/board.png" alt="Board"></td>
<td><img src="docs/screenshots/eintrag.png" alt="Eintrag mit Risikobewertung, Vollständigkeit und Kommentaren"></td></tr>
<tr><td><img src="docs/screenshots/vollstaendigkeit.png" alt="Vollständigkeits-Check vor der Freigabe"></td>
<td><img src="docs/screenshots/diff.png" alt="Release-Diff"></td></tr>
<tr><td><img src="docs/screenshots/zielgruppen.png" alt="Management-Kurzfassung"></td>
<td><img src="docs/screenshots/import.png" alt="Import-Vorschau mit Ampel"></td></tr>
<tr><td><img src="docs/screenshots/archiv.png" alt="Versiegeltes Archiv"></td>
<td><img src="docs/screenshots/uebersicht.png" alt="Alle Releases"></td></tr>
<tr><td><img src="docs/screenshots/zeitleiste.png" alt="Zeitleiste pro Kunde"></td>
<td><img src="docs/screenshots/benutzer.png" alt="Benutzer und Rollen"></td></tr>
<tr><td><img src="docs/screenshots/einstellungen.png" alt="Anmeldeart wählen"></td>
<td><img src="docs/screenshots/freigaberegel.png" alt="Einstellung der Freigaberegel"></td></tr>
<tr><td><img src="docs/screenshots/sicherung.png" alt="Automatische Sicherung"></td>
<td><img src="docs/screenshots/wiederherstellen.png" alt="Wiederherstellen mit Vorschau"></td></tr>
<tr><td><img src="docs/screenshots/einfach-release.png" alt="Einfacher Modus: Release erfassen und als PDF veröffentlichen"></td>
<td><img src="docs/screenshots/arbeitsweise.png" alt="Einstellung Arbeitsweise: voller Ablauf oder einfacher Modus"></td></tr>
<tr><td><img src="docs/screenshots/updates.png" alt="Updates aus dem GitHub-Repository"></td>
<td><img src="docs/screenshots/anleitung.png" alt="Anleitung"></td></tr>
<tr><td><img src="docs/screenshots/ersteinrichtung.png" alt="Ersteinrichtung"></td>
<td><img src="docs/screenshots/heat.png" alt="Ticket-System: Assistent mit Checkliste für den Admin des Tools"></td></tr>
</table>

Die Bilder erzeugt der Bau auf GitHub bei jedem Stand von `main` neu aus der laufenden Anwendung
(`tools/screenshots.js`, mit Beispieldaten).
</details>

## Noch nicht enthalten

- PDF als Importquelle.
- Zweiter Faktor für eigene Benutzer. Bei SSO regelt ihn Ihr Anbieter.

## Installieren

Die Installer liegen auf GitHub unter Actions im letzten Lauf «Build Installer» auf `main` als Artefakte.
Jeder Lauf installiert alle Pakete testweise: das Windows-MSI als Einzelplatz und als Server, die beiden
macOS-Pakete auf Apple Silicon und auf Intel. Geprüft werden jeweils Dienst, Anmeldung, Update auf eine höhere
Version mit Datenerhalt, Sicherung, Deinstallation (Daten bleiben) und Neuinstallation (Daten wieder da).

**Windows:** MSI ausführen (Administratorrechte nötig). Das Setup bringt alles mit: .NET-Laufzeit,
Webserver und Datenbank. IIS, SQL Server oder eine eigene .NET-Installation braucht es nicht. Im Setup
wählt man:

- **Einzelplatz:** nur auf diesem Computer, danach öffnet sich http://localhost:5080.
- **Server:** mehrere Personen arbeiten über den Browser. Abgefragt werden Adresse (DNS-Name), Port
  (Standard 443), HTTPS-Zertifikat, Anmeldeart (Windows/Active Directory, SSO über Entra ID oder OIDC,
  eigene Benutzer) und die Administratoren. Die Firewallregel wird automatisch angelegt.

Daten und Konfiguration liegen in `C:\ProgramData\ReleaseMaster` und bleiben beim Deinstallieren erhalten.

### Installation auf einem Server

Mit Dialog: MSI starten und «Server» wählen. Ohne Dialog, etwa für die Softwareverteilung:

```
msiexec /i ReleaseMaster.msi /qn MODE=Server PORT=443 HOSTNAME=releases.bank.local ^
  CERT_THUMBPRINT=<Fingerabdruck> AUTH=Windows ADMIN_GROUP=RM-Admins
```

| Eigenschaft | Bedeutung |
| --- | --- |
| `MODE` | `Desktop` oder `Server` |
| `PORT` | Standard 5080 (Einzelplatz) bzw. 443 (Server) |
| `HOSTNAME` | DNS-Name, unter dem der Server erreichbar ist |
| `CERT_THUMBPRINT` | Zertifikat aus «Lokaler Computer\Eigene Zertifikate» mit privatem Schlüssel |
| `AUTH` | `Windows`, `Oidc` oder `Local` |
| `ADMIN_GROUP` | AD-Gruppe der Administratoren (Pflicht bei `Windows` auf einem Server) |
| `INITIAL_ADMIN` | erster Administrator bei `Local` oder `Oidc` (optional, sonst Ersteinrichtung im Browser) |
| `DB` | `Sqlite` (Standard, lokal) oder `SqlServer` |
| `DB_SERVER`, `DB_NAME` | SQL Server (auch auf einer anderen Maschine) und Datenbank, z. B. `sqlhost.bank.local`, `ReleaseMaster` |
| `DB_AUTH` | `Windows` (Computerkonto oder gMSA) oder `Sql` mit `DB_USER` und `DB_PASSWORD` |
| `SERVICE_ACCOUNT` | eigenes Dienstkonto (gMSA) als `DOMÄNE\name$`, leer = eingebautes Konto |

Eine PFX-Datei statt eines Zertifikats aus dem Speicher wird nach der Installation mit
`ReleaseMaster.exe configure --cert-path <Datei> --cert-password <Passwort>` hinterlegt, damit das Passwort
nicht in Installationsprotokollen landet. Ohne Zertifikat erzeugt das Setup ein selbstsigniertes; Browser warnen dann, bis ein echtes hinterlegt ist.
Ein Update oder eine Reparatur ohne Angaben ändert die Einrichtung nicht, auch nicht die Firewallregel.
Scheitert die Installation, etwa weil der Port belegt ist, wird die vorherige Einrichtung wiederhergestellt.
Bricht das Setup ab, steht der Grund in `C:\ProgramData\ReleaseMaster\setup.log`.

Ein Server ist über HTTPS im Netz erreichbar. Alle Schnittstellen ausser der Anmeldung verlangen eine
Sitzung; ohne lesbares Zertifikat fällt der Dienst auf `http://127.0.0.1:5080` zurück und schreibt den Grund
ins Ereignisprotokoll.

**macOS:** Paket für den eigenen Prozessor wählen (`osx-arm64` für Apple Silicon, `osx-x64` für Intel),
installieren. Der Dienst läuft danach im Hintergrund. In «Programme» liegen zwei Programme:

- **Release Master** öffnet die Oberfläche im Browser (http://localhost:5080).
- **Release Master deinstallieren** entfernt Dienst und Programme. Die Daten bleiben erhalten, ausser man
  wählt «Alles löschen». Ein Ziehen in den Papierkorb genügt nicht, weil macOS dabei den Hintergrunddienst
  nicht beendet.

Im Terminal geht das Deinstallieren mit `sudo /Library/ReleaseMaster/uninstall.sh` (mit `--purge`
werden auch die Daten gelöscht). Daten liegen in `/Library/Application Support/ReleaseMaster`.

Solange keine Zertifikate hinterlegt sind, sind die Installer unsigniert und beide Systeme warnen beim
Öffnen. Was zu hinterlegen ist, steht in [docs/SIGNIERUNG.md](docs/SIGNIERUNG.md).

**Datenbank:** lokal (SQLite) oder Microsoft SQL Server, auch auf einer anderen Maschine. Das Setup fragt im
Schritt «Datenbank» danach und prüft die Verbindung vor dem Start. Einrichtung auf dem SQL Server mit Computerkonto,
gMSA oder SQL-Login, Rechte, Firewall und TLS: [docs/SQLSERVER.md](docs/SQLSERVER.md). Bestehende lokale Daten
übernimmt `ReleaseMaster.exe db-umzug` mit Prüfung von Audit-Trail und Siegeln.

**Als Docker-Container:** siehe [Docker-Variante](#docker-variante) unten und die Einzelheiten in [docs/DOCKER.md](docs/DOCKER.md).

**Betrieb im Unternehmen:** Die vollständige Checkliste für eine sichere Einführung auf einem Server (Netzwerk, Firewall, Proxy, Anmeldung, KI-Anbieter, Ticket-System, Mail, Sicherung, Updates, Härtung, Abnahmetest) steht in [docs/BETRIEB.md](docs/BETRIEB.md).

## Docker-Variante

Für Server mit Docker oder Kubernetes. Das Image enthält dieselbe Anwendung wie MSI und macOS-Paket, läuft aber
ohne root und ohne Update-Helfer. HTTPS übernimmt ein Reverse Proxy davor.

![Aufbau der Docker-Variante: Browser, Reverse Proxy, Container, Volume](docs/docker-aufbau.svg)

- **Image:** `ghcr.io/guykru/release-master` für `linux/amd64` und `linux/arm64`. Tags: genaue Version (z. B. `0.2.43`), `0.2`, `latest`.
  Das Image ist privat. Vor dem ersten `docker compose pull` einmal anmelden, mit einem «Personal access token (classic)»
  nur mit dem Recht **read:packages**: `echo "$GHCR_TOKEN" | docker login ghcr.io -u <github-benutzer> --password-stdin`.
- **Start in fünf Schritten** (Vorlage in [deploy/docker/](deploy/docker/), Release Master mit Caddy als Proxy):
  1. `docker-compose.yml` und `Caddyfile` kopieren, `rm.firma.ch` durch den eigenen Namen ersetzen.
  2. Zertifikat und Schlüssel als `certs/cert.pem` und `certs/key.pem` ablegen.
  3. `docker compose up -d`
  4. Code lesen: `docker compose exec releasemaster cat /data/ersteinrichtung.txt`
  5. `https://rm.firma.ch` öffnen und den ersten Administrator anlegen.
- **Daten:** alles im Volume `/data` (Datenbank, `config.json`, Schlüssel, Sicherungen). Nur **ein** Container pro Volume, nicht auf NFS oder SMB.
- **Konfiguration:** Umgebungsvariablen, `:` wird zu `__` (z. B. `Auth__Mode`). Pflicht sind `AllowedHosts` (Name des Dienstes) und `Server__TrustedProxies` (feste Adresse des Proxys). Geheimnisse als Datei über `Auth__Oidc__ClientSecret_FILE` und `Https__CertificatePassword_FILE`.
- **Anmeldung:** lokal und OIDC (Entra ID) gehen ohne Weiteres. Windows (Kerberos) geht, liest im Container aber keine AD-Gruppen; den ersten Administrator legt `Auth__InitialAdmin` fest. Auf einem Server wird sonst niemand automatisch Administrator.
- **Sicher:** Port 8080 nicht veröffentlichen. Der Container nimmt nur Anfragen vom eingetragenen Proxy an, und nur mit `X-Forwarded-Proto: https`; alles andere gibt 403.
- **Updates:** durch ein neues Image, nicht aus der App: `docker compose pull && docker compose up -d`. Vorher eine Sicherung machen.
- **Herkunft prüfen:** jedes Image ist mit cosign schlüssellos signiert und trägt eine SBOM. Prüfen: `cosign verify --certificate-identity-regexp '^https://github.com/(?i:guykru/release-master)/\.github/workflows/build\.yml@refs/tags/v' --certificate-oidc-issuer https://token.actions.githubusercontent.com ghcr.io/guykru/release-master:0.2.43` (siehe docs/DOCKER.md)

## Erster Start

Mit eigenen Benutzern (Vorgabe) führt die App beim ersten Aufruf durch die **Ersteinrichtung** und legt
den ersten Administrator an. Am Einzelplatz geht das am selben Rechner direkt. Auf einem Server und von
einem anderen Rechner aus braucht es den Code aus der Datei `ersteinrichtung.txt` im Datenverzeichnis.
Danach unter Einstellungen weitere Benutzer anlegen. Das Startpasswort gilt nur für die erste Anmeldung: Dort wählt jede Person ein eigenes, ebenso nach einem Zurücksetzen durch Administratoren.

Solange es nur einen Administrator gibt, gelten neue Rollen sofort. Sobald es einen zweiten gibt, wird
eine neue Freigeber- oder Administratorrolle erst wirksam, wenn eine andere administrierende Person sie
bestätigt.

**Passwort vergessen (eigene Benutzer):** Auf der Anmeldeseite stellt die Person unter «Passwort vergessen?»
einen Antrag. Er erscheint unter Einstellungen › Benutzer und Rollen. Eine administrierende Person prüft, ob es
wirklich die Person ist (Rückruf, persönlich), erstellt einen Einmal-Code und gibt ihn mündlich weiter. Mit dem
Code setzt die Person unter «Ich habe einen Code» selbst ein neues Passwort; der Admin kennt es nie. Der Code
gilt 30 Minuten, einmal, höchstens 5 Fehlversuche; gespeichert ist nur sein Prüfwert. Bei Administratoren und
Freigebern gilt der Code erst nach dem OK einer zweiten administrierenden Person. Die Anmeldeseite verrät nie,
ob es einen Benutzernamen gibt. Zusätzlich lässt sich unter Einstellungen › Anmeldung ein Link per Mail
einschalten (Standard aus): nur für Konten mit hinterlegter Mailadresse, nie für Administratoren und Freigeber,
und nur mit eingestelltem Mailversand und fester Adresse des Tools. Alles steht im Audit-Trail.

**Zwei-Faktor-Anmeldung (eigene Benutzer):** Unter Einstellungen › Mein Konto schaltet jede Person sie selbst ein:
Passwort bestätigen, QR-Code mit einer Authenticator-App scannen (Microsoft Authenticator, Google Authenticator,
1Password …), ersten Code eingeben. Danach fragt die Anmeldung nach dem Passwort zusätzlich nach dem Code aus der App
(TOTP, 6 Ziffern, 30 Sekunden; jeder Code gilt nur einmal). Für den Notfall gibt es zehn Wiederherstellungscodes, die
nur beim Einschalten erscheinen. Der Schlüssel liegt verschlüsselt in der Datenbank, von den Wiederherstellungscodes nur
Prüfwerte. Telefon verloren: Eine administrierende Person setzt die Zwei-Faktor-Anmeldung unter Einstellungen › Benutzer
zurück, bei Administratoren und Freigebern erst nach dem OK einer zweiten. Ein neues Passwort über «Passwort vergessen»
meldet nicht an, solange Zwei-Faktor an ist. Nach einer Wiederherstellung auf einem anderen Server ist der Schlüssel
nicht lesbar; dann helfen ein Wiederherstellungscode oder das Zurücksetzen. Alles steht im Audit-Trail.

**Notfallzugang:** Kann keine zweite administrierende Person mehr bestätigen (Passwort vergessen, Austritt,
ausgesperrt nach einem Wechsel der Anmeldeart), hilft die Kommandozeile des Servers, als Administrator:
`ReleaseMaster.exe notfall-admin <Anmeldename>`. Die Person wird aktiv und Administrator, bei eigenen
Benutzern mit einem neuen Passwort und ohne Zwei-Faktor. Mit `--anmeldung-aus-datei` gilt für die Anmeldung wieder `config.json`.
Jeder Aufruf steht im Audit-Trail.

## E-Mail, Kalender und Assistent einrichten

Unter Einstellungen (Administratoren):

- **Allgemein › Adresse des Tools:** z. B. `https://release.firma.ch`. Sie steht in den Links für Empfänger
  und Prüfer. Ohne Eintrag nimmt die App die Adresse, unter der sie gerade aufgerufen wird.
- **E-Mail:** SMTP-Server, Port, Verschlüsselung (`ja`/`nein`) und Absender, ohne Anmeldung am Server (wie bei
  internen Relays üblich). Alternativ ein Ablageordner, in den jede Mail als `.eml`-Datei geschrieben wird.
  Diese Dateien enthalten die persönlichen Links; der Ordner gehört deshalb nur dem Dienst und dem Mailserver.
  Ohne beides zeigt die App die Links zum Kopieren an.
- **Kalender:** Wartungstage (Vorgabe `Sa`). Freeze-Fenster und Termine pflegen Administratoren direkt im Kalender.
- **Assistent:** Wählen Sie, wer formuliert:
  - *Claude (Anthropic)*, empfohlen: Modell aus der Liste (Claude Opus 5.5, Sonnet 5.5, Haiku 5.5 oder Fable 5.2)
    oder eine andere genaue Kennung. Anzeigenamen wie «Claude Opus 5.5» werden als `claude-opus-5-5` gespeichert.
  - *Azure OpenAI*: Adresse der Ressource (`https://firma.openai.azure.com`) und Name der Bereitstellung.
  - *OpenAI*: Modell aus der Liste oder eine andere genaue Kennung, dazu die Organisations-ID der Firma (`org-…`).
  - *Sprachmodell im eigenen Netz*: Adresse mit OpenAI-kompatibler Schnittstelle (z. B. `http://llm.intern:11434/v1`)
    und Modellname. Leer bedeutet: Assistent aus.

  Bei einem Anbieter gibt es keinen gemeinsamen Schlüssel. Jede Person hinterlegt unter **Mein Konto** den Schlüssel
  ihres eigenen Firmenkontos. Er wird verschlüsselt und an ihr Konto gebunden gespeichert, nie angezeigt, und niemand
  sonst kann ihn benutzen, auch kein Administrator. Jede Nutzung steht mit Namen im Audit-Trail (ohne Inhalt). Die Texte
  des Eintrags gehen dabei an den Anbieter: Klären Sie das vorher mit Datenschutz und Compliance.

  Unter **Einstellungen › Assistent** steht zu jedem Anbieter eine Anleitung Schritt für Schritt: wo man den Schlüssel
  im Firmenkonto erstellt (bei Claude in der Claude Console unter «API Keys»), wo man ihn hinterlegt und wie man die
  Verbindung unter **Mein Konto** testet. Meldet der Test «Antwort 404», kennt der Anbieter das Modell nicht.

- **Tipps und KI-Hilfen:** Der Assistent meldet sich überall in der App mit einem Popup, wenn ihm etwas auffällt:
  Einführung im Freeze (mit «Verschieben» und «Rückgängig»), offener Incident im Release, was vor dem Go noch fehlt,
  Prüfung wartet zu lange, Vorankündigung nicht eingeschaltet, doppelt erfasst, «Immer dabei» ohne Eintrag, Lehre aus
  einem früheren Release, Nachbetrachtung fällig und fehlender Fachtext. Diese Tipps erkennt der Server nach festen
  Regeln, ohne KI und ohne Datenversand. Immer nur ein Popup, höchstens drei pro Stunde (Wichtiges ausgenommen) und nie,
  während man tippt; alles steht zusätzlich im Tipp-Center bei der Glocke. Unter **Mein Konto** wählt jede Person
  «Alle Tipps», «Nur wichtige» oder «Keine Popups» und schaltet ausgeblendete Tipp-Arten wieder ein.

  Die KI-Hilfen laufen nur auf Klick: Fachtext formulieren, Kundentext prüfen (Fachjargon, interne Namen; die festen
  Regeln für Namen, Server, IP und Ticketnummern laufen auch ohne KI), Art und Auswirkung vorschlagen, passende
  Changes zu einem Release finden und eine Zusammenfassung für die Geschäftsleitung. Es geht nur das nötige Feld an
  den Anbieter, Personen, E-Mail-Adressen und Telefonnummern sind maskiert, und «Anzeigen, was gesendet wird» zeigt die
  Anfrage vorher. Ergebnisse sind Vorschläge; gespeichert wird erst mit «Übernehmen» und «Speichern». Unter
  **Einstellungen › Assistent** schaltet ein Administrator jede KI-Hilfe einzeln ab.

  **Leere Felder vorausfüllen:** Auf einem Eintrag im Entwurf holt «Vorschläge holen» Werte für leere Felder aus dem
  Change (Zusatzspalten wie Beschreibung, Owner, Testnachweis, Rollback, Risiko, Downtime), aus der
  Applikationsliste und aus früheren Einträgen derselben App, ohne KI. Testnachweis und Rollback kommen nie aus alten
  Releases und nie aus der KI, Personen nie aus der KI. Jeder Vorschlag zeigt seine Quelle und wird erst mit
  «Ausgewählte übernehmen» und «Speichern» gespeichert. Fachtext und Management-Kurzfassung schlägt auf Wunsch die KI vor.
  Beim Anlegen eines Releases schlägt «Name und Datum vorschlagen» den Namen (Kunde und Monat) und den nächsten freien
  Wartungstag ausserhalb eines Freeze vor.

## Anmeldung einstellen

Die Anmeldeart steht in `Auth:Mode` (Konfigurationsdatei des Setups oder Umgebungsvariable `Auth__Mode`)
und lässt sich unter Einstellungen › Anmeldung ändern. Ein Wechsel gilt nach einem Neustart des Dienstes
und wird nur angenommen, wenn alle nötigen Angaben vorhanden sind (sonst wäre danach niemand mehr Administrator).

Eine Sitzung endet nach 30 Minuten ohne Aktivität und spätestens nach 12 Stunden. Abmelden, ein neues Passwort
und Sperren beenden alle Sitzungen der Person sofort, auch auf anderen Geräten.

| `Auth:Mode` | Weitere Schlüssel |
|---|---|
| `Local` (Vorgabe) | `Auth:InitialAdmin`: Benutzername des ersten Administrators (optional) |
| `Windows` | `Auth:AdminGroup`: AD-Gruppe, deren Mitglieder Administrator sind. Alle anderen werden bei der ersten Anmeldung als Leser angelegt. Die Gruppe ist die Quelle der Administratorrolle: Wer sie verlässt, verliert die Rolle bei der nächsten Anfrage (ausser `Auth:InitialAdmin` und die letzte administrierende Person); jede Änderung steht im Audit-Trail. |
| `Oidc` | `Auth:Oidc:Authority`, `Auth:Oidc:ClientId`, `Auth:Oidc:ClientSecret`; Rückruf-Adresse `/signin-oidc`. `Auth:InitialAdmin` (Pflicht) wird Administrator, alle anderen Leser. Bei der ersten Anmeldung merkt sich die App die feste Kennung (`sub`) des Firmenkontos; meldet sich später ein anderes Konto mit demselben Anmeldenamen an, wird es abgelehnt. Neu binden: Konto sperren und wieder aktivieren. |

## Betrieb

- Die Einrichtung steht in `config.json` im Datenverzeichnis. Ändern lässt sie sich mit einer neuen
  Installation oder mit `ReleaseMaster.exe configure --mode Server --port 443 …` (gleiche Angaben wie
  oben, als `--mode`, `--port`, `--host`, `--cert-thumbprint`, `--cert-path`, `--cert-password`, `--auth`,
  `--admin-group`, `--initial-admin`), danach den Dienst neu starten. Was in der App unter Einstellungen
  geändert wird, hat Vorrang vor der Datei.
- Der Dienst nimmt nur Anfragen an die eingerichteten Namen an (`AllowedHosts`), im Einzelplatzbetrieb
  nur `localhost`, `127.0.0.1` und `[::1]`.
- Alle Schnittstellen ausser `/api/health`, `/api/auth/*` und `/api/setup` verlangen eine Anmeldung. Ausnahmen
  sind die Seiten für Empfänger (`/empfang.html`) und Prüfer (`/pruefung.html`): Sie arbeiten nur mit einem
  gültigen persönlichen Link, nur lesend (Empfänger dürfen bestätigen und fragen), und jeder Zugriff wird protokolliert.
- **Dienstkonto (Windows):** Der Dienst läuft unter dem virtuellen Konto `NT SERVICE\ReleaseMaster`, nicht als
  LocalSystem. Das Setup gibt ihm genau, was er braucht: Schreibrecht im Datenverzeichnis, Leserecht auf
  `config.json` (nur lesen, weil dort Update-Schlüssel und Zertifikat stehen), auf den privaten Schlüssel des
  HTTPS-Zertifikats und auf den eingestellten lokalen Sicherungsordner. Im Netz tritt es als Computerkonto
  (`DOMÄNE\SERVER$`) auf; Windows-Anmeldung und Sicherungen auf Freigaben laufen deshalb wie bisher.
  Wird ein **neuer lokaler Sicherungsordner** gewählt, braucht `NT SERVICE\ReleaseMaster` darauf das Recht
  «Ändern» (`icacls D:\Sicherung /grant "NT SERVICE\ReleaseMaster:(OI)(CI)M"`). Wird das **Zertifikat erneuert**,
  trägt der Update-Helfer das Leserecht auf den neuen Schlüssel beim nächsten Start selbst nach und startet den
  Dienst neu (Protokoll: `C:\ProgramData\ReleaseMaster-Update\status\zertifikat.log`). Updates installiert
  der Update-Helfer (siehe [docs/UPDATES.md](docs/UPDATES.md)).
- **Dienstkonto (macOS):** Der Dienst läuft als versteckter Systembenutzer `_releasemaster` (ohne Anmeldung, ohne
  Shell), nicht als root; das Paket legt ihn an. Das Datenverzeichnis gehört `root:_releasemaster` (1770),
  `config.json` und das selbst ausgestellte Zertifikat gehören root und sind für den Dienst nur lesbar. Port 443
  geht auch ohne root. Befehle mit `sudo` (`notfall-admin`, `backup`, `restore`) laufen unter `_releasemaster`
  weiter: Dateien zum Sichern oder Wiederherstellen deshalb an einen Ort legen, den dieses Konto erreicht
  (z. B. `/tmp`). `uninstall.sh --purge` entfernt auch den Benutzer.
- Das Datenverzeichnis ist nur für den Dienst und Administratoren zugänglich. Es enthält die Datenbank,
  `config.json`, `config.app.json` (Anmeldung und Allgemeines aus einer Wiederherstellung; eine neue
  Einrichtung übernimmt sie in `config.json`), die Schlüssel für die Anmelde-Cookies (`keys`) und bis zur
  Ersteinrichtung `ersteinrichtung.txt`.
- Der Audit-Trail und die versiegelten Fassungen lassen sich nur ergänzen. `GET /api/audit/verify` und
  «Prüfen» im Archiv rechnen die Ketten nach.

## Daten sichern und umziehen

Die Daten bleiben bei Update, Reparatur, Deinstallation und Neuinstallation erhalten: Sie liegen im
Datenverzeichnis (`C:\ProgramData\ReleaseMaster`, auf dem Mac `/Library/Application Support/ReleaseMaster`),
nicht im Programmordner. Gelöscht werden sie nur von Hand, auf dem Mac mit `uninstall.sh --purge`.

- **Sicherung herunterladen:** Einstellungen › Datenbank und Sicherung › Jetzt sichern. Ergibt eine Datei
  `.rmbackup` mit Datenbank (Releases, Einträge, Kommentare, Siegel, Benutzer, Einstellungen, Audit-Trail) und
  der Anmeldeeinrichtung aus `config.json`. Mit Passwort (mindestens 12 Zeichen) ist sie mit AES-256-GCM
  verschlüsselt; ohne Passwort kann sie jede Person lesen, die eine Kopie hat. Bei OIDC enthält sie das
  Client-Secret, deshalb dort immer mit Passwort sichern.
- **Automatisch:** Reiter «Automatisch»: Zielordner (lokal oder `\\server\freigabe`), Uhrzeit, Anzahl Stände,
  mit oder ohne Passwort. Jede Sicherung wird nach dem Schreiben geprüft. Der Dienst schreibt mit seinem Konto:
  auf einer Freigabe braucht deshalb das Computerkonto (`DOMÄNE\SERVER$`) Schreibrechte, auf einem lokalen
  Ordner unter Windows `NT SERVICE\ReleaseMaster` (siehe Betrieb). Gelöscht werden nur
  ältere Dateien `ReleaseMaster_*.rmbackup`. Fehler stehen in der Liste und im Ereignisprotokoll.
- **Wiederherstellen:** Reiter «Wiederherstellen»: Datei und Passwort, Vorschau (Datum, Server, Version,
  Anzahl Releases und Benutzer, Audit-Trail geprüft), Bestätigung mit `WIEDERHERSTELLEN`. Vorher wird der
  jetzige Stand nach `backups\Vor-Wiederherstellung_….rmbackup` im Datenverzeichnis gesichert (die letzten 5
  bleiben). Sicherungen aus älteren Versionen werden angepasst, aus neueren abgelehnt.
- **Umzug:** Auf dem neuen Server installieren, dann auf der Ersteinrichtungsseite «Aus Sicherung übernehmen»
  oder als Administrator auf der Kommandozeile:

  ```
  ReleaseMaster.exe restore D:\Umzug\ReleaseMaster.rmbackup [--password-file pw.txt] [--yes]
  ReleaseMaster.exe backup  D:\Umzug\ReleaseMaster.rmbackup  --password-file pw.txt | --no-password
  ```

  Das Passwort kann auch in der Umgebungsvariable `RM_BACKUP_PASSWORD` stehen. Vor `restore` den Dienst
  anhalten und danach wieder starten. Nicht mit umziehen: HTTPS-Zertifikat, Servername, Port, angemeldete
  Sitzungen und das gespeicherte Passwort der automatischen Sicherung (auf dem neuen Server neu eingeben).

## Updates

Einstellungen › Updates zeigt die installierte und die neueste Version aus dem GitHub-Repository mit den
Änderungen. «Jetzt aktualisieren» sichert die Datenbank (`backups\Vor-Update_….rmbackup`, die letzten 5
bleiben), lädt Setup und Signatur, prüft die Echtheit und startet die Installation. Der Dienst ist dabei rund
eine Minute weg, die Seite wartet und lädt danach neu. Der Verlauf und jeder Schritt im Audit-Trail zeigen,
wer wann von welcher auf welche Version aktualisiert hat.

- **Echtheit:** Installiert wird nur eine Setup-Datei, deren Signatur zu einem Schlüssel passt, der fest im
  Programm steckt, deren SHA-256 stimmt, die zum System passt (Windows, Mac Apple Silicon oder Intel) und deren
  Version höher ist als die installierte. Solange im Programm kein Schlüssel hinterlegt ist, sind Updates aus
  der App abgeschaltet. Einrichtung für den Herausgeber: [docs/UPDATES.md](docs/UPDATES.md).
- **Einstellungen:** täglich suchen (Vorgabe ein), nachts automatisch installieren (Vorgabe aus, Uhrzeit
  wählbar), Quelle (`Besitzer/Repository`) und Proxy. Ohne Suche baut der Dienst keine Verbindung ins Internet auf.
- **Privates Repository:** Ist das Repository privat, braucht die App einen **Lese-Token**. Auf GitHub unter
  Settings › Developer settings › Fine-grained tokens einen Token nur für dieses Repository mit dem einzigen Recht
  **Contents: Read-only** anlegen und unter Einstellungen › Updates eintragen. Er liegt verschlüsselt in der
  Datenbank (unter Windows mit DPAPI des Servers), wird nie angezeigt, nie protokolliert und nur an
  `api.github.com` gesendet, nicht an die Download-Weiterleitung. Die Signaturprüfung bleibt unverändert Pflicht.
- **Ohne Internet:** Setup-Datei und `.sig`-Datei aus dem GitHub-Release herunterladen und unter «Update per
  Datei» hochladen. Gleiche Prüfung wie beim Download.

## Aufbau

- `src/ReleaseMaster`: Dienst (.NET 10, ASP.NET Core, SQLite oder SQL Server).
  - `Auth/`: Anmeldung, Rollen, Passwörter. `Domain/`: Risiko, Vollständigkeit, Gates, Siegel, Diff, Import,
    Nachweis-Paket, Mailversand, Assistent.
  - `Data/`: Datenbankzugriff mit Dialekt für SQLite und SQL Server, Schema, Verbindungstest.
  - `Backup/`: Sicherungsdatei, Sichern und Wiederherstellen, automatische Sicherung, Kommandozeile.
  - `Api/`: Schnittstellen nach Bereich. `wwwroot/`: Oberfläche (eine Seite, ohne eingebetteten Code) sowie
    die öffentlichen Seiten für Empfänger und Prüfer.
- `tests/ReleaseMaster.Tests`: automatische Tests für Schnittstelle, Rechte, Gates, Verteilung, Prüfer-Zugang,
  Audit-Trail, Siegel, Sicherung und Import.
- `installer/Package.wxs`: Windows-MSI (WiX 5). `installer/macos`: macOS-Paket (launchd).
- `tools/pdfa-beispiel.sh`: legt eine freigegebene Fassung an und lädt sie als PDF/A; der Bau prüft sie
  mit veraPDF.
- `.github/workflows/build.yml`: testet, prüft das PDF/A mit veraPDF, baut beide Installer, signiert (falls eingerichtet), installiert
  testweise, prüft den Dienst und aktualisiert die Bilder.
- `docs/superpowers/`: Spezifikation und Umsetzungsplan.

## Lokal starten und testen

```
dotnet run --project src/ReleaseMaster
dotnet test tests/ReleaseMaster.Tests
```

## Testdaten zum Ausprobieren

`tools/beispiele/ReleaseMaster-Testdaten.zip` enthält frei erfundene Beispieldateien (alle Namen, Firmen, Nummern und
E-Mail-Adressen sind erfunden), mit denen sich die Importe ohne echte Daten testen lassen: 7 Excel-Dateien mit
Applikationsliste samt Kunden, Changes (zwei Stände für den Nachimport), Incidents, Problems sowie Kunden und
Kontakten, dazu eine eigene `README.md` mit der Zuordnung, welche Datei wo importiert wird. Reihenfolge: zuerst die
Applikationsliste, dann die Kunden- und Kontaktdateien (Kunden › Import), dann die Heat-Dateien. Die Datei ist auch ins Programm
eingebettet: Der Demo-Modus (Einstellungen › Demo-Modus) lädt alle sieben Dateien auf Knopfdruck in eine eigene Demo-Datenbank.

## Logo

Das Zeichen ist ein Schild mit einer Zeitleiste: frühere Versionen und die aktuelle, freigegebene Fassung.
Alle Logo-Dateien (SVG für App und README, Favicon, Windows-Symbol `installer/icons/ReleaseMaster.ico`
für Programm und Setup, macOS-Symbol `installer/icons/ReleaseMaster.icns`) entstehen aus
`tools/logo/logo.py`. Nach einer Änderung dort `python3 tools/logo/logo.py` ausführen (braucht Pillow und
Node mit Playwright) und alle erzeugten Dateien einchecken.
