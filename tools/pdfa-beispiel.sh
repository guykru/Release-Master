#!/usr/bin/env bash
# Legt in einer frischen Installation eine freigegebene Fassung an und lädt sie als PDF/A herunter.
# Aufruf: tools/pdfa-beispiel.sh <Zieldatei>   (Dienst muss auf http://127.0.0.1:5080 laufen)
set -euo pipefail
OUT="${1:-beispiel.pdf}"
B=http://127.0.0.1:5080
A=$(mktemp); F=$(mktemp)
j() { curl -fsS -H 'Content-Type: application/json' "$@"; }
PW=ci-passwort-lang-genug
j -c "$A" -d "{\"login\":\"ci\",\"password\":\"$PW\"}" $B/api/setup
j -b "$A" -d "{\"login\":\"frei\",\"display\":\"L. Frei\",\"roles\":[\"Prüfer\",\"Freigeber\"],\"password\":\"$PW\"}" $B/api/users > /dev/null
# Das Startpasswort hat «ci» gesetzt: Bei der ersten Anmeldung wählt die Person ein eigenes (new).
j -c "$F" -d "{\"login\":\"frei\",\"password\":\"$PW\",\"new\":\"$PW-eigen\"}" $B/api/auth/login
RID=$(j -b "$A" -d '{"name":"Kernbankenplattform 2026.12","customer":"Musterbank AG","planned":"2026-12-12"}' $B/api/releases | python3 -c 'import json,sys;print(json.load(sys.stdin)["id"])')
EID=$(j -b "$A" -d '{"category":"Sicherheit","title":"TLS 1.3 für alle Schnittstellen","description":"TLS 1.0 und 1.1 werden abgeschaltet. Umsysteme müssen mindestens TLS 1.2 unterstützen. Ein längerer Text prüft den Zeilenumbruch über mehrere Zeilen hinweg, damit auch Umlaute wie äöü und Zeichen wie « » – sauber eingebettet werden.","reference":"CHG-10490","owner":"S. Brunner","testEvidence":"Testprotokoll","rollback":"Getestet","impactLevel":"Hoch","downtime":"Keine","textBusiness":"Ältere Verbindungen werden nicht mehr akzeptiert.","textTech":"Gateway-Profil tls-modern","textMgmt":"Sicherheitsstandard auf aktuellem Stand."}' $B/api/releases/$RID/entries | python3 -c 'import json,sys;print(json.load(sys.stdin)["id"])')
j -b "$A" -d '{"status":"In Prüfung"}' $B/api/entries/$EID/move
# Freigeben verlangt die Revision, die geprüft wurde.
REV=$(curl -fsS -b "$F" $B/api/entries/$EID | python3 -c 'import json,sys;print(json.load(sys.stdin)["rev"])')
j -b "$F" -d "{\"status\":\"Freigegeben\",\"rev\":$REV}" $B/api/entries/$EID/move
SID=$(j -b "$F" -X POST $B/api/releases/$RID/approve | python3 -c 'import json,sys;print(json.load(sys.stdin)["id"])')
curl -fsS -b "$F" -o "$OUT" $B/api/archive/$SID/pdf
echo "PDF geschrieben: $OUT"
