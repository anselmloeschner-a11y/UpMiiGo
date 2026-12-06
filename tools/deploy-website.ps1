# Webseite upmiigo.de aktualisieren (nur HTML/CSS/Bilder; download/ und fdroid/ bleiben unangetastet).
# Aufruf im Repo-Wurzelordner:  powershell -ExecutionPolicy Bypass -File tools\deploy-website.ps1
$ErrorActionPreference = "Stop"
$srv = "root@api.upmiigo.de"
Set-Location (Join-Path $PSScriptRoot "..")

ssh $srv "rm -rf /tmp/upmiigo-web"
scp -r website "${srv}:/tmp/upmiigo-web"
ssh $srv "rsync -a --delete --exclude deploy --exclude README.md --exclude download --exclude fdroid /tmp/upmiigo-web/ /var/www/upmiigo.de/ && chown -R root:root /var/www/upmiigo.de && find /var/www/upmiigo.de -path /var/www/upmiigo.de/fdroid -prune -o -type d -exec chmod 755 {} + && find /var/www/upmiigo.de -path /var/www/upmiigo.de/fdroid -prune -o -type f -exec chmod 644 {} + && echo Webseite aktualisiert."
