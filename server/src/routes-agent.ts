import { createReadStream } from 'node:fs';
import { stat } from 'node:fs/promises';
import path from 'node:path';
import type { FastifyInstance, FastifyRequest } from 'fastify';
import { z } from 'zod';
import type { Ctx } from './app.js';
import { audit } from './db.js';
import type { Readable } from 'node:stream';
import { chatView } from './hub.js';
import { AgentMessage } from './protocol.js';
import { compareSemver, hashToken, newToken } from './security.js';

/** Authorization: Bearer <qurilma tokeni> bo'yicha qurilmani topadi. */
async function deviceOf(ctx: Ctx, req: FastifyRequest): Promise<{ id: string; groupId: string } | null> {
  const header = req.headers.authorization ?? '';
  if (!header.startsWith('Bearer ')) return null;
  const { rows } = await ctx.db.query('SELECT id, group_id FROM devices WHERE token_hash = $1', [
    hashToken(header.slice(7)),
  ]);
  return rows[0] ? { id: rows[0].id, groupId: rows[0].group_id } : null;
}

export async function agentRoutes(app: FastifyInstance, ctx: Ctx): Promise<void> {
  const { db, hub, config } = ctx;

  // Yangi kompyuterni ro'yxatdan o'tkazish: bir martalik kalit -> doimiy qurilma tokeni.
  app.post('/api/agent/enroll', async (req, reply) => {
    const body = z
      .object({
        enrollmentKey: z.string().min(10).max(200),
        hostname: z.string().min(1).max(100),
        os: z.string().max(100).default(''),
      })
      .parse(req.body);
    const { rows } = await db.query(
      `UPDATE enrollment_keys SET used_count = used_count + 1
       WHERE key_hash = $1 AND (expires_at IS NULL OR expires_at > now())
       RETURNING id, group_id`,
      [hashToken(body.enrollmentKey)],
    );
    const key = rows[0];
    if (!key) return reply.code(403).send({ error: 'Kalit noto‘g‘ri yoki muddati o‘tgan' });

    const token = newToken();
    const created = await db.query(
      `INSERT INTO devices (name, group_id, token_hash, hostname, os)
       VALUES ($1, $2, $3, $1, $4) RETURNING id`,
      [body.hostname, key.group_id, hashToken(token), body.os],
    );
    await audit(db, 'agent', 'device.enroll', created.rows[0].id, { hostname: body.hostname });
    return reply.code(201).send({ deviceId: created.rows[0].id, token });
  });

  // Doimiy ulanish: siyosat va buyruqlar shu kanal orqali keladi.
  app.get(
    '/api/agent/ws',
    {
      websocket: true,
      preValidation: async (req, reply) => {
        const device = await deviceOf(ctx, req);
        if (!device) return reply.code(401).send({ error: 'Token noto‘g‘ri' });
        (req as FastifyRequest & { deviceId?: string }).deviceId = device.id;
      },
    },
    (socket, req) => {
      const deviceId = (req as FastifyRequest & { deviceId: string }).deviceId;
      hub.attach(deviceId, socket);

      let timer: NodeJS.Timeout;
      const armTimeout = () => {
        clearTimeout(timer);
        timer = setTimeout(() => socket.terminate(), config.heartbeatTimeoutSec * 1000);
      };
      armTimeout();

      // Xabarlar ketma-ket qayta ishlanadi (tartib buzilmasligi uchun).
      let queue: Promise<void> = Promise.resolve();
      socket.on('message', (raw) => {
        armTimeout();
        queue = queue.then(() => handle(String(raw))).catch((err) => req.log.warn({ err }, 'agent message failed'));
      });
      socket.on('close', () => {
        clearTimeout(timer);
        hub.detach(deviceId, socket);
        if (!hub.isOnline(deviceId)) ctx.remote.deviceDisconnected(deviceId);
      });
      socket.on('error', () => socket.terminate());

      const handle = async (text: string) => {
        let parsed: AgentMessage;
        try {
          parsed = AgentMessage.parse(JSON.parse(text));
        } catch {
          return; // Noma'lum yoki buzilgan xabar e'tiborsiz qoldiriladi.
        }
        switch (parsed.type) {
          case 'hello':
            await db.query(
              'UPDATE devices SET agent_version = $2, hostname = $3, os = $4, last_seen_at = now() WHERE id = $1',
              [deviceId, parsed.agentVersion, parsed.hostname, parsed.os],
            );
            await hub.sendPolicy(deviceId);
            await hub.sendChatHistory(deviceId);
            await hub.dispatchQueued(deviceId);
            break;
          case 'heartbeat':
            await db.query('UPDATE devices SET status = $2::jsonb, last_seen_at = now() WHERE id = $1', [
              deviceId,
              JSON.stringify(parsed.status),
            ]);
            await hub.dispatchQueued(deviceId);
            break;
          case 'commandResult':
            await db.query(
              `UPDATE commands SET status = $3, result = $4, finished_at = now()
               WHERE id = $1 AND device_id = $2 AND status = 'sent'`,
              [parsed.id, deviceId, parsed.ok ? 'done' : 'failed', parsed.message],
            );
            break;
          case 'helpRequest':
            await db.query('UPDATE devices SET help_requested_at = now() WHERE id = $1', [deviceId]);
            await audit(db, 'agent', 'device.help-request', deviceId);
            break;
          case 'recycleReport':
            await db.query('UPDATE devices SET recycle = $2::jsonb, recycle_updated_at = now() WHERE id = $1', [
              deviceId,
              JSON.stringify(parsed.report),
            ]);
            break;
          case 'apps':
            await db.query('UPDATE devices SET installed_apps = $2::jsonb, installed_apps_at = now() WHERE id = $1', [
              deviceId,
              JSON.stringify(parsed.apps),
            ]);
            break;
          case 'chat': {
            const saved = await db.query(
              `INSERT INTO chat_messages (device_id, sender, author, body) VALUES ($1, 'device', '', $2)
               RETURNING id, sender, author, body, created_at`,
              [deviceId, parsed.text.trim()],
            );
            // Kiosk oynasi o'z xabarini serverdagi vaqt va raqam bilan ko'rsatadi.
            hub.send(deviceId, { type: 'chat', replace: false, messages: [chatView(saved.rows[0])] });
            break;
          }
          case 'fsResult':
            ctx.files.onResult(deviceId, parsed);
            break;
          case 'remoteResult':
            if (!parsed.ok) ctx.remote.agentFailed(deviceId, parsed.sessionId, parsed.message);
            break;
        }
      };
    },
  );

  // Agent so'ralgan faylni shu yerga oqim qilib yuboradi; server uni saqlamay, administratorning yuklab olish so'roviga uzatadi.
  app.addContentTypeParser('application/octet-stream', (_req, payload, done) => done(null, payload));
  app.post('/api/agent/files/:reqId', { bodyLimit: Number.MAX_SAFE_INTEGER }, async (req, reply) => {
    const device = await deviceOf(ctx, req);
    if (!device) return reply.code(401).send({ error: 'Token noto‘g‘ri' });
    const { reqId } = z.object({ reqId: z.string().uuid() }).parse(req.params);
    const size = Number(req.headers['x-file-size']);
    const done = ctx.files.acceptUpload(device.id, reqId, req.body as Readable, Number.isFinite(size) && size >= 0 ? size : null);
    if (!done) return reply.code(404).send({ error: 'So‘rov topilmadi yoki muddati o‘tgan' });
    await done;
    return reply.code(204).send();
  });

  // Qurilma guruhining kanalidagi eng yangi versiya.
  app.get('/api/agent/releases/latest', async (req, reply) => {
    const device = await deviceOf(ctx, req);
    if (!device) return reply.code(401).send({ error: 'Token noto‘g‘ri' });
    const { rows } = await db.query(
      `SELECT r.id, r.version, r.sha256, r.signature, r.size
       FROM releases r JOIN groups g ON g.channel = r.channel WHERE g.id = $1`,
      [device.groupId],
    );
    if (!rows.length) return reply.code(204).send();
    const latest = rows.reduce((a, b) => (compareSemver(a.version, b.version) >= 0 ? a : b));
    return {
      id: latest.id,
      version: latest.version,
      sha256: latest.sha256,
      signature: latest.signature,
      size: Number(latest.size),
      url: `/api/agent/releases/${latest.id}/download`,
    };
  });

  app.get('/api/agent/releases/:id/download', async (req, reply) => {
    const device = await deviceOf(ctx, req);
    if (!device) return reply.code(401).send({ error: 'Token noto‘g‘ri' });
    const { id } = z.object({ id: z.string().uuid() }).parse(req.params);
    const { rows } = await db.query('SELECT file_name FROM releases WHERE id = $1', [id]);
    if (!rows[0]) return reply.code(404).send({ error: 'Reliz topilmadi' });
    const filePath = path.join(config.releasesDir, path.basename(rows[0].file_name));
    const info = await stat(filePath).catch(() => null);
    if (!info) return reply.code(404).send({ error: 'Paket fayli topilmadi' });
    return reply
      .header('content-type', 'application/zip')
      .header('content-length', info.size)
      .send(createReadStream(filePath));
  });
}
