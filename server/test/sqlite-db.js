// Test-Datenbank: SQLite im Speicher (node:sqlite, ab Node 22) mit derselben Schnittstelle wie src/db.js.
import { DatabaseSync } from 'node:sqlite';

export function createSqlite() {
  const db = new DatabaseSync(':memory:');
  db.exec(`
    CREATE TABLE soh_reports (id TEXT PRIMARY KEY, secret_hash TEXT NOT NULL, soh REAL NOT NULL, soh_err REAL,
      bms_soh INTEGER, km INTEGER NOT NULL, battery TEXT NOT NULL, month TEXT NOT NULL, adapter TEXT, adapter_conn TEXT, vehicle_year INTEGER);
    CREATE TABLE rate_limits (bucket TEXT, window_start INTEGER, hits INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (bucket, window_start));
    CREATE TABLE daily_salts (day TEXT PRIMARY KEY, salt TEXT NOT NULL);
    CREATE TABLE upload_stats (day TEXT PRIMARY KEY, created INTEGER NOT NULL DEFAULT 0, updated INTEGER NOT NULL DEFAULT 0, deleted INTEGER NOT NULL DEFAULT 0);`);
  const q = {
    async query(sql, params = []) {
      const st = db.prepare(sql);
      if (/^\s*SELECT/i.test(sql)) {
        const rows = st.all(...params);
        return { rows, affected: rows.length };
      }
      return { rows: [], affected: Number(st.run(...params).changes) };
    },
  };
  return {
    ...q,
    raw: db,
    async transaction(fn) {
      db.exec('BEGIN');
      try { const r = await fn(q); db.exec('COMMIT'); return r; }
      catch (e) { db.exec('ROLLBACK'); throw e; }
    },
  };
}
