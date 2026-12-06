// UpMiiGo – anonymer SOH-Vergleich. Logik ohne HTTP-Bezug (testbar mit test/api.test.js).
// Gleiche Grenzen wie in der App: src/MiiBmsReader/Core/SohShare.cs
import crypto from 'node:crypto';

export const SOH_MIN = 50;
export const SOH_MAX = 110;
export const KM_MAX = 500000;
export const BATTERIES = ['36.8kWh'];
// Gleiche Liste wie AdapterModels.Keys in der App (Core/SohShare.cs)
export const ADAPTERS = ['obdlink-lx', 'obdlink-mx', 'obdlink-cx', 'obdlink-other', 'veepeak',
  'vgate-icar', 'vgate-vlinker', 'elm327-generic', 'other'];
export const ADAPTER_CONNS = ['classic', 'ble'];
// Fahrzeugjahr (Erstzulassung oder Modelljahr aus der FIN, nur das Jahr). Mii electric / e-up! mit 36,8 kWh ab 2019.
export const YEAR_MIN = 2019;
/** Höchstes plausibles Jahr: das laufende plus eins (Modelljahre beginnen im Vorjahr). */
export const yearMax = (now) => now.getUTCFullYear() + 1;

export const DEFAULT_LIMITS = {
  writesPerHour: 30,          // Hochladen/Löschen je Anschluss und Stunde
  readsPerHour: 120,          // Vergleichsdaten abrufen je Anschluss und Stunde
  newIdsPerDay: 5,            // neue Fahrzeuge je Anschluss und Tag
  newIdsPerHourGlobal: 300,   // neue Fahrzeuge insgesamt je Stunde
  updatesPerIdPerHour: 6,
  retentionMonths: 24,        // Datensätze ohne Aktualisierung so lange behalten
};

export class ApiError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
const sha256 = (s) => crypto.createHash('sha256').update(s).digest('hex');

/** Gleichzeitig sichere Zeichenkettenprüfung (Hash gegen Hash). */
function safeEqual(a, b) {
  const x = Buffer.from(String(a)), y = Buffer.from(String(b));
  return x.length === y.length && crypto.timingSafeEqual(x, y);
}

/**
 * Fester Versatz je Fahrzeug für die Grafik (−500 … +499 km), damit die auf 1.000 km gerundeten Werte
 * keine senkrechten Streifen bilden. Aus der Kennung abgeleitet: bei jedem Abruf gleich, nicht herausmittelbar.
 * Gleiche Rechnung wie in der App (Core/SohShare.cs, JitterKm), damit der eigene Punkt passt.
 */
export function jitterKm(id, roundedKm) {
  const v = parseInt(sha256(id).slice(0, 8), 16);
  return Math.max(0, roundedKm + (v % 1000) - 500);
}

/** JJJJ-MM in UTC. */
function monthOf(date) {
  return date.toISOString().slice(0, 7);
}

/**
 * db: { query(sql, params) → Promise<{rows, affected}>, transaction(fn(tx) → Promise) → Promise }
 * clientIp: wird nie gespeichert, nur als gekürzter HMAC mit Tagessalz für Zugriffsgrenzen genutzt.
 */
export class SohApi {
  constructor(db, clientIp, { limits = DEFAULT_LIMITS, now = () => new Date() } = {}) {
    this.db = db;
    this.clientIp = String(clientIp ?? '');
    this.limits = { ...DEFAULT_LIMITS, ...limits };
    this.now = now;
  }

  get unix() { return Math.floor(this.now().getTime() / 1000); }
  get month() { return monthOf(this.now()); }

