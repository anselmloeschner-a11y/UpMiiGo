# Je Version: signierte APK ins F-Droid-Repo auf upmiigo.de bringen.
# Aufruf im Repo-Wurzelordner:
#   powershell -ExecutionPolicy Bypass -File tools\fdroid\publish-apk.ps1 -Apk "C:\Pfad\de.upmiigo.miibmsreader-Signed.apk" -Version 1.6.0
param(
  [Parameter(Mandatory = $true)][string]$Apk,
  [Parameter(Mandatory = $true)][string]$Version
)
$ErrorActionPreference = "Stop"
$srv = "root@api.upmiigo.de"
Set-Location (Join-Path $PSScriptRoot "..\..")
$name = "de.upmiigo.miibmsreader_$Version.apk"

ssh $srv "rm -rf /tmp/upmiigo-fdroid && mkdir -p /tmp/upmiigo-fdroid/meta"
scp -r fastlane/metadata/android/de-DE fastlane/metadata/android/en-US "${srv}:/tmp/upmiigo-fdroid/meta/"
scp tools/fdroid/add-apk.sh "${srv}:/tmp/upmiigo-fdroid/"
scp $Apk "${srv}:/tmp/upmiigo-fdroid/$name"
# Windows-Zeilenenden (CRLF) entfernen, sonst scheitert bash an "set -o pipefail\r"
ssh $srv "sed -i 's/\r$//' /tmp/upmiigo-fdroid/*.sh /tmp/upmiigo-fdroid/*.yml"
ssh $srv "bash /tmp/upmiigo-fdroid/add-apk.sh /tmp/upmiigo-fdroid/$name"
