# Infoseite upmiigo.de

Statische Webseite (nur HTML und CSS, kein PHP, kein JavaScript, keine Cookies, keine externen Inhalte)
auf Deutsch und Englisch. Läuft auf dem netcup-Server neben `api.upmiigo.de`.

```
website/
  index.html            Startseite Deutsch       → https://upmiigo.de/
  impressum.html        Impressum (Platzhalter!)
  datenschutz.html      Datenschutz der Webseite (Platzhalter!)
  404.html              Fehlerseite (zweisprachig)
  robots.txt
  download/             nur auf dem Server: APK und Prüfsumme (nicht im Projekt, siehe „Neue APK veröffentlichen“)
  en/index.html         Startseite Englisch      → https://upmiigo.de/en/
  en/imprint.html       Imprint
  en/privacy.html       Privacy
  assets/style.css      Farben wie in der App (UiTheme.cs), hell/dunkel automatisch
  assets/icon.svg       App-Icon (gleiche Pfade wie ic_launcher_foreground.xml)
  deploy/upmiigo-web.conf.example   Apache-VirtualHost
```

Der Datenschutzhinweis zum SOH-Vergleich wird nicht kopiert, sondern verlinkt:
`https://api.upmiigo.de/datenschutz.html` bzw. `…/datenschutz-en.html` (kommt aus `server/public/`).

## Vor dem Veröffentlichen: Platzhalter ersetzen

Alles in eckigen Klammern `[…]` ist ein Platzhalter und auf der Seite gelb hinterlegt.
Finden (in PowerShell, im Ordner `website`):

```powershell
Select-String -Path *.html, en\*.html -Pattern '\[' | Select-Object Path, LineNumber, Line
```

- Name, Anschrift, E-Mail in `impressum.html`, `en/imprint.html`, `datenschutz.html`, `en/privacy.html`
- Kontaktadresse und Download-Abschnitt („App bekommen“) in `index.html` und `en/index.html`
- Hinweis zum Auftragsverarbeitungsvertrag mit netcup in `datenschutz.html` (danach Satz löschen)

Ansehen ohne Server: `index.html` im Browser öffnen geht nur eingeschränkt, weil die Links mit `/` beginnen.
Besser lokal kurz einen Server starten, z. B. `python -m http.server 8000` im Ordner `website`, dann
`http://localhost:8000/`.

## Veröffentlichen (einmalig, per SSH auf dem Server)

Voraussetzungen: Apache läuft schon (für `api.upmiigo.de`), `mod_headers` ist an, certbot ist installiert.
`<benutzer>` und `<server>` durch deine Werte ersetzen.

### 1. DNS prüfen

Beim Domain-Anbieter müssen `upmiigo.de` und `www.upmiigo.de` per A-Eintrag (und AAAA, falls IPv6)
auf die IP des netcup-Servers zeigen. Prüfen:

```bash
dig +short upmiigo.de
dig +short www.upmiigo.de
dig +short api.upmiigo.de     # zum Vergleich, muss dieselbe IP sein
```

### 2. Dateien hochladen (vom Windows-Rechner, PowerShell)

```powershell
ssh <benutzer>@<server> "rm -rf /tmp/upmiigo-web"
scp -r "C:\Users\Anselm\IONOS HiDrive\repos\MiiBmsReader\website" <benutzer>@<server>:/tmp/upmiigo-web
```

### 3. Auf dem Server einrichten

```bash
ssh <benutzer>@<server>

# Webordner anlegen und Dateien hineinkopieren (rsync fehlt? sudo apt install -y rsync)
sudo mkdir -p /var/www/upmiigo.de
sudo rsync -a --delete --exclude deploy --exclude README.md --exclude download --exclude fdroid /tmp/upmiigo-web/ /var/www/upmiigo.de/
sudo chown -R root:root /var/www/upmiigo.de
sudo find /var/www/upmiigo.de -type d -exec chmod 755 {} \;
sudo find /var/www/upmiigo.de -type f -exec chmod 644 {} \;

# VirtualHost einrichten
sudo cp /tmp/upmiigo-web/deploy/upmiigo-web.conf.example /etc/apache2/sites-available/upmiigo-web.conf
sudo a2enmod headers
sudo a2ensite upmiigo-web
sudo apache2ctl configtest && sudo systemctl reload apache2

# Prüfen, dass Apache upmiigo.de jetzt kennt (und nicht der Default-Host antwortet)
sudo apache2ctl -S 2>/dev/null | grep -i upmiigo
curl -sI http://upmiigo.de/ | head -n 1     # erwartet: HTTP/1.1 200 OK
```

### 4. HTTPS mit certbot

```bash
sudo certbot --apache -d upmiigo.de -d www.upmiigo.de
```

Certbot legt `upmiigo-web-le-ssl.conf` an, leitet HTTP auf HTTPS um und erneuert das Zertifikat automatisch
(wie bei `api.upmiigo.de`). Wenn certbot fragt, ob umgeleitet werden soll: ja (Redirect).

### 5. Testen

