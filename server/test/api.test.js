// Tests ohne MySQL:  npm test   (Node 22 oder neuer, wegen node:sqlite)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import crypto from 'node:crypto';
import { SohApi, ApiError, DEFAULT_LIMITS, jitterKm } from '../src/api.js';
import { createHandler, clientIp } from '../src/server.js';
import { createSqlite } from './sqlite-db.js';

const JITTER_SAMPLE = 41215; // auch in tests/CoreTests/Program.cs geprüft
const now = () => new Date(Date.UTC(2026, 10, 21, 12, 0, 0));
const id = 'a'.repeat(32), secret = 'b'.repeat(64);
const base = { soh: 90, km: 1000, battery: '36.8kWh' };

async function status(promise) {
  try { await promise; return 200; } catch (e) { if (e instanceof ApiError) return e.status; throw e; }
}

test('Anlegen, Runden, Aktualisieren, Rechte', async () => {
  const db = createSqlite();
  const api = new SohApi(db, '203.0.113.7', { now });

  const r = await api.report({ id, secret, soh: 93.27, soh_err: 2.1, bms_soh: 95, km: 41499, battery: '36.8kWh' });
  assert.equal(r.created, true);
  const row = db.raw.prepare('SELECT * FROM soh_reports').get();
  assert.equal(row.soh, 93.5, 'SOH auf 0,5 gerundet');
  assert.equal(row.km, 41000, 'km auf 1000 gerundet');
  assert.equal(row.month, '2026-11', 'Monat vom Server');
  assert.equal(row.secret_hash, crypto.createHash('sha256').update(secret).digest('hex'), 'Geheimnis nur als Hash');
  assert.ok(!JSON.stringify(db.raw.prepare('SELECT * FROM rate_limits').all()).includes('203.0.113.7'), 'keine IP gespeichert');

  const u = await api.report({ id, secret, soh: 92, km: 42000, battery: '36.8kWh' });
  assert.equal(u.created, false);
  assert.equal(db.raw.prepare('SELECT soh FROM soh_reports').get().soh, 92);

  assert.equal(await status(api.report({ ...base, id, secret: 'c'.repeat(64) })), 403, 'fremdes Geheimnis');
  const other = 'd'.repeat(32);
  assert.equal(await status(api.report({ ...base, id: other, secret, soh: 30 })), 422, 'SOH 30');
  assert.equal(await status(api.report({ ...base, id: other, secret, km: 900000 })), 422, 'km 900000');
  assert.equal(await status(api.report({ ...base, id: other, secret, soh: '90' })), 422, 'SOH als Text');
  assert.equal(await status(api.report({ ...base, id: other, secret, battery: 'x' })), 422, 'falsche Akku-Variante');
  assert.equal(await status(api.report({ ...base, id: 'abc', secret })), 400, 'ungültige Kennung');
});

test('Adapter: nur feste Liste, Auswertung', async () => {
  const db = createSqlite();
  const api = new SohApi(db, '203.0.113.8', { now });
  await api.report({ ...base, id: 'f'.repeat(32), secret, adapter: 'obdlink-lx', adapter_conn: 'classic' });
  await api.report({ ...base, id: '9'.repeat(32), secret, adapter: 'Annas Auto', adapter_conn: 'ble' });
  const a = db.raw.prepare('SELECT adapter, adapter_conn FROM soh_reports WHERE id = ?').get('9'.repeat(32));
  assert.deepEqual({ ...a }, { adapter: null, adapter_conn: null }, 'freier Name verworfen');
  assert.deepEqual((await api.adapters()).adapters, [{ adapter: 'obdlink-lx', conn: 'classic', vehicles: 1 }]);
});

test('Fahrzeugjahr: freiwillig, nur plausible ganze Jahre', async () => {
  const db = createSqlite();
  const api = new SohApi(db, '203.0.113.12', { now });
  await api.report({ ...base, id, secret, year: 2021 });
  assert.equal(db.raw.prepare('SELECT vehicle_year FROM soh_reports').get().vehicle_year, 2021);
  await api.report({ ...base, id, secret });
  assert.equal(db.raw.prepare('SELECT vehicle_year FROM soh_reports').get().vehicle_year, null, 'ohne Jahr: leer');
  assert.equal(await status(api.report({ ...base, id, secret, year: 2027 })), 200, 'Modelljahr = laufendes + 1');
  for (const bad of [2018, 2028, 2021.5, '2021', 0])
    assert.equal(await status(api.report({ ...base, id: 'c'.repeat(32), secret, year: bad })), 422, `Jahr ${bad}`);
  assert.deepEqual((await api.points('36.8kWh')).points.map((p) => p[2]), [2027]);
});

test('Punkte ohne Kennung', async () => {
  const db = createSqlite();
  const api = new SohApi(db, '203.0.113.9', { now });
  await api.report({ id, secret, soh: 92, km: 42000, battery: '36.8kWh' });
  const p = await api.points('36.8kWh');
  assert.deepEqual(p, { points: [[jitterKm(id, 42000), 92, null]], count: 1 });
  const j = jitterKm(id, 42000);
  assert.ok(j >= 41500 && j < 42500, 'Versatz bleibt im 1.000-km-Bereich');
  assert.equal(jitterKm(id, 42000), j, 'Versatz ist fest');
  assert.equal(jitterKm('0'.repeat(32), 0) >= 0, true, 'nie negativ');
  // Gleiche Rechnung wie die App (CoreTests: „Versatz wie Server“)
  assert.equal(jitterKm('0123456789abcdef0123456789abcdef', 41000), JITTER_SAMPLE);
  assert.equal(await status(api.points('x')), 400);
});

