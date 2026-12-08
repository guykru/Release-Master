-- Entfernt Release Master vom Mac. Den Hintergrunddienst kann macOS beim Ziehen in den Papierkorb nicht stoppen,
-- deshalb gibt es dieses eigene Programm.
set answer to display dialog "Release Master von diesem Mac entfernen?" & return & return & "Releases, Audit-Trail und Einstellungen bleiben erhalten, ausser Sie wählen «Alles löschen»." buttons {"Abbrechen", "Alles löschen", "Entfernen"} default button "Entfernen" cancel button "Abbrechen" with title "Release Master deinstallieren" with icon caution
set purge to (button returned of answer is "Alles löschen")
if purge then
	display dialog "Wirklich alle Daten unwiderruflich löschen? Dazu gehören alle Releases und der Audit-Trail." buttons {"Abbrechen", "Alles löschen"} default button "Abbrechen" cancel button "Abbrechen" with title "Release Master deinstallieren" with icon stop
	set result to do shell script "/usr/local/lib/releasemaster/uninstall.sh --purge" with administrator privileges
else
	set result to do shell script "/usr/local/lib/releasemaster/uninstall.sh" with administrator privileges
end if
display dialog result buttons {"OK"} default button "OK" with title "Release Master deinstallieren"
