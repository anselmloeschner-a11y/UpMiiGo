# Je Version: signierte APK veröffentlichen (F-Droid-Repo, Download auf upmiigo.de, version.json, Webseite).
# Vorher: website/index.html und website/en/index.html auf die neue Version und SHA-256 umstellen.
# Aufruf im Repo-Wurzelordner:
#   powershell -ExecutionPolicy Bypass -File tools\fdroid\publish-apk.ps1 -Apk "C:\Pfad\app-Signed.apk" -Version 1.6.0
param(
  [Parameter(Mandatory = $true)][string]$Apk,
  [Parameter(Mandatory = $true)][string]$Version
)
$ErrorActionPreference = "Stop"
$srv = "root@api.upmiigo.de"
Set-Location (Join-Path $PSScriptRoot "..\..")
$v = [Version]$Version
$code = 2000000 + $v.Major * 10000 + $v.Minor * 100 + [Math]::Max($v.Build, 0)
$name = "de.upmiigo.miibmsreader_$code.apk"
Write-Host "UpMiiGo $Version, versionCode $code"

ssh $srv "rm -rf /tmp/upmiigo-fdroid && mkdir -p /tmp/upmiigo-fdroid/meta"
scp -r fastlane/metadata/android/de-DE fastlane/metadata/android/en-US "${srv}:/tmp/upmiigo-fdroid/meta/"
scp -r website "${srv}:/tmp/upmiigo-fdroid/web"
scp tools/fdroid/add-apk.sh "${srv}:/tmp/upmiigo-fdroid/"
scp $Apk "${srv}:/tmp/upmiigo-fdroid/$name"
# Windows-Zeilenenden (CRLF) entfernen, sonst scheitert bash an "set -o pipefail\r"
ssh $srv "sed -i 's/\r$//' /tmp/upmiigo-fdroid/*.sh"
ssh $srv "bash /tmp/upmiigo-fdroid/add-apk.sh /tmp/upmiigo-fdroid/$name $Version $code"
