#!/bin/bash
# Richtet das F-Droid-Repo für UpMiiGo auf dem Server ein (einmalig, als root).
# Aufruf über setup-server.ps1 vom Windows-PC aus. Mehrfach ausführen schadet nicht.
set -euo pipefail

SRC=/tmp/upmiigo-fdroid          # hierhin hat setup-server.ps1 die Metadaten kopiert
WORK=/srv/fdroid                  # Arbeitsordner mit Repo-Schlüssel (nicht öffentlich)
WEB=/var/www/upmiigo.de/fdroid    # öffentlich: https://upmiigo.de/fdroid/repo
APP=de.upmiigo.miibmsreader

echo "== Paket installieren"
apt-get update -qq
apt-get install -y fdroidserver rsync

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

echo "== Arbeitsordner"
mkdir -p "$WORK"
chmod 700 "$WORK"
cd "$WORK"
if [ ! -f config.yml ]; then
  fdroid init < /dev/null
fi

add_cfg() { grep -q "^$1:" config.yml || printf '%s\n' "$2" >> config.yml; }
add_cfg repo_url        "repo_url: https://upmiigo.de/fdroid/repo"
add_cfg repo_name       "repo_name: UpMiiGo"
add_cfg repo_description "repo_description: Offizielles F-Droid-Repo der App UpMiiGo (Akku-Diagnose für Seat Mii electric, VW e-up! und Skoda Citigo e iV). Official F-Droid repo of the UpMiiGo app."
add_cfg repo_icon       "repo_icon: icon.png"
add_cfg archive_older   "archive_older: 3"
add_cfg serverwebroot   "serverwebroot: $WEB"
chmod 600 config.yml

echo "== Metadaten"
mkdir -p metadata repo "$WEB"
cp "$SRC/$APP.yml" "metadata/$APP.yml"
rm -rf "metadata/$APP"
mkdir -p "metadata/$APP"
cp -r "$SRC/meta/." "metadata/$APP/"
cp "$SRC/meta/de-DE/images/icon.png" repo/icon.png

echo "== Index erzeugen und veröffentlichen"
fdroid update --pretty
fdroid deploy
find "$WEB" -type d -exec chmod 755 {} \;
find "$WEB" -type f -exec chmod 644 {} \;

echo "== Sicherung des Repo-Schlüssels"
mkdir -p /root/fdroid-backup
chmod 700 /root/fdroid-backup
cp config.yml keystore.p12 /root/fdroid-backup/

PASS=$(sed -n 's/^keystorepass: *//p' config.yml | tr -d "'\"")
FP=$(keytool -list -v -keystore keystore.p12 -storetype PKCS12 -storepass "$PASS" 2>/dev/null \
     | sed -n 's/^[[:space:]]*SHA256: *//p' | head -n1 | tr -d ':' | tr 'A-F' 'a-f')
echo
echo "Fertig."
echo "Repo-Link: https://upmiigo.de/fdroid/repo?fingerprint=$FP"
echo "WICHTIG: /root/fdroid-backup/keystore.p12 und config.yml zusätzlich offline sichern."
