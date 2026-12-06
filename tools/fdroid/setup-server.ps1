# Einmalig: F-Droid-Repo auf dem Server einrichten.
# Aufruf im Repo-Wurzelordner:  powershell -ExecutionPolicy Bypass -File tools\fdroid\setup-server.ps1
$ErrorActionPreference = "Stop"
$srv = "root@api.upmiigo.de"
Set-Location (Join-Path $PSScriptRoot "..\..")

ssh $srv "rm -rf /tmp/upmiigo-fdroid && mkdir -p /tmp/upmiigo-fdroid/meta"
scp -r fastlane/metadata/android/de-DE fastlane/metadata/android/en-US "${srv}:/tmp/upmiigo-fdroid/meta/"
scp tools/fdroid/setup-server.sh tools/fdroid/add-apk.sh tools/fdroid/de.upmiigo.miibmsreader.yml "${srv}:/tmp/upmiigo-fdroid/"
# Windows-Zeilenenden (CRLF) entfernen, sonst scheitert bash an "set -o pipefail\r"
ssh $srv "sed -i 's/\r$//' /tmp/upmiigo-fdroid/*.sh /tmp/upmiigo-fdroid/*.yml"
ssh $srv "bash /tmp/upmiigo-fdroid/setup-server.sh"
