# UpMiiGo-Server: anonymer SOH-Vergleich (Node.js + MySQL)

Kleiner Node.js-Dienst für den freiwilligen SOH-Vergleich in der App. Er läuft als systemd-Dienst
auf `127.0.0.1:3080`. Apache nimmt die Anfragen für `api.upmiigo.de` an und reicht sie weiter
(Reverse Proxy), Let's Encrypt liefert das HTTPS-Zertifikat. Einzige Abhängigkeit: `mysql2`.

```
server/
  src/server.js        HTTP-Dienst (Routen, JSON, Datenschutzseiten)
  src/api.js           Logik: Prüfungen, Speichern, Löschen, Missbrauchsschutz
  src/db.js            MySQL-Anbindung
  public/              datenschutz.html, datenschutz-en.html
  schema.sql           Tabellen (neue Datenbank)
  migrations/          Nachrüsten einer bestehenden Datenbank
  deploy/              systemd-Dienst, Apache-VirtualHost, Vorlage für die Zugangsdaten
  test/                Tests ohne MySQL (npm test, Node 22 oder neuer)
  package.json, package-lock.json
```

## Schnittstelle

| Aufruf | Inhalt | Antwort |
|---|---|---|
| `POST /v1/report` | `{"id","secret","soh","soh_err"?,"bms_soh"?,"km","battery","adapter"?,"adapter_conn"?,"year"?}` | `{"ok":true,"created":true/false}` |
| `POST /v1/delete` | `{"id","secret"}` | `{"ok":true}` oder 404 |
| `GET /v1/points?battery=36.8kWh` | – | `{"points":[[km,soh,jahr],…],"count":n}` (jahr kann `null` sein; km mit festem Versatz je Fahrzeug, siehe unten) |
| `GET /v1/adapters` | – | `{"adapters":[{"adapter":"obdlink-lx","conn":"classic","vehicles":n},…]}` |
| `GET /datenschutz.html`, `/datenschutz-en.html` | – | Datenschutzhinweis |

- `id` = 32 Hex-Zeichen, `secret` = 64 Hex-Zeichen. Beides erzeugt die App zufällig. Gespeichert wird nur der SHA-256 des Geheimnisses.
- Plausibilität: SOH 50–110 %, km 0–500.000, bekannte Akku-Variante. Der Server rundet selbst noch einmal (SOH auf 0,5, km auf 1000).
- `adapter` ist ein Modell aus einer festen Liste (`obdlink-lx`, `obdlink-mx`, `obdlink-cx`, `obdlink-other`, `veepeak`,
  `vgate-icar`, `vgate-vlinker`, `elm327-generic`, `other`), `adapter_conn` ist `classic` oder `ble`. Andere Werte
  verwirft der Server. Jeder Eintrag in `/v1/adapters` steht für ein Fahrzeug, bei dem die App mit diesem Adapter
  eine SOH-Schätzung berechnen konnte.
- Gespeichert wird der km-Stand auf 1.000 gerundet. In `/v1/points` bekommt jeder Punkt einen festen Versatz von
  −500 … +499 km (aus dem SHA-256 seiner Kennung, `jitterKm`), damit die Grafik keine Streifen zeigt. Die App rechnet
  für den eigenen Punkt genauso.
- `year` ist freiwillig: Erstzulassung oder Modelljahr, nur das Jahr als ganze Zahl von 2019 bis zum laufenden Jahr + 1.
  Andere Werte lehnt der Server ab (422). Die FIN selbst sendet die App nie.
- Den Monat setzt der Server. Einträge ohne Aktualisierung seit 24 Monaten werden automatisch gelöscht.
- Für das Betreiber-Dashboard zählt der Server je Tag (UTC) nur, wie viele Einträge neu angelegt, aktualisiert und
  gelöscht wurden (Tabelle `upload_stats`, ohne Kennung, Löschung nach 24 Monaten). Fehlt die Tabelle, klappen Uploads
  trotzdem, es wird nur nicht gezählt.
- Grenzen (in `src/api.js`, `DEFAULT_LIMITS`): 30 Schreibzugriffe und 120 Abrufe je Anschluss und Stunde,
  5 neue Fahrzeuge je Anschluss und Tag, 300 neue Fahrzeuge insgesamt je Stunde, 6 Aktualisierungen je Fahrzeug und Stunde.
- **Keine IP-Adressen gespeichert:** Für die Grenzen wird ein gekürzter HMAC aus IP und einem täglich neuen
  Zufallswert gebildet. Zähler und Zufallswerte werden nach spätestens 24 Stunden gelöscht. Der Dienst schreibt
  kein Zugriffsprotokoll, Apache ebenfalls nicht (siehe VirtualHost).