```bash
curl -sI https://upmiigo.de/ | head -n 1              # 200
curl -sI https://www.upmiigo.de/en/ | grep -i location  # → https://upmiigo.de/en/
curl -sI https://upmiigo.de/gibtsnicht | head -n 1    # 404
sudo certbot renew --dry-run

# Datenschutz: nach ein paar Aufrufen darf hier keine Zeile mit upmiigo.de stehen
sudo grep -c '^upmiigo.de' /var/log/apache2/other_vhosts_access.log
```

Im Browser: `https://upmiigo.de/`, `https://upmiigo.de/en/`, Impressum und Datenschutz durchklicken.

## Aktualisieren

Dateien ändern, wieder nach `/tmp/upmiigo-web/` hochladen (Schritt 2), dann auf dem Server:

```bash
sudo rsync -a --delete --exclude deploy --exclude README.md --exclude download --exclude fdroid /tmp/upmiigo-web/ /var/www/upmiigo.de/
```

Apache muss dafür nicht neu geladen werden. Nur nach Änderungen an `upmiigo-web.conf` nötig:
`sudo apache2ctl configtest && sudo systemctl reload apache2`.

## Neue APK veröffentlichen

Die APK liegt nur auf dem Server in `/var/www/upmiigo.de/download/` (zu groß fürs Repository). Darum steht in
den rsync-Befehlen `--exclude download`, sonst würde `--delete` die APK beim Aktualisieren löschen.

1. Signierte Release-APK hochladen (PowerShell):
   `scp "<Pfad>\de.upmiigo.miibmsreader-Signed.apk" <benutzer>@<server>:/tmp/upmiigo-apk/`
2. Auf dem Server (Version anpassen, alte Datei bleibt liegen, bis die Seite umgestellt ist):

```bash
V=1.3
cd /var/www/upmiigo.de/download
sudo install -m 644 /tmp/upmiigo-apk/*.apk upmiigo-$V.apk
sudo sh -c "sha256sum upmiigo-$V.apk > upmiigo-$V.sha256.txt"
cat upmiigo-$V.sha256.txt
```

3. In `index.html` (Abschnitt `id="bezug"`) und `en/index.html` (`id="get"`) Dateiname, Version, Größe und
   SHA-256 der Datei anpassen, dann wie unter „Aktualisieren“ hochladen und kopieren. Der Fingerabdruck des
   Signaturzertifikats bleibt gleich, solange dieselbe Keystore-Datei signiert. Ändert er sich, lassen sich
   Updates nicht über die alte Version installieren.
4. Alte APK und Prüfsumme löschen: `sudo rm /var/www/upmiigo.de/download/upmiigo-<alt>.*`

Die Prüfsummen-Datei heißt bewusst `.sha256.txt` und nicht `.apk.sha256`: Apache wertet jede Endung im Namen
aus und würde sie sonst als APK ausliefern.

## Download-Zähler (nur auf dem Server)

Apache zählt APK-Downloads ohne personenbezogene Daten. Im HTTPS-VirtualHost
`/etc/apache2/sites-available/upmiigo-web-le-ssl.conf` stehen dafür unter `CustomLog /dev/null common`:

```apache
SetEnvIf Request_URI "^/download/[^/]+\.apk$" upmiigo_apk
LogFormat "%{%Y-%m-%d}t %m %U %>s %B" upmiigo_apk
CustomLog /var/log/upmiigo/apk-downloads.log upmiigo_apk env=upmiigo_apk
```

Jede Zeile enthält nur Tag, Methode, Datei, Status und Bytes, keine IP, keine Uhrzeit und keinen Browser. Das
Protokoll liegt bewusst nicht in `/var/log/apache2`, dort würde logrotate es nach 14 Tagen löschen. Auswertung:
`sudo upmiigo-downloads` (gezählt werden nur vollständige Downloads). Die Zahlen stehen außerdem auf der
Serverstatus-Seite von loeschner-server.de. Die Datenschutzerklärung (Abschnitt 2) erwähnt den Zähler.

## Inhalte pflegen

- **Nach Änderungen an `assets/style.css`** die Versionsnummer im Link aller Seiten erhöhen
  (`/assets/style.css?v=…`, z. B. per Suchen und Ersetzen). Apache erlaubt Browsern, CSS eine Woche zu cachen, ohne
  neue Nummer sehen Besucher sonst bis zu einer Woche die alte Gestaltung.
- **Bildschirmfotos** liegen in `assets/screens/` (922 × 1521 px, oben wird beim Anzeigen nichts abgeschnitten, unten
  schon). Neue Bilder als weiteres `<li>` in die Galerie `id="bilder"` bzw. `id="screens"` einfügen, mit Alt-Text.

- **Adapterliste**: steht in `index.html` und `en/index.html` als Tabelle. Quelle ist
  `src/MiiBmsReader/MainActivity.Adapters.cs`. Bei neuen Testergebnissen beides anpassen.
- **Download**: Abschnitt `id="bezug"` bzw. `id="get"`. Dort steht ein Kommentar, wo der Link hinkommt.
- **Texte zur App**: orientieren sich an der Haupt-README. Neue Funktionen als weitere `<div class="card">` im
  Abschnitt „Funktionen“ ergänzen (Deutsch und Englisch).