  oldestMonth() {
    const d = this.now();
    const back = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() - this.limits.retentionMonths, 1));
    return monthOf(back);
  }

  // ------------------------------------------------------------ Endpunkte

  /** POST /v1/report – anlegen oder aktualisieren. */
  async report(input) {
    await this.limit(this.db, 'w', await this.ipKey(), 3600, this.limits.writesPerHour);
    const [id, secret] = credentials(input);
    const data = validate(input, this.now());
    const hash = sha256(secret);
    const month = this.month;

    const created = await this.db.transaction(async (tx) => {
      const { rows } = await tx.query('SELECT secret_hash FROM soh_reports WHERE id = ?', [id]);
      if (rows.length > 0) {
        if (!safeEqual(rows[0].secret_hash, hash)) throw new ApiError(403, 'Kennung gehört zu einem anderen Gerät.');
        await this.limit(tx, 'u', id, 3600, this.limits.updatesPerIdPerHour);
        await tx.query(
          'UPDATE soh_reports SET soh = ?, soh_err = ?, bms_soh = ?, km = ?, battery = ?, adapter = ?, adapter_conn = ?, vehicle_year = ?, month = ? WHERE id = ?',
          [data.soh, data.soh_err, data.bms_soh, data.km, data.battery, data.adapter, data.adapter_conn, data.year, month, id]);
        return false;
      }
      await this.limit(tx, 'n', await this.ipKey(), 86400, this.limits.newIdsPerDay);
      await this.limit(tx, 'g', 'global', 3600, this.limits.newIdsPerHourGlobal);
      await tx.query(
        'INSERT INTO soh_reports (id, secret_hash, soh, soh_err, bms_soh, km, battery, adapter, adapter_conn, vehicle_year, month) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)',
        [id, hash, data.soh, data.soh_err, data.bms_soh, data.km, data.battery, data.adapter, data.adapter_conn, data.year, month]);
      return true;
    });
    await this.countDay(created ? 'created' : 'updated');
    await this.maybeCleanup();
    return { ok: true, created };
  }

  /** POST /v1/delete – eigenen Datensatz löschen. */
  async delete(input) {
    await this.limit(this.db, 'w', await this.ipKey(), 3600, this.limits.writesPerHour);
    const [id, secret] = credentials(input);
    const { rows } = await this.db.query('SELECT secret_hash FROM soh_reports WHERE id = ?', [id]);
    if (rows.length === 0) throw new ApiError(404, 'Kein Datensatz vorhanden.');
    if (!safeEqual(rows[0].secret_hash, sha256(secret))) throw new ApiError(403, 'Kennung gehört zu einem anderen Gerät.');
    await this.db.query('DELETE FROM soh_reports WHERE id = ?', [id]);
    await this.db.query('DELETE FROM rate_limits WHERE bucket = ?', ['u:' + id]); // Zähler gleich mit entfernen
    await this.countDay('deleted');
    return { ok: true };
  }

  /** GET /v1/points?battery=… – alle Punkte [km, soh, jahr|null] ohne Kennung; km mit festem Versatz je Fahrzeug (jitterKm). */
  async points(battery) {
    await this.limit(this.db, 'r', await this.ipKey(), 3600, this.limits.readsPerHour);
    if (!BATTERIES.includes(battery)) throw new ApiError(400, 'Unbekannte Akku-Variante.');
    const { rows } = await this.db.query(
      'SELECT id, km, soh, vehicle_year FROM soh_reports WHERE battery = ? AND month >= ? ORDER BY km LIMIT 20000',
      [battery, this.oldestMonth()]);
    // Kennung bleibt auf dem Server; nach außen geht nur der km-Wert mit festem Versatz
    const points = rows.map((r) => [jitterKm(r.id, Number(r.km)), Number(r.soh),
      r.vehicle_year == null ? null : Number(r.vehicle_year)]);
    return { points, count: points.length };
  }

  /**
   * GET /v1/adapters – welche Adaptermodelle bei Teilnehmenden funktionieren.
   * Ein Eintrag zählt nur, wenn die App damit eine SOH-Schätzung berechnen konnte (sonst gäbe es keinen Upload).
   */
  async adapters() {
    await this.limit(this.db, 'r', await this.ipKey(), 3600, this.limits.readsPerHour);
    const { rows } = await this.db.query(
      'SELECT adapter, adapter_conn, COUNT(*) AS n FROM soh_reports WHERE adapter IS NOT NULL AND month >= ? ' +
      'GROUP BY adapter, adapter_conn ORDER BY n DESC, adapter',
      [this.oldestMonth()]);
    return { adapters: rows.map((r) => ({ adapter: r.adapter, conn: r.adapter_conn, vehicles: Number(r.n) })) };
  }

  // ------------------------------------------------------------ Missbrauchsschutz ohne IP-Speicherung

  /** Gekürzter HMAC aus IP und Tagessalz. Die IP selbst wird nirgends gespeichert. */
  async ipKey() {
    const day = this.now().toISOString().slice(0, 10);
    let { rows } = await this.db.query('SELECT salt FROM daily_salts WHERE day = ?', [day]);
    let salt = rows[0]?.salt;
    if (!salt) {
      salt = crypto.randomBytes(32).toString('hex');
      try {
        await this.db.query('INSERT INTO daily_salts (day, salt) VALUES (?, ?)', [day, salt]);
      } catch {
        ({ rows } = await this.db.query('SELECT salt FROM daily_salts WHERE day = ?', [day])); // gleichzeitig angelegt
        salt = rows[0].salt;
      }
    }
    return crypto.createHmac('sha256', salt).update(this.clientIp).digest('hex').slice(0, 32);
  }

  async limit(db, kind, key, windowSec, max) {
    const bucket = `${kind}:${key}`;
    const start = Math.floor(this.unix / windowSec) * windowSec;
    const upd = 'UPDATE rate_limits SET hits = hits + 1 WHERE bucket = ? AND window_start = ?';
    const r = await db.query(upd, [bucket, start]);
    if (r.affected === 0) {
      try {
        await db.query('INSERT INTO rate_limits (bucket, window_start, hits) VALUES (?, ?, 1)', [bucket, start]);
      } catch {
        await db.query(upd, [bucket, start]);
      }
    }
    const { rows } = await db.query('SELECT hits FROM rate_limits WHERE bucket = ? AND window_start = ?', [bucket, start]);
    if (Number(rows[0]?.hits ?? 0) > max) throw new ApiError(429, 'Zu viele Anfragen. Bitte später erneut versuchen.');
  }

  /**
   * Tagesstatistik für das Betreiber-Dashboard: nur Anzahl je Tag (UTC), ohne Kennung oder sonstigen Bezug.
   * Ein Fehler hier (z. B. Tabelle fehlt, Migration 003 nicht gelaufen) darf keinen Upload scheitern lassen.
   */
  async countDay(kind) {
    if (!['created', 'updated', 'deleted'].includes(kind)) return;
    const day = this.now().toISOString().slice(0, 10);
    const upd = `UPDATE upload_stats SET ${kind} = ${kind} + 1 WHERE day = ?`;
    try {
      const r = await this.db.query(upd, [day]);
      if (r.affected === 0) {
        try {
          await this.db.query(`INSERT INTO upload_stats (day, ${kind}) VALUES (?, 1)`, [day]);
        } catch {
          await this.db.query(upd, [day]); // gleichzeitig angelegt
        }
      }
    } catch (e) {
      if (!this.constructor.statsWarned) {
        this.constructor.statsWarned = true;
        console.error(`upmiigo: Tagesstatistik nicht verfügbar (${e?.message}). Migration 003 ausführen.`);
      }
    }
  }

  /** Aufräumen: alte Zähler, Salze und verwaiste Datensätze. Läuft bei etwa jeder 50. Anfrage. */
  async maybeCleanup(force = false) {
    if (!force && crypto.randomInt(50) !== 0) return;
    await this.db.query('DELETE FROM rate_limits WHERE window_start < ?', [this.unix - 86400]);
    await this.db.query('DELETE FROM daily_salts WHERE day < ?', [this.now().toISOString().slice(0, 10)]);
    await this.db.query('DELETE FROM soh_reports WHERE month < ?', [this.oldestMonth()]);
    await this.db.query('DELETE FROM upload_stats WHERE day < ?', [this.oldestMonth()]).catch(() => {});
  }
}

