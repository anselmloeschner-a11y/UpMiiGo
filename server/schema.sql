-- UpMiiGo: anonymer SOH-Vergleich
-- Einmalig ausführen:  mysql -u root -p upmiigo < schema.sql
-- Zeichensatz egal (nur ASCII-Werte), InnoDB wegen Transaktionen.

CREATE TABLE IF NOT EXISTS soh_reports (
  id           CHAR(32)      NOT NULL,          -- zufällige Kennung aus der App (16 Byte hex)
  secret_hash  CHAR(64)      NOT NULL,          -- SHA-256 des Geheimnisses (das Geheimnis selbst kennt nur das Handy)
  soh          DECIMAL(4,1)  NOT NULL,          -- geschätzter SOH in %, auf 0,5 gerundet
  soh_err      DECIMAL(3,1)  NULL,              -- Fehlerbereich ± %p
  bms_soh      TINYINT UNSIGNED NULL,           -- SOH laut BMS (ganze %)
  km           INT UNSIGNED  NOT NULL,          -- km-Stand, auf 1000 gerundet
  battery      VARCHAR(16)   NOT NULL,          -- Akku-Variante, z. B. 36.8kWh
  month        CHAR(7)       NOT NULL,          -- Monat der letzten Aktualisierung (JJJJ-MM), vom Server gesetzt
  adapter      VARCHAR(16)   NULL,              -- Adaptermodell aus fester Liste (src/api.js, ADAPTERS), nie der Bluetooth-Name
  adapter_conn VARCHAR(8)    NULL,              -- classic / ble
  vehicle_year SMALLINT UNSIGNED NULL,          -- Erstzulassung oder Modelljahr (nur das Jahr), freiwillig
  PRIMARY KEY (id),
  KEY idx_battery_month (battery, month)
) ENGINE=InnoDB DEFAULT CHARSET=ascii;

-- Missbrauchsschutz ohne IP-Speicherung: Schlüssel = gekürzter HMAC aus IP und Tagessalz.
-- Einträge werden nach spätestens 24 Stunden gelöscht.
CREATE TABLE IF NOT EXISTS rate_limits (
  bucket       CHAR(40)      NOT NULL,          -- z. B. "w:" + Hash oder "id:" + Kennung
  window_start INT UNSIGNED  NOT NULL,          -- Unix-Zeit, Beginn des Zeitfensters
  hits         INT UNSIGNED  NOT NULL DEFAULT 0,
  PRIMARY KEY (bucket, window_start)
) ENGINE=InnoDB DEFAULT CHARSET=ascii;

-- Tagessalz für den IP-Hash. Alte Salze werden gelöscht, danach ist kein Rückschluss mehr möglich.
CREATE TABLE IF NOT EXISTS daily_salts (
  day          CHAR(10)      NOT NULL,          -- JJJJ-MM-TT (UTC)
  salt         CHAR(64)      NOT NULL,
  PRIMARY KEY (day)
) ENGINE=InnoDB DEFAULT CHARSET=ascii;

-- Tagesstatistik für das Betreiber-Dashboard: nur Anzahl je Tag (UTC), ohne Kennung. Löschung nach 24 Monaten.
CREATE TABLE IF NOT EXISTS upload_stats (
  day          CHAR(10)      NOT NULL,          -- JJJJ-MM-TT (UTC)
  created      INT UNSIGNED  NOT NULL DEFAULT 0,
  updated      INT UNSIGNED  NOT NULL DEFAULT 0,
  deleted      INT UNSIGNED  NOT NULL DEFAULT 0,
  PRIMARY KEY (day)
) ENGINE=InnoDB DEFAULT CHARSET=ascii;

-- Bestehende Datenbank nachrüsten: die Dateien in migrations/ in der Reihenfolge ihrer Nummer ausführen
-- (siehe README, „Aktualisieren“). Eine neue Datenbank braucht das nicht, diese Datei enthält schon alles.
