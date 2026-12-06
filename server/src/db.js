// MySQL-Anbindung (mysql2). Einheitliche Schnittstelle: query(sql, params) → {rows, affected},
// transaction(fn) führt fn(tx) auf einer Verbindung mit BEGIN/COMMIT aus.
import mysql from 'mysql2/promise';

function wrap(conn) {
  return {
    async query(sql, params = []) {
      const [res] = await conn.execute(sql, params);
      return Array.isArray(res) ? { rows: res, affected: res.length } : { rows: [], affected: res.affectedRows };
    },
  };
}

export function createMysql(env = process.env) {
  const pool = mysql.createPool({
    host: env.DB_HOST || 'localhost',
    port: Number(env.DB_PORT || 3306),
    user: env.DB_USER || 'upmiigo',
    password: env.DB_PASSWORD,
    database: env.DB_NAME || 'upmiigo',
    socketPath: env.DB_SOCKET || undefined,
    connectionLimit: 5,
    decimalNumbers: true,   // DECIMAL als Zahl, nicht als Text
    timezone: 'Z',
  });
  return {
    ...wrap(pool),
    async transaction(fn) {
      const conn = await pool.getConnection();
      try {
        await conn.beginTransaction();
        const result = await fn(wrap(conn));
        await conn.commit();
        return result;
      } catch (e) {
        await conn.rollback().catch(() => {});
        throw e;
      } finally {
        conn.release();
      }
    },
    end: () => pool.end(),
  };
}
