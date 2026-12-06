-- Tagesstatistik für das Betreiber-Dashboard: nur Anzahl neuer, aktualisierter und gelöschter Einträge je Tag (UTC).
-- Keine Kennung, kein Bezug zu einzelnen Einträgen. Wird wie die Einträge nach 24 Monaten gelöscht.
-- Ausführen:  sudo mysql upmiigo < /opt/upmiigo-api/migrations/003_upload_stats.sql
CREATE TABLE IF NOT EXISTS upload_stats (
  day          CHAR(10)      NOT NULL,          -- JJJJ-MM-TT (UTC)
  created      INT UNSIGNED  NOT NULL DEFAULT 0,
  updated      INT UNSIGNED  NOT NULL DEFAULT 0,
  deleted      INT UNSIGNED  NOT NULL DEFAULT 0,
  PRIMARY KEY (day)
) ENGINE=InnoDB DEFAULT CHARSET=ascii;
