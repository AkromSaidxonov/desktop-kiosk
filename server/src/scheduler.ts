import type { Ctx } from './app.js';
import { audit } from './db.js';
import { parseCommand } from './protocol.js';

const pad = (n: number) => String(n).padStart(2, '0');

/**
 * Jadvaldagi buyruqlarni vaqti kelganda guruhdagi barcha kompyuterlarga navbatga qo'yadi.
 * Har bir jadval kuniga bir marta ishlaydi; server belgilangan vaqtdan 5 daqiqadan ko'p
 * kechiksa (masalan, o'chiq turgan bo'lsa), o'sha kungi ishga tushirish o'tkazib yuboriladi.
 */
export async function runSchedules(ctx: Ctx, now = new Date()): Promise<number> {
  const today = `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
  const nowMinutes = now.getHours() * 60 + now.getMinutes();
  const { rows } = await ctx.db.query(
    `SELECT * FROM schedules
     WHERE enabled AND $1 = ANY(days) AND (last_run_date IS NULL OR last_run_date <> $2::date)`,
    [now.getDay(), today],
  );
  let fired = 0;
  for (const s of rows) {
    const [h, m] = String(s.time_of_day).split(':').map(Number);
    const late = nowMinutes - ((h ?? 0) * 60 + (m ?? 0));
    if (late < 0 || late > 5) continue;
    const claimed = await ctx.db.query(
      `UPDATE schedules SET last_run_date = $2::date
       WHERE id = $1 AND (last_run_date IS NULL OR last_run_date <> $2::date)`,
      [s.id, today],
    );
    if (!claimed.rowCount) continue;
    const cmd = parseCommand(s.type, s.payload);
    const devices = await ctx.db.query('SELECT id FROM devices WHERE group_id = $1', [s.group_id]);
    for (const d of devices.rows) await ctx.hub.enqueue(d.id, cmd.type, cmd.payload, `jadval: ${s.name}`);
    await audit(ctx.db, 'scheduler', `schedule.run.${cmd.type}`, s.id, { name: s.name, devices: devices.rowCount });
    fired++;
  }
  return fired;
}

/** Muddati o'tgan, yetkazilmagan buyruqlarni yopadi. */
export async function expireCommands(ctx: Ctx): Promise<void> {
  await ctx.db.query(
    `UPDATE commands SET status = 'expired', finished_at = now()
     WHERE status = 'queued' AND expires_at <= now()`,
  );
}

export function startScheduler(ctx: Ctx, log: (err: unknown) => void): () => void {
  const tick = () => {
    runSchedules(ctx).catch(log);
    expireCommands(ctx).catch(log);
  };
  const timer = setInterval(tick, 30_000);
  tick();
  return () => clearInterval(timer);
}
