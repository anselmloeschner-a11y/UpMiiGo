# UpMiiGo veröffentlichen: GitHub-Releases, Obtainium, eigenes F-Droid-Repo

Gilt für Version 1.6.0 und neuer. IzzyOnDroid und das offizielle F-Droid kommen nicht in Frage
(KI-Regel bei IzzyOnDroid, .NET for Android lässt sich bei F-Droid nicht aus dem Quellcode bauen).

## 1. Version festlegen

- In `src/MiiBmsReader/MiiBmsReader.csproj` nur `<AppVersion>` ändern (Major.Minor.Patch, je 0–99).
- Release-versionCode = 2.000.000 + Major·10.000 + Minor·100 + Patch (1.6.0 → 2010600, 1.6.1 → 2010601, 1.7.0 → 2010700).
- Änderungen für den Release in `fastlane/metadata/android/de-DE/changelogs/<versionCode>.txt` und `en-US/...` eintragen
  (kurz, höchstens 500 Zeichen).

## 2. Release-APK bauen und signieren

**Immer mit dem bisherigen Schlüssel (Zertifikat „CN=Anselm L“) signieren.** Sonst können bestehende Installationen
nicht aktualisiert werden. SHA-256 des Zertifikats:
`DD:63:B0:45:42:7A:33:B4:61:8D:7C:42:A5:46:47:83:62:EC:B6:BF:25:E4:E8:F2:AD:7F:FE:14:A4:77:1C:AD`

Variante A: Visual Studio → Archivieren (wie bisher).

Variante B: Kommandozeile (PowerShell), Passwörter nur als Umgebungsvariablen:

```powershell
$env:UPMIIGO_KEYSTORE = "C:\Pfad\zu\anselm.keystore"
$env:UPMIIGO_KEY_ALIAS = "<alias>"
$env:UPMIIGO_KEYSTORE_PASS = "<passwort>"
$env:UPMIIGO_KEY_PASS = "<passwort>"
dotnet publish src/MiiBmsReader/MiiBmsReader.csproj -c Release "-p:AndroidSdkDirectory=C:\Program Files (x86)\Android\android-sdk"
```

Ohne `UPMIIGO_KEYSTORE` wird die `-Signed.apk` nur mit dem Debug-Schlüssel signiert und taugt nicht zur Verteilung.
Nicht zwei Release-Builds gleichzeitig starten (gemeinsames `obj\Release` unter `C:\Build\MiiBmsReader`).

Prüfen: `apksigner verify --print-certs upmiigo-1.6.0.apk` muss den Fingerabdruck oben zeigen.
Die APK in `upmiigo-<version>.apk` umbenennen.

## 3. Quellcode und GitHub-Release (für Obtainium)

Einmalig:

```powershell
git init -b main
git add .
git commit -m "UpMiiGo 1.6.0"
# Leeres öffentliches Repo auf GitHub anlegen (ohne README/LICENSE), dann:
git remote add origin https://github.com/<konto>/upmiigo.git
git push -u origin main
```

Vor dem ersten Push prüfen, dass keine Keystore-Datei, keine Passwörter und keine Server-Zugangsdaten im Ordner liegen
(`.gitignore` schließt `*.keystore`, `*.jks` und `*.user` aus).

Je Version:

```powershell
git tag v1.6.0
git push origin v1.6.0
```

Dann auf GitHub unter Releases → „Draft a new release“ den Tag wählen, die signierte `upmiigo-1.6.0.apk` anhängen,
Änderungen als Text eintragen, veröffentlichen.

Nutzer fügen in **Obtainium** einfach `https://github.com/<konto>/upmiigo` hinzu und bekommen neue Releases automatisch angezeigt.

## 4. Eigenes F-Droid-Repo auf upmiigo.de

Einmalig auf dem Server (Debian/Ubuntu):

```bash
sudo apt install fdroidserver
mkdir -p ~/fdroid && cd ~/fdroid
fdroid init          # legt config.yml und einen eigenen Repo-Schlüssel (keystore.p12) an
```

In `config.yml` setzen:

```yaml
repo_url: https://upmiigo.de/fdroid/repo
repo_name: UpMiiGo
repo_description: Offizielles F-Droid-Repo der App UpMiiGo.
repo_icon: icon.png
```

Der Repo-Schlüssel (`keystore.p12`) signiert nur den Index, nicht die App. Er muss sicher gesichert werden:
geht er verloren, müssen alle Nutzer das Repo neu hinzufügen.

Metadaten: `metadata/de.upmiigo.miibmsreader.yml` anlegen, z. B.

```yaml
License: GPL-3.0-or-later
AuthorName: Anselm L.
WebSite: https://upmiigo.de
SourceCode: https://github.com/<konto>/upmiigo
IssueTracker: https://github.com/<konto>/upmiigo/issues
Categories:
  - Connectivity
  - Science & Education
AntiFeatures:
  NonFreeNet:
    en-US: Optional anonymous SoH comparison and update check use upmiigo.de.
```

Texte, Icon und Screenshots: den Inhalt von `fastlane/metadata/android/` aus dem App-Repo nach
`~/fdroid/metadata/de.upmiigo.miibmsreader/` kopieren (gleiche Ordnerstruktur, `de-DE/`, `en-US/`).

Je Version:

```bash
cp /tmp/upmiigo-1.6.0.apk ~/fdroid/repo/
cd ~/fdroid && fdroid update --create-metadata
sudo rsync -a --delete ~/fdroid/repo/ /var/www/upmiigo.de/fdroid/repo/
```

`fdroid update` legt dazu `repo/index.html` mit Repo-Link, Fingerabdruck und QR-Code an. Der Link hat die Form
`https://upmiigo.de/fdroid/repo?fingerprint=<SHA-256 des Repo-Schlüssels>`.
Nutzer fügen diesen Link in F-Droid, Droid-ify oder Neo Store hinzu.

Hinweis Apache: `/var/www/upmiigo.de/fdroid/` darf nicht vom rsync der Webseite gelöscht werden
(dort wie bei `download` ein `--exclude fdroid` ergänzen).

## 5. Update-Hinweis in der App

`https://upmiigo.de/download/version.json` muss beim ersten Release im neuen Schema den neuen versionCode
(2010600) tragen. Sonst vergleicht der eingebaute Update-Hinweis falsch.
