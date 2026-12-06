-- Fahrzeugjahr (Erstzulassung oder Modelljahr aus der FIN, nur das Jahr), freiwillig.
-- Ausführen:  sudo mysql upmiigo < /opt/upmiigo-api/migrations/002_vehicle_year.sql
-- Meldet MySQL „Duplicate column name“, ist die Spalte schon da.
ALTER TABLE soh_reports ADD COLUMN vehicle_year SMALLINT UNSIGNED NULL AFTER adapter_conn;