## Einrichtung per SSH (einmalig)

Für Debian/Ubuntu mit Apache und MySQL/MariaDB (LAMP bei netcup). Jeder Schritt endet mit einem **Prüfpunkt**.
Erst weitermachen, wenn der Prüfpunkt passt. Zugangsdaten gibst du nur auf dem Server ein, nirgendwo sonst.

In den Befehlen ersetzt du `<benutzer>` durch deinen SSH-Benutzer. Als Server dient `api.upmiigo.de`.

### 0. DNS prüfen

`api.upmiigo.de` muss per A-Eintrag (und AAAA, falls IPv6) auf den netcup-Server zeigen. Auf dem PC in PowerShell:

```powershell
Resolve-DnsName api.upmiigo.de -Type A
```

**Prüfpunkt:** Die angezeigte IP ist die deines Servers.

### 1. Voraussetzungen auf dem Server

```bash
ssh <benutzer>@api.upmiigo.de
node -v            # 18 oder neuer nötig, 22 empfohlen
mysql --version
apache2 -v
which rsync        # fehlt es: sudo apt install -y rsync
```

Fehlt Node.js oder ist es älter als 18, installier Node 22 LTS:

```bash
curl -fsSL https://deb.nodesource.com/setup_22.x | sudo -E bash -
sudo apt install -y nodejs
```

**Prüfpunkt:** `node -v` zeigt `v18` oder höher, `which node` zeigt `/usr/bin/node`.
Steht dort ein anderer Pfad, merk ihn dir für Schritt 5.

### 2. Dateien hochladen

Auf deinem Windows-PC in PowerShell, im Ordner `MiiBmsReader`:

```powershell
ssh <benutzer>@api.upmiigo.de "rm -rf /tmp/upmiigo-api"
scp -r server <benutzer>@api.upmiigo.de:/tmp/upmiigo-api
```

Dann auf dem Server:

```bash
sudo useradd --system --no-create-home --shell /usr/sbin/nologin upmiigo
sudo mkdir -p /opt/upmiigo-api
sudo rsync -a --delete --exclude node_modules --exclude test /tmp/upmiigo-api/ /opt/upmiigo-api/
cd /opt/upmiigo-api && sudo npm ci --omit=dev
sudo chown -R root:upmiigo /opt/upmiigo-api
sudo chmod -R u=rwX,g=rX,o= /opt/upmiigo-api
```

Meldet `useradd`, dass es den Benutzer schon gibt, ist das in Ordnung.

**Prüfpunkt:** `ls /opt/upmiigo-api` zeigt `src`, `public`, `migrations`, `schema.sql`, `node_modules`.

### 3. Datenbank anlegen

Erst ein langes Passwort erzeugen und kurz notieren (du brauchst es in Schritt 4):

```bash
openssl rand -base64 30
```

Dann Datenbank, Benutzer und Tabellen anlegen. `LANGES-PASSWORT` durch das erzeugte Passwort ersetzen:

```bash
sudo mysql -e "CREATE DATABASE upmiigo CHARACTER SET ascii;
  CREATE USER 'upmiigo'@'localhost' IDENTIFIED BY 'LANGES-PASSWORT';
  GRANT SELECT, INSERT, UPDATE, DELETE ON upmiigo.* TO 'upmiigo'@'localhost';"
sudo mysql upmiigo < /opt/upmiigo-api/schema.sql
```

`schema.sql` enthält schon alle Spalten. Die Dateien in `migrations/` brauchst du bei einer neuen Datenbank nicht.

**Prüfpunkt:**

```bash
sudo mysql upmiigo -e "SHOW TABLES; SHOW COLUMNS FROM soh_reports LIKE 'vehicle_year';"
```

Zeigt die Tabellen `daily_salts`, `rate_limits`, `soh_reports` und eine Zeile `vehicle_year`.

### 4. Zugangsdaten für den Dienst

```bash
sudo cp /opt/upmiigo-api/deploy/upmiigo-api.env.example /etc/upmiigo-api.env
sudo nano /etc/upmiigo-api.env        # bei DB_PASSWORD das Passwort aus Schritt 3 eintragen
sudo chown root:root /etc/upmiigo-api.env
sudo chmod 600 /etc/upmiigo-api.env
```

**Prüfpunkt:** `sudo ls -l /etc/upmiigo-api.env` zeigt `-rw------- 1 root root`.

