#!/bin/bash
# Veröffentlicht eine signierte APK (als root): F-Droid-Repo, Download-Ordner, version.json, Webseite.
# Aufruf über publish-apk.ps1 vom Windows-PC aus:  add-apk.sh <apk> <version> <versionCode>
set -euo pipefail
APK="$1"; VER="$2"; CODE="$3"
WORK=/srv/fdroid

# fdroidserver 2.2.1 aus Debian 12 kann APKs neuer Build-Tools nicht lesen („res1 must be zero!“),
# deshalb eine neuere Version in einer eigenen Python-Umgebung (apksigner kommt weiter aus Debian).
FDROID=/opt/fdroidserver/bin/fdroid
if ! "$FDROID" --version 2>/dev/null | grep -q '^2\.4\.6'; then
  echo "== fdroidserver 2.4.6 einrichten (/opt/fdroidserver)"
  apt-get install -y -qq python3-venv
  python3 -m venv /opt/fdroidserver
  /opt/fdroidserver/bin/pip install --quiet --upgrade pip
  /opt/fdroidserver/bin/pip install --quiet 'fdroidserver==2.4.6'
fi
fdroid() { "$FDROID" "$@"; }
DL=/var/www/upmiigo.de/download
SRC=/tmp/upmiigo-fdroid

echo "== F-Droid-Repo"
cd "$WORK"
cp "$APK" repo/
if [ -d "$SRC/meta" ]; then
  rm -rf metadata/de.upmiigo.miibmsreader
  mkdir -p metadata/de.upmiigo.miibmsreader
  cp -r "$SRC/meta/." metadata/de.upmiigo.miibmsreader/
fi
fdroid update --pretty
fdroid deploy
find /var/www/upmiigo.de/fdroid -type d -exec chmod 755 {} \;
find /var/www/upmiigo.de/fdroid -type f -exec chmod 644 {} \;

echo "== Download-Ordner und version.json"
mkdir -p "$DL"
install -m 644 "$APK" "$DL/upmiigo-$VER.apk"
( cd "$DL" && sha256sum "upmiigo-$VER.apk" > "upmiigo-$VER.sha256.txt" && chmod 644 "upmiigo-$VER.sha256.txt" )
SHA=$(cut -d' ' -f1 "$DL/upmiigo-$VER.sha256.txt")
SIZE=$(stat -c %s "$DL/upmiigo-$VER.apk")
cat > "$DL/version.json.new" <<JSON
{ "versionCode": $CODE, "versionName": "$VER",
  "apk": "https://upmiigo.de/download/upmiigo-$VER.apk", "sha256": "$SHA",
  "size": $SIZE, "minSdk": 26, "published": "$(date +%F)",
  "page": "https://upmiigo.de/#bezug", "pageEn": "https://upmiigo.de/en/#get" }
JSON
chmod 644 "$DL/version.json.new"
mv "$DL/version.json.new" "$DL/version.json"

echo "== Webseite"
if [ -d "$SRC/web" ]; then
  rsync -a --delete --exclude deploy --exclude README.md --exclude download --exclude fdroid "$SRC/web/" /var/www/upmiigo.de/
  chown -R root:root /var/www/upmiigo.de
  find /var/www/upmiigo.de -type d -exec chmod 755 {} \;
  find /var/www/upmiigo.de -type f -exec chmod 644 {} \;
fi

echo
echo "Veröffentlicht: UpMiiGo $VER (versionCode $CODE), SHA-256 $SHA"
echo "Alte APKs in $DL bleiben liegen; bei Bedarf von Hand löschen."
