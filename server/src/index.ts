import { buildApp } from './app.js';
import { loadConfig } from './config.js';
import { createPool, migrate, seed } from './db.js';
import { startScheduler } from './scheduler.js';
import { existsSync, readFileSync } from 'node:fs';

/** Ish papkasidagi .env faylini o'qiydi (KALIT=qiymat). Muhitda allaqachon berilgan qiymat ustun turadi. */
function loadEnvFile(file = '.env'): void {
  if (!existsSync(file)) return;
  for (const raw of readFileSync(file, 'utf8').split(/\r?\n/)) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    const split = line.indexOf('=');
    if (split < 1) continue;
    const key = line.slice(0, split).trim();
    let value = line.slice(split + 1).trim();
    if (value.length >= 2 && ((value.startsWith('"') && value.endsWith('"')) || (value.startsWith("'") && value.endsWith("'")))) value = value.slice(1, -1);
    if (process.env[key] === undefined) process.env[key] = value;
  }
}

async function main(): Promise<void> {
  loadEnvFile();
  const config = loadConfig();
  const db = createPool(config.databaseUrl);
  await migrate(db, config.migrationsDir);
  await seed(db, config.adminUsername, config.adminPassword);

  const { app, ctx } = await buildApp(db, config);
  const stopScheduler = startScheduler(ctx, (err) => app.log.error(err));

  const shutdown = async () => {
    stopScheduler();
    await app.close();
    await db.end();
    process.exit(0);
  };
  process.on('SIGINT', shutdown);
  process.on('SIGTERM', shutdown);

  await app.listen({ port: config.port, host: config.host });
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