### 5. Dienst starten

Liegt `node` nicht unter `/usr/bin/node` (Schritt 1), in der kopierten Datei die Zeile `ExecStart` anpassen.

```bash
sudo cp /opt/upmiigo-api/deploy/upmiigo-api.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now upmiigo-api
```

**Prüfpunkt:**

```bash
systemctl is-active upmiigo-api                 # active
curl -s http://127.0.0.1:3080/                  # {"service":"UpMiiGo SOH-Vergleich",…}
sudo ss -ltnp | grep 3080                       # nur 127.0.0.1:3080, nicht 0.0.0.0
```

Zeigt `is-active` etwas anderes, steht der Grund in `sudo journalctl -u upmiigo-api -n 30`.

### 6. Apache als Reverse Proxy

Prüf zuerst, ob es für `api.upmiigo.de` schon einen VirtualHost gibt:

```bash
sudo apache2ctl -S 2>/dev/null | grep -i api.upmiigo.de
```

Steht dort eine andere Datei als `upmiigo-api.conf`, schalte sie mit `sudo a2dissite <name>` ab. Dann:

```bash
sudo a2enmod proxy proxy_http headers
sudo cp /opt/upmiigo-api/deploy/apache-vhost.conf.example /etc/apache2/sites-available/upmiigo-api.conf
sudo a2ensite upmiigo-api
sudo apache2ctl configtest && sudo systemctl reload apache2
```

Der VirtualHost schreibt **kein Zugriffsprotokoll** und im Fehlerprotokoll **keine Client-IP**. Wichtig ist die Zeile
`CustomLog /dev/null common`. Fehlt sie, protokolliert Debian/Ubuntu über `other-vhosts-access-log.conf` trotzdem
jeden Aufruf mit IP nach `/var/log/apache2/other_vhosts_access.log`.

**Prüfpunkt:** `configtest` meldet `Syntax OK`, und `curl -s http://api.upmiigo.de/` liefert dieselbe Antwort wie in Schritt 5.

### 7. HTTPS mit Let's Encrypt

```bash
sudo apt install -y certbot python3-certbot-apache
sudo certbot --apache -d api.upmiigo.de
```

Wenn certbot fragt, ob HTTP auf HTTPS umgeleitet werden soll: ja. Certbot legt `upmiigo-api-le-ssl.conf` an und
erneuert das Zertifikat automatisch.

**Prüfpunkt:** In beiden Dateien (HTTP und HTTPS) stehen `CustomLog /dev/null common` und `ErrorLogFormat`:

```bash
sudo grep -n "CustomLog\|ErrorLogFormat" /etc/apache2/sites-available/upmiigo-api*.conf
sudo certbot renew --dry-run
```

Die erste Zeile zeigt je zwei Treffer pro Datei, die zweite endet mit `succeeded`.

### 8. Gesamttest

```bash
curl -s https://api.upmiigo.de/
curl -s "https://api.upmiigo.de/v1/points?battery=36.8kWh"     # {"points":[…],"count":n}
curl -s https://api.upmiigo.de/v1/adapters                      # {"adapters":[…]}
curl -sI https://api.upmiigo.de/datenschutz.html | head -n 1    # HTTP/1.1 200 OK
```

Im Browser: `https://api.upmiigo.de/datenschutz.html` und `https://api.upmiigo.de/datenschutz-en.html`.

**Prüfpunkt Datenschutz:** Nach den Aufrufen oben darf Apache keine IP-Adressen protokolliert haben:

```bash
sudo grep -c '^api.upmiigo.de' /var/log/apache2/other_vhosts_access.log    # muss 0 sein
```

Steht dort eine Zahl größer 0, fehlt `CustomLog /dev/null common` in einem der beiden VirtualHosts. Zeile ergänzen,
`sudo systemctl reload apache2`, dann die alten Zeilen löschen:
`sudo sed -i '/^api\.upmiigo\.de/d' /var/log/apache2/other_vhosts_access.log`.

Zum Schluss in der App den Vergleich einschalten. Sobald die App eine eigene SOH-Schätzung mit km-Stand hat, zeigt
`sudo mysql upmiigo -e "SELECT COUNT(*) FROM soh_reports"` mindestens 1.

## Aktualisieren (neue Version)

Immer dieselbe Reihenfolge: hochladen, sichern, Dateien kopieren, Datenbank nachrüsten, Dienst neu starten, testen.

**1. Hochladen** (PC, PowerShell, im Ordner `MiiBmsReader`):

