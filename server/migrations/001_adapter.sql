-- Nur für Datenbanken, die vor den Adapterspalten angelegt wurden.
-- Meldet MySQL „Duplicate column name“, ist die Spalte schon da: dann einfach weiter mit der nächsten Datei.
ALTER TABLE soh_reports ADD COLUMN adapter VARCHAR(16) NULL, ADD COLUMN adapter_conn VARCHAR(8) NULL;
