import { createHash } from 'node:crypto';
import { createWriteStream } from 'node:fs';
import { mkdir, rename, rm, stat } from 'node:fs/promises';
import path from 'node:path';
import { Transform } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import type { FastifyInstance, FastifyRequest } from 'fastify';
import { z } from 'zod';
import type { Ctx } from './app.js';
import { audit } from './db.js';
import { chatView } from './hub.js';
import { AllowedApp, COMMAND_TYPES, InstalledApp, Policy, PolicyObject, RecycleReport, defaultPolicy, parseCommand } from './protocol.js';
import { hashPin, hashToken, newToken, verifyPassword } from './security.js';

const Id = z.object({ id: z.string().uuid() });
const AdminPolicy = PolicyObject.omit({ exitPinHash: true });

function policyView(policy: unknown) {
  const { exitPinHash, ...rest } = Policy.parse(policy);
  return { ...rest, hasExitPin: exitPinHash !== null };
}

function actorOf(req: FastifyRequest): string {
  return (req.user as { username: string }).username;
}

export async function adminRoutes(app: FastifyInstance, ctx: Ctx): Promise<void> {
  const { db, hub, config } = ctx;

  // ---------- Kirish ----------
  const failures = new Map<string, { count: number; until: number }>();

  app.post('/api/auth/login', async (req, reply) => {
    const body = z.object({ username: z.string().min(1), password: z.string().min(1) }).parse(req.body);
    const now = Date.now();
    const fail = failures.get(req.ip);
    if (fail && fail.count >= 5 && fail.until > now) {
      return reply.code(429).send({ error: 'Juda ko‘p urinish. Bir daqiqadan so‘ng qayta urinib ko‘ring.' });
    }
    const { rows } = await db.query('SELECT id, username, password_hash FROM admins WHERE username = $1', [
      body.username,
    ]);
    const admin = rows[0];
    if (!admin || !(await verifyPassword(body.password, admin.password_hash))) {
      const count = fail && fail.until > now ? fail.count + 1 : 1;
      failures.set(req.ip, { count, until: now + 60_000 });
      return reply.code(401).send({ error: 'Login yoki parol noto‘g‘ri' });
    }
    failures.delete(req.ip);
    const token = app.jwt.sign({ sub: admin.id, username: admin.username }, { expiresIn: '12h' });
    await audit(db, admin.username, 'login');
    return { token, username: admin.username };
  });

  // Faylni yuklab olish: brauzer oddiy havola orqali ochadi, shuning uchun token o'rniga bir martalik chipta ishlatiladi.
  app.get('/api/files/download/:ticket', async (req, reply) => {
    const { ticket } = z.object({ ticket: z.string().min(20).max(200) }).parse(req.params);
    const found = ctx.files.takeTicket(ticket);
    if (!found) return reply.code(404).send({ error: 'Havola eskirgan. Faylni qaytadan tanlang.' });
    const incoming = await ctx.files.requestFile(found.deviceId, found.path);
    const name = found.path.split(/[\\/]/).pop() || 'fayl';
    incoming.stream.once('end', incoming.finish).once('error', incoming.finish).once('close', incoming.finish);
    reply.raw.once('close', () => incoming.stream.destroy());
    await audit(db, found.actor, 'files.download', found.deviceId, { path: found.path, size: incoming.size });
    reply
      .header('content-type', 'application/octet-stream')
      .header('content-disposition', `attachment; filename="download"; filename*=UTF-8''${encodeURIComponent(name)}`);
    if (incoming.size !== null) reply.header('content-length', incoming.size);
    return reply.send(incoming.stream);
  });

  // Quyidagi barcha yo'llar administrator tokenini talab qiladi.
  app.register(async (api) => {
    api.addHook('onRequest', app.authenticate);

    api.get('/api/me', async (req) => ({ username: actorOf(req) }));

    // ---------- Kompyuterlar ----------
    const deviceSelect = `
      SELECT d.*, g.name AS group_name, g.policy_version,
        (SELECT count(*) FROM chat_messages c WHERE c.device_id = d.id AND c.sender = 'device' AND c.read_at IS NULL) AS unread_chat
      FROM devices d JOIN groups g ON g.id = d.group_id`;

    const deviceView = (row: any) => {
      const online = hub.isOnline(row.id);
      const st = row.status ?? {};
      return {
        id: row.id,
        name: row.name,
        location: row.location,
        groupId: row.group_id,
        groupName: row.group_name,
        hostname: row.hostname,
        os: row.os,
        agentVersion: row.agent_version,
        online,
        state: online ? (st.state ?? 'ok') : 'offline',
        currentApp: online ? (st.currentApp ?? '') : '',
        uptimeSec: st.uptimeSec ?? 0,
        diskFreeGb: st.diskFreeGb ?? 0,
        ip: st.ip ?? '',
        policyCurrent: st.policyVersion === row.policy_version,
        recycleCount: Number(row.recycle?.totalCount ?? 0),
        unreadChat: Number(row.unread_chat ?? 0),
        helpRequestedAt: row.help_requested_at,
        lastSeenAt: row.last_seen_at,
        createdAt: row.created_at,
      };
    };

    api.get('/api/devices', async () => {
      const { rows } = await db.query(`${deviceSelect} ORDER BY d.name`);
      return rows.map(deviceView);
    });

    api.get('/api/devices/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const { rows } = await db.query(`${deviceSelect} WHERE d.id = $1`, [id]);
      if (!rows[0]) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      return deviceView(rows[0]);
    });

    // ---------- Kompyuterdagi dasturlar ----------
    api.get('/api/devices/:id/apps', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const { rows } = await db.query(
        `SELECT d.extra_apps, d.installed_apps, d.installed_apps_at, g.policy
         FROM devices d JOIN groups g ON g.id = d.group_id WHERE d.id = $1`,
        [id],
      );
      if (!rows[0]) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      return {
        groupApps: Policy.parse(rows[0].policy).allowedApps,
        deviceApps: z.array(AllowedApp).catch([]).parse(rows[0].extra_apps),
        installed: z.array(InstalledApp).catch([]).parse(rows[0].installed_apps),
        installedAt: rows[0].installed_apps_at,
      };
    });

    // Shu kompyuterga (guruh siyosatiga qo'shimcha) ruxsat berilgan dasturlar.
    api.put('/api/devices/:id/apps', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = z.object({ deviceApps: z.array(AllowedApp).max(40) }).parse(req.body);
      const { rows } = await db.query('UPDATE devices SET extra_apps = $2::jsonb WHERE id = $1 RETURNING name', [
        id,
        JSON.stringify(body.deviceApps),
      ]);
      if (!rows[0]) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      await audit(db, actorOf(req), 'device.apps', id, { name: rows[0].name, apps: body.deviceApps.map((a) => a.name) });
      await hub.sendPolicy(id);
      return { deviceApps: body.deviceApps };
    });

    // ---------- Suhbat ----------
    api.get('/api/devices/:id/chat', async (req) => {
      const { id } = Id.parse(req.params);
      await db.query(`UPDATE chat_messages SET read_at = now() WHERE device_id = $1 AND sender = 'device' AND read_at IS NULL`, [id]);
      const { rows } = await db.query(
        `SELECT id, sender, author, body, created_at FROM chat_messages WHERE device_id = $1 ORDER BY id DESC LIMIT 200`,
        [id],
      );
      return rows.reverse().map(chatView);
    });

    api.post('/api/devices/:id/chat', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = z.object({ text: z.string().trim().min(1).max(1000) }).parse(req.body);
      const exists = await db.query('SELECT 1 FROM devices WHERE id = $1', [id]);
      if (!exists.rowCount) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      const { rows } = await db.query(
        `INSERT INTO chat_messages (device_id, sender, author, body) VALUES ($1, 'admin', $2, $3)
         RETURNING id, sender, author, body, created_at`,
        [id, actorOf(req), body.text],
      );
      const message = chatView(rows[0]);
      const delivered = hub.send(id, { type: 'chat', replace: false, messages: [message] });
      return reply.code(201).send({ ...message, delivered });
    });

    // ---------- Fayllar ----------
    const FsPath = z.string().max(600).regex(/^[^\u0000-\u001f"<>|?*]*$/, 'Yo‘l noto‘g‘ri');

    api.get('/api/devices/:id/files', async (req) => {
      const { id } = Id.parse(req.params);
      const { path: dir } = z.object({ path: FsPath.default('') }).parse(req.query);
      return ctx.files.list(id, dir);
    });

    api.post('/api/devices/:id/files/download', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = z.object({ path: FsPath.min(3) }).parse(req.body);
      if (!hub.isOnline(id)) return reply.code(409).send({ error: 'Kompyuter offline' });
      return { url: `/api/files/download/${ctx.files.createTicket(id, body.path, actorOf(req))}` };
    });

    api.patch('/api/devices/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = z
        .object({
          name: z.string().min(1).max(60).optional(),
          location: z.string().max(120).optional(),
          groupId: z.string().uuid().optional(),
        })
        .parse(req.body);
      const { rows } = await db.query(
        `UPDATE devices SET name = COALESCE($2, name), location = COALESCE($3, location),
                group_id = COALESCE($4, group_id)
         WHERE id = $1 RETURNING id`,
        [id, body.name ?? null, body.location ?? null, body.groupId ?? null],
      );
      if (!rows[0]) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      await audit(db, actorOf(req), 'device.update', id, body);
      await hub.sendPolicy(id);
      const fresh = await db.query(`${deviceSelect} WHERE d.id = $1`, [id]);
      return deviceView(fresh.rows[0]);
    });

    api.delete('/api/devices/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const { rows } = await db.query('DELETE FROM devices WHERE id = $1 RETURNING name', [id]);
      if (!rows[0]) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      hub.kick(id);
      await audit(db, actorOf(req), 'device.delete', id, { name: rows[0].name });
      return reply.code(204).send();
    });

    api.post('/api/devices/:id/help/clear', async (req, reply) => {
      const { id } = Id.parse(req.params);
      await db.query('UPDATE devices SET help_requested_at = NULL WHERE id = $1', [id]);
      return reply.code(204).send();
    });

    // ---------- Korzinka va masofaviy ekran ----------
    api.get('/api/devices/:id/recycle', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const { rows } = await db.query('SELECT recycle, recycle_updated_at FROM devices WHERE id = $1', [id]);
      if (!rows[0]) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      return { ...RecycleReport.parse(rows[0].recycle), updatedAt: rows[0].recycle_updated_at };
    });

    // Sessiyani ochadi va ko'ruvchi uchun bir martalik chipta qaytaradi; brauzer shu chipta bilan /api/remote/ws ga ulanadi.
    api.post('/api/devices/:id/remote', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = z.object({ control: z.boolean().default(false) }).parse(req.body ?? {});
      const session = await ctx.remote.start(id, body.control, actorOf(req));
      return reply.code(201).send(session);
    });

    // ---------- Buyruqlar ----------
    const CommandBody = z.object({
      type: z.string(),
      payload: z.unknown().optional(),
      ttlSec: z.number().int().min(30).max(604_800).optional(),
    });

    api.post('/api/devices/:id/commands', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = CommandBody.parse(req.body);
      const cmd = parseCommand(body.type, body.payload);
      const exists = await db.query('SELECT name FROM devices WHERE id = $1', [id]);
      if (!exists.rows[0]) return reply.code(404).send({ error: 'Kompyuter topilmadi' });
      const result = await hub.enqueue(id, cmd.type, cmd.payload, actorOf(req), body.ttlSec);
      await audit(db, actorOf(req), `command.${cmd.type}`, id, { name: exists.rows[0].name, ...cmd.payload });
      return reply.code(201).send(result);
    });

    api.post('/api/groups/:id/commands', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = CommandBody.parse(req.body);
      const cmd = parseCommand(body.type, body.payload);
      const { rows } = await db.query('SELECT id FROM devices WHERE group_id = $1', [id]);
      const results = [];
      for (const row of rows) results.push(await hub.enqueue(row.id, cmd.type, cmd.payload, actorOf(req), body.ttlSec));
      await audit(db, actorOf(req), `group.command.${cmd.type}`, id, { devices: rows.length, ...cmd.payload });
      return reply.code(201).send({ count: results.length, results });
    });

    api.get('/api/devices/:id/commands', async (req) => {
      const { id } = Id.parse(req.params);
      const { rows } = await db.query(
        `SELECT id, type, payload, status, result, created_by, created_at, expires_at, sent_at, finished_at
         FROM commands WHERE device_id = $1 ORDER BY created_at DESC LIMIT 50`,
        [id],
      );
      return rows.map((r) => ({
        id: r.id,
        type: r.type,
        payload: r.payload,
        status: r.status,
        result: r.result,
        createdBy: r.created_by,
        createdAt: r.created_at,
        expiresAt: r.expires_at,
        sentAt: r.sent_at,
        finishedAt: r.finished_at,
      }));
    });

    api.get('/api/command-types', async () => COMMAND_TYPES);

    // ---------- Guruhlar va siyosat ----------
    const groupView = (row: any) => ({
      id: row.id,
      name: row.name,
      channel: row.channel,
      isDefault: row.is_default,
      policyVersion: row.policy_version,
      deviceCount: Number(row.device_count ?? 0),
      policy: policyView(row.policy),
    });
    const groupSelect = `
      SELECT g.*, (SELECT count(*) FROM devices d WHERE d.group_id = g.id) AS device_count FROM groups g`;

    api.get('/api/groups', async () => {
      const { rows } = await db.query(`${groupSelect} ORDER BY g.is_default DESC, g.name`);
      return rows.map(groupView);
    });

    api.post('/api/groups', async (req, reply) => {
      const body = z
        .object({ name: z.string().min(1).max(60), channel: z.enum(['stable', 'test']).default('stable') })
        .parse(req.body);
      const taken = await db.query('SELECT 1 FROM groups WHERE name = $1', [body.name]);
      if (taken.rowCount) return reply.code(409).send({ error: 'Bu nomli guruh bor' });
      const { rows } = await db.query(
        'INSERT INTO groups (name, channel, policy) VALUES ($1, $2, $3::jsonb) RETURNING *',
        [body.name, body.channel, JSON.stringify(defaultPolicy())],
      );
      await audit(db, actorOf(req), 'group.create', rows[0].id, { name: body.name });
      return reply.code(201).send(groupView(rows[0]));
    });

    api.patch('/api/groups/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = z
        .object({
          name: z.string().min(1).max(60).optional(),
          channel: z.enum(['stable', 'test']).optional(),
          policy: AdminPolicy.optional(),
          /** 4-12 raqam: yangi PIN; null: PIN ni olib tashlash; berilmasa o'zgarmaydi. */
          exitPin: z.string().regex(/^\d{4,12}$/).nullable().optional(),
        })
        .parse(req.body);
      const current = await db.query('SELECT * FROM groups WHERE id = $1', [id]);
      const group = current.rows[0];
      if (!group) return reply.code(404).send({ error: 'Guruh topilmadi' });

      const oldPolicy = Policy.parse(group.policy);
      let exitPinHash = oldPolicy.exitPinHash;
      if (body.exitPin === null) exitPinHash = null;
      else if (typeof body.exitPin === 'string') exitPinHash = await hashPin(body.exitPin);
      const newPolicy: Policy = { ...(body.policy ?? oldPolicy), exitPinHash };
      const policyChanged = JSON.stringify(newPolicy) !== JSON.stringify(oldPolicy);

      const { rows } = await db.query(
        `UPDATE groups SET name = COALESCE($2, name), channel = COALESCE($3, channel),
                policy = $4::jsonb, policy_version = policy_version + $5
         WHERE id = $1 RETURNING *`,
        [id, body.name ?? null, body.channel ?? null, JSON.stringify(newPolicy), policyChanged ? 1 : 0],
      );
      await audit(db, actorOf(req), 'group.update', id, {
        name: rows[0].name,
        policyChanged,
        pinChanged: body.exitPin !== undefined,
      });
      if (policyChanged) await hub.sendPolicyToGroup(id);
      return groupView(rows[0]);
    });

    api.delete('/api/groups/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const { rows } = await db.query(`${groupSelect} WHERE g.id = $1`, [id]);
      const group = rows[0];
      if (!group) return reply.code(404).send({ error: 'Guruh topilmadi' });
      if (group.is_default) return reply.code(409).send({ error: 'Asosiy guruhni o‘chirib bo‘lmaydi' });
      if (Number(group.device_count) > 0) {
        return reply.code(409).send({ error: 'Guruhda kompyuterlar bor. Avval ularni boshqa guruhga o‘tkazing.' });
      }
      await db.query('DELETE FROM groups WHERE id = $1', [id]);
      await audit(db, actorOf(req), 'group.delete', id, { name: group.name });
      return reply.code(204).send();
    });

    // ---------- Ro'yxatdan o'tkazish kalitlari ----------
    api.get('/api/enrollment-keys', async () => {
      const { rows } = await db.query(
        `SELECT k.id, k.note, k.group_id, g.name AS group_name, k.expires_at, k.used_count, k.created_at
         FROM enrollment_keys k JOIN groups g ON g.id = k.group_id ORDER BY k.created_at DESC`,
      );
      return rows.map((r) => ({
        id: r.id,
        note: r.note,
        groupId: r.group_id,
        groupName: r.group_name,
        expiresAt: r.expires_at,
        usedCount: r.used_count,
        /** Hali hech bir kompyuter shu kalit bilan ulanmagan va muddati o'tmagan. */
        pending: r.used_count === 0 && (r.expires_at === null || new Date(r.expires_at).getTime() > Date.now()),
        createdAt: r.created_at,
      }));
    });

    api.post('/api/enrollment-keys', async (req, reply) => {
      const body = z
        .object({
          note: z.string().max(120).default(''),
          groupId: z.string().uuid(),
          expiresInDays: z.number().int().min(1).max(365).nullable().default(7),
        })
        .parse(req.body);
      const key = newToken();
      const { rows } = await db.query(
        `INSERT INTO enrollment_keys (key_hash, note, group_id, expires_at)
         VALUES ($1, $2, $3, CASE WHEN $4::int IS NULL THEN NULL ELSE now() + make_interval(days => $4::int) END)
         RETURNING id, expires_at`,
        [hashToken(key), body.note, body.groupId, body.expiresInDays],
      );
      await audit(db, actorOf(req), 'enrollment-key.create', rows[0].id, { note: body.note });
      // Kalit faqat shu javobda ochiq ko'rinadi; bazada xeshi saqlanadi.
      return reply.code(201).send({ id: rows[0].id, key, expiresAt: rows[0].expires_at });
    });

    api.delete('/api/enrollment-keys/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      await db.query('DELETE FROM enrollment_keys WHERE id = $1', [id]);
      await audit(db, actorOf(req), 'enrollment-key.delete', id);
      return reply.code(204).send();
    });

    // ---------- Relizlar ----------
    const releaseView = (r: any) => ({
      id: r.id,
      version: r.version,
      channel: r.channel,
      size: Number(r.size),
      sha256: r.sha256,
      signed: r.signature !== '',
      notes: r.notes,
      createdAt: r.created_at,
    });

    api.get('/api/releases', async () => {
      const { rows } = await db.query('SELECT * FROM releases ORDER BY created_at DESC');
      return rows.map(releaseView);
    });

    api.post('/api/releases', async (req, reply) => {
      await mkdir(config.releasesDir, { recursive: true });
      const fields: Record<string, string> = {};
      const tmpPath = path.join(config.releasesDir, `upload-${newToken()}.tmp`);
      const hash = createHash('sha256');
      let gotFile = false;
      try {
        for await (const part of req.parts()) {
          if (part.type === 'file') {
            if (gotFile) throw new z.ZodError([{ code: 'custom', path: ['file'], message: 'Faqat bitta fayl' }]);
            gotFile = true;
            const tap = new Transform({
              transform(chunk, _enc, cb) {
                hash.update(chunk);
                cb(null, chunk);
              },
            });
            await pipeline(part.file, tap, createWriteStream(tmpPath));
            if (part.file.truncated) return reply.code(413).send({ error: 'Fayl juda katta' });
          } else {
            fields[part.fieldname] = String(part.value);
          }
        }
        const meta = z
          .object({
            version: z.string().regex(/^\d+\.\d+\.\d+$/, 'Versiya 1.2.3 ko‘rinishida bo‘lishi kerak'),
            channel: z.enum(['stable', 'test']),
            signature: z.string().max(400).default(''),
            notes: z.string().max(2000).default(''),
          })
          .parse(fields);
        if (!gotFile) return reply.code(400).send({ error: 'Paket fayli (zip) yuborilmagan' });
        const dup = await db.query('SELECT 1 FROM releases WHERE version = $1 AND channel = $2', [
          meta.version,
          meta.channel,
        ]);
        if (dup.rowCount) return reply.code(409).send({ error: 'Bu versiya shu kanalda allaqachon bor' });

        const fileName = `kiosk-${meta.version}-${meta.channel}.zip`;
        await rename(tmpPath, path.join(config.releasesDir, fileName));
        const size = (await stat(path.join(config.releasesDir, fileName))).size;
        const { rows } = await db.query(
          `INSERT INTO releases (version, channel, file_name, size, sha256, signature, notes)
           VALUES ($1, $2, $3, $4, $5, $6, $7) RETURNING *`,
          [meta.version, meta.channel, fileName, size, hash.digest('hex'), meta.signature.trim(), meta.notes],
        );
        await audit(db, actorOf(req), 'release.create', rows[0].id, { version: meta.version, channel: meta.channel });
        await hub.notifyUpdate(meta.channel);
        return reply.code(201).send(releaseView(rows[0]));
      } finally {
        await rm(tmpPath, { force: true });
      }
    });

    api.delete('/api/releases/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const { rows } = await db.query('DELETE FROM releases WHERE id = $1 RETURNING file_name, version', [id]);
      if (!rows[0]) return reply.code(404).send({ error: 'Reliz topilmadi' });
      await rm(path.join(config.releasesDir, path.basename(rows[0].file_name)), { force: true });
      await audit(db, actorOf(req), 'release.delete', id, { version: rows[0].version });
      return reply.code(204).send();
    });

    // ---------- Jadval ----------
    const ScheduleBody = z.object({
      name: z.string().min(1).max(60),
      groupId: z.string().uuid(),
      type: z.string(),
      payload: z.unknown().optional(),
      timeOfDay: z.string().regex(/^([01]\d|2[0-3]):[0-5]\d$/),
      days: z.array(z.number().int().min(0).max(6)).min(1).max(7),
      enabled: z.boolean().default(true),
    });
    const scheduleView = (r: any) => ({
      id: r.id,
      name: r.name,
      groupId: r.group_id,
      groupName: r.group_name,
      type: r.type,
      payload: r.payload,
      timeOfDay: r.time_of_day,
      days: r.days,
      enabled: r.enabled,
      lastRunDate: r.last_run_date,
    });
    const scheduleSelect = 'SELECT s.*, g.name AS group_name FROM schedules s JOIN groups g ON g.id = s.group_id';

    api.get('/api/schedules', async () => {
      const { rows } = await db.query(`${scheduleSelect} ORDER BY s.time_of_day, s.name`);
      return rows.map(scheduleView);
    });

    api.post('/api/schedules', async (req, reply) => {
      const body = ScheduleBody.parse(req.body);
      const cmd = parseCommand(body.type, body.payload);
      const { rows } = await db.query(
        `INSERT INTO schedules (name, group_id, type, payload, time_of_day, days, enabled)
         VALUES ($1, $2, $3, $4::jsonb, $5, $6, $7) RETURNING id`,
        [body.name, body.groupId, cmd.type, JSON.stringify(cmd.payload), body.timeOfDay, body.days, body.enabled],
      );
      await audit(db, actorOf(req), 'schedule.create', rows[0].id, { name: body.name });
      const fresh = await db.query(`${scheduleSelect} WHERE s.id = $1`, [rows[0].id]);
      return reply.code(201).send(scheduleView(fresh.rows[0]));
    });

    api.patch('/api/schedules/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      const body = z.object({ enabled: z.boolean() }).parse(req.body);
      const { rowCount } = await db.query('UPDATE schedules SET enabled = $2 WHERE id = $1', [id, body.enabled]);
      if (!rowCount) return reply.code(404).send({ error: 'Jadval topilmadi' });
      await audit(db, actorOf(req), 'schedule.update', id, body);
      const fresh = await db.query(`${scheduleSelect} WHERE s.id = $1`, [id]);
      return scheduleView(fresh.rows[0]);
    });

    api.delete('/api/schedules/:id', async (req, reply) => {
      const { id } = Id.parse(req.params);
      await db.query('DELETE FROM schedules WHERE id = $1', [id]);
      await audit(db, actorOf(req), 'schedule.delete', id);
      return reply.code(204).send();
    });

    // ---------- Jurnal ----------
    api.get('/api/audit', async (req) => {
      const { limit } = z.object({ limit: z.coerce.number().int().min(1).max(500).default(100) }).parse(req.query);
      const { rows } = await db.query(
        'SELECT id, actor, action, target, details, created_at FROM audit_log ORDER BY created_at DESC, id DESC LIMIT $1',
        [limit],
      );
      return rows.map((r) => ({
        id: Number(r.id),
        actor: r.actor,
        action: r.action,
        target: r.target,
        details: r.details,
        createdAt: r.created_at,
      }));
    });
  });
}