```powershell
ssh <benutzer>@api.upmiigo.de "rm -rf /tmp/upmiigo-api"
scp -r server <benutzer>@api.upmiigo.de:/tmp/upmiigo-api
```

**2. Sichern und kopieren** (Server):

```bash
(umask 077; sudo mysqldump upmiigo > ~/upmiigo-backup-$(date +%F).sql)   # nur für dich lesbar
sudo rsync -a --delete --exclude node_modules --exclude test /tmp/upmiigo-api/ /opt/upmiigo-api/
cd /opt/upmiigo-api && sudo npm ci --omit=dev
sudo chown -R root:upmiigo /opt/upmiigo-api
sudo chmod -R u=rwX,g=rX,o= /opt/upmiigo-api
```

Die Datenschutzseiten (`public/datenschutz*.html`) kommen dabei automatisch mit, der Dienst liefert sie aus.

**3. Datenbank nachrüsten.** Jede Datei in `migrations/` läuft nur einmal, in der Reihenfolge ihrer Nummer. Welche
schon gelaufen sind, siehst du an den Spalten:

```bash
sudo mysql upmiigo -e "SHOW COLUMNS FROM soh_reports"
```

| Datei | Fügt hinzu | Nötig, wenn diese Spalte fehlt |
|---|---|---|
| `001_adapter.sql` | Adaptermodell | `adapter` |
| `002_vehicle_year.sql` | Fahrzeugjahr (November 2026) | `vehicle_year` |
| `003_upload_stats.sql` | Tagesstatistik ohne Kennung (November 2026) | Tabelle `upload_stats` (`SHOW TABLES`) |

```bash
sudo mysql upmiigo < /opt/upmiigo-api/migrations/002_vehicle_year.sql
sudo mysql upmiigo < /opt/upmiigo-api/migrations/003_upload_stats.sql
```

Meldet MySQL `Duplicate column name`, ist die Spalte schon da, das ist in Ordnung. `003` kann gefahrlos mehrfach laufen.

**4. Neu starten und testen:**

```bash
sudo systemctl restart upmiigo-api
systemctl is-active upmiigo-api                                  # active
curl -s "https://api.upmiigo.de/v1/points?battery=36.8kWh" | head -c 200
```

Erst die Datenbank nachrüsten, dann neu starten. Sonst schlagen Uploads fehl, bis die Spalte da ist.

**Zurück zur alten Version**, falls etwas schiefgeht: alte Dateien erneut hochladen und Schritt 2 und 4 wiederholen.
Die Datenbank musst du dafür nicht zurücksetzen, zusätzliche Spalten stören die alte Version nicht.
Die Sicherung aus Schritt 2 brauchst du nur, wenn Daten verloren gegangen sind: `sudo mysql upmiigo < ~/upmiigo-backup-DATUM.sql`.
Alte Sicherungen nach ein paar Tagen löschen, sie enthalten dieselben Daten wie die Datenbank.

## Fehlersuche

| Anzeichen | Ursache und Lösung |
|---|---|
| `502 Proxy Error` im Browser | Dienst läuft nicht: `sudo journalctl -u upmiigo-api -n 30`, dann `sudo systemctl restart upmiigo-api` |
| Im Journal `Access denied for user 'upmiigo'` | Passwort in `/etc/upmiigo-api.env` passt nicht zu Schritt 3. Neu setzen: `sudo mysql -e "ALTER USER 'upmiigo'@'localhost' IDENTIFIED BY '…'"` |
| Im Journal `Unknown column 'vehicle_year'` | Migration fehlt: `002_vehicle_year.sql` ausführen, Dienst neu starten |
| Im Journal `Cannot find package 'mysql2'` | `cd /opt/upmiigo-api && sudo npm ci --omit=dev` |
| `429` in der App | Zugriffsgrenze erreicht, löst sich nach spätestens einer Stunde |
| Zertifikat abgelaufen | `sudo certbot renew`, dann `sudo systemctl reload apache2` |

Fehler des Dienstes stehen in `journalctl -u upmiigo-api`. Das Journal enthält keine Anfrage- oder Client-Daten.

## Infoseite upmiigo.de

Die statische Webseite für `upmiigo.de` (Startseite, Impressum, Datenschutz der Webseite) hat eine eigene Anleitung:
`website/README.md`. Sie läuft auf demselben Server und verlinkt den Datenschutzhinweis von `api.upmiigo.de`.

## Tests (ohne MySQL)

```bash
cd server
npm install
npm test          # Node 22 oder neuer (nutzt das eingebaute SQLite)
```
