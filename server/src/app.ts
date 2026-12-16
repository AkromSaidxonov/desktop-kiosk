import { existsSync } from 'node:fs';
import cors from '@fastify/cors';
import jwt from '@fastify/jwt';
import multipart from '@fastify/multipart';
import fastifyStatic from '@fastify/static';
import websocket from '@fastify/websocket';
import Fastify, { type FastifyInstance, type FastifyReply, type FastifyRequest } from 'fastify';
import { ZodError } from 'zod';
import type { Config } from './config.js';
import type { Db } from './db.js';
import { FileBroker } from './files.js';
import { Hub } from './hub.js';
import { RemoteHub, remoteRoutes } from './remote.js';
import { adminRoutes } from './routes-admin.js';
import { agentRoutes } from './routes-agent.js';

export interface Ctx {
  db: Db;
  hub: Hub;
  remote: RemoteHub;
  files: FileBroker;
  config: Config;
}

declare module 'fastify' {
  interface FastifyInstance {
    authenticate: (req: FastifyRequest, reply: FastifyReply) => Promise<void>;
  }
}

export async function buildApp(db: Db, config: Config): Promise<{ app: FastifyInstance; ctx: Ctx }> {
  const app = Fastify({ logger: config.logger, trustProxy: config.trustProxy, bodyLimit: 1_048_576 });
  const hub = new Hub(db);
  const ctx: Ctx = { db, hub, remote: new RemoteHub({ db, hub }), files: new FileBroker(hub), config };

  // Admin panel odatda shu serverning o'zidan ochiladi, shuning uchun CORS faqat so'ralganda yoqiladi.
  if (config.corsOrigin) await app.register(cors, { origin: config.corsOrigin.split(',').map((s) => s.trim()) });
  await app.register(jwt, { secret: config.jwtSecret });
  await app.register(multipart, { limits: { fileSize: 1024 * 1024 * 1024, files: 1 } });
  // Ekran kadrlari (JPEG) ham shu WebSocket orqali o'tadi, shuning uchun chegara 2 MB.
  await app.register(websocket, { options: { maxPayload: 2 * 1024 * 1024 } });

  app.decorate('authenticate', async (req: FastifyRequest, reply: FastifyReply) => {
    try {
      await req.jwtVerify();
    } catch {
      await reply.code(401).send({ error: 'Avtorizatsiya talab qilinadi' });
    }
  });

  app.setErrorHandler((err: Error & { statusCode?: number }, _req, reply) => {
    if (err instanceof ZodError) {
      const first = err.issues[0];
      return reply.code(400).send({
        error: first ? `${first.path.join('.') || 'so‘rov'}: ${first.message}` : 'So‘rov noto‘g‘ri',
      });
    }
    const status = err.statusCode && err.statusCode >= 400 && err.statusCode < 500 ? err.statusCode : 500;
    if (status === 500) app.log.error(err);
    return reply.code(status).send({ error: status === 500 ? 'Serverda xatolik' : err.message });
  });

  app.get('/api/health', async () => ({ ok: true, online: ctx.hub.onlineCount() }));

  await app.register(async (scope) => adminRoutes(scope, ctx));
  await app.register(async (scope) => agentRoutes(scope, ctx));
  await app.register(async (scope) => remoteRoutes(scope, ctx));

  // Admin panelning tayyor build'i bo'lsa, uni ham shu server tarqatadi (SPA).
  if (config.adminStaticDir && existsSync(config.adminStaticDir)) {
    await app.register(fastifyStatic, { root: config.adminStaticDir });
    app.setNotFoundHandler((req, reply) => {
      if (req.method === 'GET' && !req.url.startsWith('/api/')) return reply.sendFile('index.html');
      return reply.code(404).send({ error: 'Topilmadi' });
    });
  }

  app.addHook('onClose', async () => {
    ctx.remote.closeAll();
    ctx.hub.closeAll();
  });
  return { app, ctx };
}
