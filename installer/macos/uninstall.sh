#!/bin/sh
# Entfernt Release Master vom Mac. Mit --purge werden auch alle Daten gelöscht (Releases, Audit-Trail, Konfiguration).
# Aufruf: sudo /Library/ReleaseMaster/uninstall.sh [--purge]
set -u
if [ "$(id -u)" -ne 0 ]; then
  echo "Bitte mit sudo ausführen." >&2
  exit 1
fi

launchctl bootout system/ch.releasemaster.service 2>/dev/null || true
launchctl bootout system/ch.releasemaster.updater 2>/dev/null || true
rm -f /Library/LaunchDaemons/ch.releasemaster.service.plist /Library/LaunchDaemons/ch.releasemaster.updater.plist
rm -rf "/Library/Application Support/ReleaseMaster-Update"
rm -rf "/Applications/Release Master.app" "/Applications/Release Master deinstallieren.app"
rm -f /Library/Logs/ReleaseMaster.log /Library/Logs/ReleaseMaster-Update.log
pkgutil --forget ch.releasemaster.app >/dev/null 2>&1 || true

if [ "${1:-}" = "--purge" ]; then
  rm -rf "/Library/Application Support/ReleaseMaster"
  dscl . -delete /Users/_releasemaster 2>/dev/null || true
  dscl . -delete /Groups/_releasemaster 2>/dev/null || true
  echo "Release Master und alle Daten wurden entfernt."
else
  echo "Release Master wurde entfernt. Die Daten liegen weiterhin in /Library/Application Support/ReleaseMaster."
fi

# Zuletzt das Programmverzeichnis, in dem dieses Skript selbst liegt.
rm -rf /Library/ReleaseMaster
exit 0
