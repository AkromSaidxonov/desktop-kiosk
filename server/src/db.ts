import { readdir, readFile } from 'node:fs/promises';
import path from 'node:path';
import pg from 'pg';
import { defaultPolicy } from './protocol.js';
import { hashPassword } from './security.js';

export type Db = pg.Pool;

export function createPool(databaseUrl: string): Db {
  return new pg.Pool({ connectionString: databaseUrl, max: 10 });
}

/** migrations/ papkasidagi .sql fayllarni nom tartibida, har birini bir marta qo'llaydi. */
export async function migrate(db: Db, migrationsDir: string): Promise<void> {
  await db.query(
    'CREATE TABLE IF NOT EXISTS schema_migrations (name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())',
  );
  const files = (await readdir(migrationsDir)).filter((f) => f.endsWith('.sql')).sort();
  for (const file of files) {
    const done = await db.query('SELECT 1 FROM schema_migrations WHERE name = $1', [file]);
    if (done.rowCount) continue;
    const sql = await readFile(path.join(migrationsDir, file), 'utf8');
    const client = await db.connect();
    try {
      await client.query('BEGIN');
      await client.query(sql);
      await client.query('INSERT INTO schema_migrations (name) VALUES ($1)', [file]);
      await client.query('COMMIT');
    } catch (err) {
      await client.query('ROLLBACK');
      throw err;
    } finally {
      client.release();
    }
  }
}

/** Standart guruh va (jadval bo'sh bo'lsa) birinchi administratorni yaratadi. */
export async function seed(db: Db, adminUsername: string, adminPassword: string): Promise<void> {
  await db.query(
    `INSERT INTO groups (name, policy, is_default)
     SELECT 'Asosiy', $1::jsonb, true
     WHERE NOT EXISTS (SELECT 1 FROM groups WHERE is_default)`,
    [JSON.stringify(defaultPolicy())],
  );
  const admins = await db.query('SELECT 1 FROM admins LIMIT 1');
  if (!admins.rowCount) {
    if (!adminPassword) {
      throw new Error('Birinchi ishga tushirish uchun ADMIN_PASSWORD berilishi kerak');
    }
    await db.query('INSERT INTO admins (username, password_hash) VALUES ($1, $2)', [
      adminUsername,
      await hashPassword(adminPassword),
    ]);
  }
}

export async function audit(
  db: Db,
  actor: string,
  action: string,
  target = '',
  details: Record<string, unknown> = {},
): Promise<void> {
  await db.query('INSERT INTO audit_log (actor, action, target, details) VALUES ($1, $2, $3, $4::jsonb)', [
    actor,
    action,
    target,
    JSON.stringify(details),
  ]);
}