test('Zugriffsgrenzen', async () => {
  const db = createSqlite();
  const api = new SohApi(db, '203.0.113.10', { now });
  const codes = [];
  for (let i = 0; i < 7; i++)
    codes.push(await status(api.report({ ...base, id: (100 + i).toString(16).padStart(32, '0'), secret })));
  assert.ok(codes.includes(429), 'neue Kennungen je Anschluss begrenzt');

  const api2 = new SohApi(db, '198.51.100.1', { now });
  await api2.report({ ...base, id, secret }).catch(() => {});
  const upd = [];
  for (let i = 0; i < DEFAULT_LIMITS.updatesPerIdPerHour + 2; i++) upd.push(await status(api2.report({ ...base, id, secret })));
  assert.ok(upd.includes(429), 'Updates je Kennung begrenzt');
});

test('Löschen und Aufbewahrung', async () => {
  const db = createSqlite();
  const api = new SohApi(db, '203.0.113.11', { now });
  await api.report({ ...base, id, secret });
  assert.equal(await status(api.delete({ id, secret: 'c'.repeat(64) })), 403);
  assert.equal(await status(api.delete({ id, secret })), 200);
  assert.equal(db.raw.prepare('SELECT COUNT(*) AS n FROM soh_reports').get().n, 0);
  assert.equal(await status(api.delete({ id, secret })), 404);

  db.raw.prepare("INSERT INTO soh_reports VALUES (?, 'x', 90, NULL, NULL, 5000, '36.8kWh', '2024-10', NULL, NULL, NULL)").run('e'.repeat(32));
  db.raw.prepare("INSERT INTO soh_reports VALUES (?, 'x', 90, NULL, NULL, 5000, '36.8kWh', '2024-11', NULL, NULL, NULL)").run('1'.repeat(32));
  await api.maybeCleanup(true);
  const months = db.raw.prepare('SELECT month FROM soh_reports').all().map((r) => r.month);
  assert.deepEqual(months, ['2024-11'], 'älter als 24 Monate gelöscht');
});

test('Client-IP: X-Forwarded-For nur von Apache auf localhost', () => {
  const req = (peer, fwd) => ({ socket: { remoteAddress: peer }, headers: fwd ? { 'x-forwarded-for': fwd } : {} });
  assert.equal(clientIp(req('127.0.0.1', '1.2.3.4, 203.0.113.5')), '203.0.113.5');
  assert.equal(clientIp(req('198.51.100.7', '1.2.3.4')), '198.51.100.7', 'fremder Absender darf nichts vortäuschen');
  assert.equal(clientIp(req('::1')), '::1');
});

test('HTTP: Ende-zu-Ende', async () => {
  const db = createSqlite();
  const server = http.createServer(createHandler(db, { now }));
  await new Promise((r) => server.listen(0, '127.0.0.1', r));
  const url = `http://127.0.0.1:${server.address().port}`;
  try {
    let res = await fetch(url + '/v1/report', { method: 'POST', body: JSON.stringify({ ...base, id, secret, adapter: 'veepeak', adapter_conn: 'ble', year: 2021 }) });
    assert.equal(res.status, 200);
    assert.deepEqual(await res.json(), { ok: true, created: true });
    res = await fetch(url + '/v1/points?battery=36.8kWh');
    assert.deepEqual(await res.json(), { points: [[jitterKm(id, 1000), 90, 2021]], count: 1 });
    res = await fetch(url + '/v1/adapters');
    assert.deepEqual(await res.json(), { adapters: [{ adapter: 'veepeak', conn: 'ble', vehicles: 1 }] });
    res = await fetch(url + '/v1/report', { method: 'POST', body: 'kaputt' });
    assert.equal(res.status, 400);
    res = await fetch(url + '/v1/report', { method: 'POST', body: 'x'.repeat(5000) });
    assert.equal(res.status, 413);
    res = await fetch(url + '/nix');
    assert.equal(res.status, 404);
    res = await fetch(url + '/datenschutz.html');
    assert.equal(res.status, 200);
    assert.match(await res.text(), /Datenschutzhinweis/);
    res = await fetch(url + '/datenschutz-en.html', { method: 'HEAD' });   // Link-Checker, curl -I
    assert.equal(res.status, 200);
    assert.equal(await res.text(), '');
    res = await fetch(url + '/v1/delete', { method: 'POST', body: JSON.stringify({ id, secret }) });
    assert.deepEqual(await res.json(), { ok: true });
  } finally {
    server.close();
  }
});

test('Tagesstatistik: nur Anzahl je Tag, ohne Kennung; Upload klappt auch ohne Tabelle', async () => {
  const db = createSqlite();
  const api = new SohApi(db, '203.0.113.9', { now });
  await api.report({ ...base, id, secret });                    // neu
  await api.report({ ...base, id, secret, soh: 89 });           // aktualisiert
  await api.report({ ...base, id: 'e'.repeat(32), secret });    // neu
  await api.delete({ id, secret });                             // gelöscht
  const rows = db.raw.prepare('SELECT * FROM upload_stats').all();
  assert.deepEqual(rows.map((r) => ({ ...r })), [{ day: '2026-11-21', created: 2, updated: 1, deleted: 1 }]);
  assert.ok(!JSON.stringify(rows).includes('aaaa') && !JSON.stringify(rows).includes('eeee'), 'keine Kennung');

  const old = createSqlite();
  old.raw.exec('DROP TABLE upload_stats');                       // Migration 003 fehlt
  const err = console.error; console.error = () => {};
  try {
    const r = await new SohApi(old, '203.0.113.9', { now }).report({ ...base, id, secret });
    assert.equal(r.created, true);
  } finally { console.error = err; }
});
