@echo off
rem Aktuellen Stand vom Server ins Projekt holen (überschreibt geänderte Dateien, löscht nichts)
set SRV=root@api.upmiigo.de
set PROJ=C:\Users\Anselm\IONOS HiDrive\repos\MiiBmsReader

cd /d "%PROJ%" || (echo Projektordner nicht gefunden: %PROJ% & pause & exit /b 1)

echo Webseite ...
ssh %SRV% "tar -C /tmp/upmiigo-website --exclude=./Screenshots --exclude=./download -cf - ." | tar -xf - -C website

echo API ...
ssh %SRV% "tar -C /tmp/upmiigo-api --exclude=./node_modules -cf - ." | tar -xf - -C server

echo Fertig.
pause