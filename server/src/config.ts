import { randomBytes } from 'node:crypto';
import path from 'node:path';

export interface Config {
  port: number;
  host: string;
  databaseUrl: string;
  jwtSecret: string;
  adminUsername: string;
  adminPassword: string;
  releasesDir: string;
  migrationsDir: string;
  adminStaticDir: string | null;
  /** Shu vaqt ichida heartbeat kelmasa, ulanish uziladi. */
  heartbeatTimeoutSec: number;
  /** Server nginx/Caddy ortida tursa true: mijoz IP si X-Forwarded-For dan olinadi. */
  trustProxy: boolean;
  /** Admin panel boshqa manzildan ochilsa, ruxsat etilgan manzillar (vergul bilan). */
  corsOrigin: string;
  logger: boolean;
}

export function loadConfig(env: NodeJS.ProcessEnv = process.env): Config {
  const production = env.NODE_ENV === 'production';
  let jwtSecret = env.JWT_SECRET ?? '';
  if (jwtSecret.length < 32) {
    if (production) throw new Error('JWT_SECRET kamida 32 belgi bo‘lishi kerak');
    jwtSecret = randomBytes(48).toString('base64url');
    console.warn('JWT_SECRET berilmagan: vaqtinchalik kalit yaratildi (qayta ishga tushganda sessiyalar bekor bo‘ladi).');
  }
  const databaseUrl = env.DATABASE_URL;
  if (!databaseUrl) throw new Error('DATABASE_URL berilmagan');

  return {
    port: Number(env.PORT ?? 8080),
    host: env.HOST ?? '0.0.0.0',
    databaseUrl,
    jwtSecret,
    adminUsername: env.ADMIN_USERNAME ?? 'admin',
    adminPassword: env.ADMIN_PASSWORD ?? '',
    releasesDir: path.resolve(env.RELEASES_DIR ?? './data/releases'),
    migrationsDir: path.resolve(env.MIGRATIONS_DIR ?? './migrations'),
    adminStaticDir: env.ADMIN_STATIC_DIR ? path.resolve(env.ADMIN_STATIC_DIR) : null,
    heartbeatTimeoutSec: Number(env.HEARTBEAT_TIMEOUT_SEC ?? 90),
    trustProxy: env.TRUST_PROXY === 'true',
    corsOrigin: env.CORS_ORIGIN ?? '',
    logger: env.LOG !== 'off',
  };
}
