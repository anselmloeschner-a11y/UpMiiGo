// UpMiiGo – anonymer SOH-Vergleich. HTTP-Dienst hinter Apache (Reverse Proxy).
//   POST /v1/report    {id, secret, soh, soh_err?, bms_soh?, km, battery, adapter?, adapter_conn?}
//   POST /v1/delete    {id, secret}
//   GET  /v1/points?battery=36.8kWh
//   GET  /v1/adapters  (Adaptermodelle mit Anzahl Fahrzeuge)
//   GET  /datenschutz.html, /datenschutz-en.html
// Datenschutz: Es gibt kein Zugriffsprotokoll. Fehler werden ohne Anfrage- oder Client-Daten geloggt.
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { SohApi, ApiError } from './api.js';
import { createMysql } from './db.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const MAX_BODY = 4096;
const PAGES = {
  '/datenschutz.html': path.join(here, '..', 'public', 'datenschutz.html'),
  '/datenschutz-en.html': path.join(here, '..', 'public', 'datenschutz-en.html'),
};

/**
 * Client-IP für die Zugriffsgrenzen. Hinter Apache kommt die Anfrage von 127.0.0.1;
 * nur dann wird X-Forwarded-For (letzter Eintrag, von Apache gesetzt) übernommen.
 */
export function clientIp(req) {
  const peer = req.socket.remoteAddress ?? '';
  const local = peer === '127.0.0.1' || peer === '::1' || peer === '::ffff:127.0.0.1';
  const fwd = req.headers['x-forwarded-for'];
  if (local && typeof fwd === 'string' && fwd.length > 0) return fwd.split(',').pop().trim();
  return peer;
}

function send(res, status, body, extraHeaders = {}) {
  const json = JSON.stringify(body);
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff',
    'Referrer-Policy': 'no-referrer',
    'Content-Length': Buffer.byteLength(json),
    ...extraHeaders,
  });
  res.end(json);
}

function readJson(req) {
  return new Promise((resolve, reject) => {
    let size = 0;
    const chunks = [];
    req.on('data', (c) => {
      size += c.length;
      if (size > MAX_BODY) {
        // Rest verwerfen statt die Verbindung zu kappen, damit der Client die 413 noch bekommt
        req.removeAllListeners('data');
        req.removeAllListeners('end');
        req.resume();
        reject(new ApiError(413, 'Zu groß.'));
        return;
      }
      chunks.push(c);
    });
    req.on('end', () => {
      try {
        const v = JSON.parse(Buffer.concat(chunks).toString('utf8'));
        if (v === null || typeof v !== 'object' || Array.isArray(v)) throw new Error();
        resolve(v);
      } catch {
        reject(new ApiError(400, 'JSON erwartet.'));
      }
    });
    req.on('error', reject);
  });
}

export function createHandler(db, options = {}) {
  return async (req, res) => {
    const url = new URL(req.url ?? '/', 'http://localhost');
    const p = '/' + url.pathname.replace(/^\/+|\/+$/g, '');
    const route = `${req.method} ${p}`;
    try {
      if ((req.method === 'GET' || req.method === 'HEAD') && PAGES[p]) {
        const html = fs.readFileSync(PAGES[p]);
        res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'public, max-age=3600' });
        res.end(html);
        return;
      }
      if (route === 'GET /' || route === 'GET /v1')
        return send(res, 200, { service: 'UpMiiGo SOH-Vergleich', privacy: '/datenschutz.html' });

      const api = new SohApi(db, clientIp(req), options);
      switch (route) {
        case 'POST /v1/report':
          return send(res, 200, await api.report(await readJson(req)));
        case 'POST /v1/delete':
        case 'DELETE /v1/report':
          return send(res, 200, await api.delete(await readJson(req)));
        case 'GET /v1/points':
          return send(res, 200, await api.points(url.searchParams.get('battery') ?? ''), { 'Cache-Control': 'public, max-age=600' });
        case 'GET /v1/adapters':
          return send(res, 200, await api.adapters(), { 'Cache-Control': 'public, max-age=600' });
        default:
          return send(res, 404, { error: 'Unbekannter Pfad.' });
      }
    } catch (e) {
      if (e instanceof ApiError) return send(res, e.status, { error: e.message });
      // Nur Fehlerart und -text, keine Anfrage- oder Client-Daten
      console.error(`upmiigo: ${e?.name}: ${e?.message}`);
      return send(res, 500, { error: 'Serverfehler.' });
    }
  };
}

// Direkt gestartet (node src/server.js): MySQL verbinden und lauschen
if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const host = process.env.HOST || '127.0.0.1';   // nur lokal, Apache leitet weiter
  const port = Number(process.env.PORT || 3080);
  const db = createMysql();
  const server = http.createServer(createHandler(db));
  server.headersTimeout = 10_000;
  server.requestTimeout = 15_000;
  server.listen(port, host, () => console.log(`upmiigo-api läuft auf http://${host}:${port}`));
  const stop = () => server.close(() => db.end().finally(() => process.exit(0)));
  process.on('SIGTERM', stop);
  process.on('SIGINT', stop);
}
