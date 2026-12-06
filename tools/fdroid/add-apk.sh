#!/bin/bash
# Nimmt eine signierte APK ins F-Droid-Repo auf und veröffentlicht den Index (als root).
# Aufruf über publish-apk.ps1 vom Windows-PC aus.
set -euo pipefail
WORK=/srv/fdroid
APK="$1"
cd "$WORK"
cp "$APK" repo/
# aktuelle Texte/Bilder übernehmen, falls mitgeschickt
if [ -d /tmp/upmiigo-fdroid/meta ]; then
  rm -rf metadata/de.upmiigo.miibmsreader
  mkdir -p metadata/de.upmiigo.miibmsreader
  cp -r /tmp/upmiigo-fdroid/meta/. metadata/de.upmiigo.miibmsreader/
fi
fdroid update --pretty
fdroid deploy
find /var/www/upmiigo.de/fdroid -type d -exec chmod 755 {} \;
find /var/www/upmiigo.de/fdroid -type f -exec chmod 644 {} \;
echo "Veröffentlicht: $(basename "$APK")"