// ------------------------------------------------------------ Prüfungen

function credentials(input) {
  const { id, secret } = input ?? {};
  if (typeof id !== 'string' || !/^[0-9a-f]{32}$/.test(id)) throw new ApiError(400, 'Ungültige Kennung.');
  if (typeof secret !== 'string' || !/^[0-9a-f]{64}$/.test(secret)) throw new ApiError(400, 'Ungültiges Geheimnis.');
  return [id, secret];
}

/** Plausibilität. Nur bekannte Felder werden übernommen, alles andere ignoriert. */
export function validate(input, now = new Date()) {
  const { soh, km, battery } = input ?? {};
  if (!isNum(soh) || soh < SOH_MIN || soh > SOH_MAX) throw new ApiError(422, 'SOH unplausibel.');
  if (!isNum(km) || km < 0 || km > KM_MAX) throw new ApiError(422, 'km-Stand unplausibel.');
  if (typeof battery !== 'string' || !BATTERIES.includes(battery)) throw new ApiError(422, 'Unbekannte Akku-Variante.');

  const err = input.soh_err ?? null;
  if (err !== null && (!isNum(err) || err < 0 || err > 30)) throw new ApiError(422, 'Fehlerbereich unplausibel.');
  const bms = input.bms_soh ?? null;
  if (bms !== null && (!isNum(bms) || bms < SOH_MIN || bms > SOH_MAX)) throw new ApiError(422, 'BMS-SOH unplausibel.');

  // Adapter: nur Werte aus der festen Liste, alles andere wird verworfen (nie freier Text)
  let adapter = input.adapter ?? null;
  let conn = input.adapter_conn ?? null;
  if (typeof adapter !== 'string' || !ADAPTERS.includes(adapter)) adapter = null;
  if (typeof conn !== 'string' || !ADAPTER_CONNS.includes(conn)) conn = null;

  // Fahrzeugjahr: freiwillig, nur ganze Jahre in einem plausiblen Bereich
  const year = input.year ?? null;
  if (year !== null && (!Number.isInteger(year) || year < YEAR_MIN || year > yearMax(now)))
    throw new ApiError(422, 'Fahrzeugjahr unplausibel.');

  return {
    soh: Math.round(soh * 2) / 2,                    // auf 0,5 runden, auch wenn die App genauer schickt
    soh_err: err === null ? null : Math.round(err * 10) / 10,
    bms_soh: bms === null ? null : Math.round(bms),
    km: Math.round(km / 1000) * 1000,                // auf 1000 km runden
    battery,
    adapter,
    adapter_conn: adapter === null ? null : conn,
    year,
  };
}
