-- Testeinträge aus der Debug-Version der App kennzeichnen (erscheinen nicht im Vergleich).
-- Ausführen:  sudo mysql upmiigo < /opt/upmiigo-api/migrations/003_test_flag.sql
-- Meldet MySQL „Duplicate column name“, ist die Spalte schon da.
ALTER TABLE soh_reports ADD COLUMN is_test TINYINT(1) NOT NULL DEFAULT 0 AFTER vehicle_year;
