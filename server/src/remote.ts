import { randomUUID, timingSafeEqual } from 'node:crypto';
import type { FastifyInstance } from 'fastify';
import type { WebSocket } from 'ws';
import { z } from 'zod';
import type { Ctx } from './app.js';
import { audit } from './db.js';
import { Policy, RemoteInput } from './protocol.js';
import { hashToken, newToken } from './security.js';

const JOIN_TIMEOUT_MS = 20_000;
const MAX_DURATION_MS = 30 * 60_000;
/** Ko'ruvchi sekin bo'lsa, kadrlar navbatga yig'ilmaydi: tashlab yuboriladi. */
const MAX_VIEWER_BUFFER = 2 * 1024 * 1024;

interface Session {
  id: string;
  deviceId: string;
  deviceName: string;
  actor: string;
  control: boolean;
  deviceTicket: string | null;
  viewerTicket: string | null;
  device?: WebSocket;
  viewer?: WebSocket;
  startedAt: number;
  timers: NodeJS.Timeout[];
  lastInfo?: string;
}

export class RemoteError extends Error {
  constructor(
    readonly statusCode: number,
    message: string,
  ) {
    super(message);
  }
}

function sameHash(token: string, expectedHash: string | null): boolean {
  if (!expectedHash) return false;
  const a = Buffer.from(hashToken(token));
  const b = Buffer.from(expectedHash);
  return a.length === b.length && timingSafeEqual(a, b);
}

/**
 * Masofaviy ekran sessiyalari. Server kadrlarni saqlamaydi: kioskdan kelgan JPEG kadrlarni
 * ko'ruvchiga, ko'ruvchining sichqoncha/klaviatura hodisalarini kioskka uzatadi.
 * Har bir tomon bir martalik chipta bilan ulanadi; har bir sessiya audit jurnaliga yoziladi.
 */
export class RemoteHub {
  private readonly sessions = new Map<string, Session>();
  /** Ko'ruvchi ulanishidan oldin tugagan sessiyalar: sabab qisqa vaqt saqlanadi, ko'ruvchiga yetkazish uchun. */
  private readonly ended = new Map<string, { reason: string; viewerTicket: string | null }>();

  constructor(private readonly ctx: Pick<Ctx, 'db' | 'hub'>) {}

  activeCount(): number {
    return this.sessions.size;
  }

  async start(deviceId: string, wantControl: boolean, actor: string) {
    const { db, hub } = this.ctx;
    const { rows } = await db.query(
      'SELECT d.name, d.status, g.policy FROM devices d JOIN groups g ON g.id = d.group_id WHERE d.id = $1',
      [deviceId],
    );
    const device = rows[0];
    if (!device) throw new RemoteError(404, 'Kompyuter topilmadi');
    if (!hub.isOnline(deviceId)) throw new RemoteError(409, 'Kompyuter offline');
    const access = Policy.parse(device.policy).remoteAccess;
    if (access === 'off') throw new RemoteError(403, 'Bu guruh siyosatida masofadan kirish o‘chirilgan');

    // Bitta kompyuterga bir vaqtda bitta sessiya: eskisi yopiladi.
    for (const s of this.sessions.values()) if (s.deviceId === deviceId) this.end(s, 'Yangi sessiya ochildi');

    const deviceTicket = newToken();
    const viewerTicket = newToken();
    const session: Session = {
      id: randomUUID(),
      deviceId,
      deviceName: device.name,
      actor,
      control: wantControl && access === 'control',
      deviceTicket: hashToken(deviceTicket),
      viewerTicket: hashToken(viewerTicket),
      startedAt: Date.now(),
      timers: [],
    };
    this.sessions.set(session.id, session);
    session.timers.push(
      setTimeout(() => {
        if (!session.device) this.end(session, 'Kiosk ekrani javob bermadi. Kiosk foydalanuvchisi tizimga kirganini tekshiring.');
        else if (!session.viewer) this.end(session, 'Ko‘ruvchi ulanmadi');
      }, JOIN_TIMEOUT_MS),
      setTimeout(() => this.end(session, 'Sessiya 30 daqiqadan so‘ng yopildi'), MAX_DURATION_MS),
    );
    hub.send(deviceId, { type: 'remoteStart', sessionId: session.id, ticket: deviceTicket, control: session.control });
    await audit(db, actor, session.control ? 'remote.control.start' : 'remote.view.start', deviceId, { name: device.name });
    return { sessionId: session.id, viewerTicket, control: session.control };
  }

  /** Agent sessiyani boshlay olmasligini xabar qildi. */
  agentFailed(deviceId: string, sessionId: string, message: string): void {
    const session = this.sessions.get(sessionId);
    if (session && session.deviceId === deviceId) this.end(session, message || 'Kiosk sessiyani boshlay olmadi');
  }

  deviceDisconnected(deviceId: string): void {
    for (const s of this.sessions.values()) if (s.deviceId === deviceId) this.end(s, 'Kompyuter bilan aloqa uzildi');
  }

  closeAll(): void {
    for (const s of [...this.sessions.values()]) this.end(s, 'Server to‘xtatilmoqda');
  }

  /** WebSocket ulanishini sessiyaga biriktiradi. Chipta noto'g'ri bo'lsa, false. */
  join(sessionId: string, role: 'device' | 'viewer', ticket: string, socket: WebSocket): boolean {
    const session = this.sessions.get(sessionId);
    if (!session) {
      // Agent sessiyani ko'ruvchi ulanishidan oldin rad etgan bo'lishi mumkin: sababni aytib yopamiz.
      const gone = this.ended.get(sessionId);
      if (role !== 'viewer' || !gone || !sameHash(ticket, gone.viewerTicket)) return false;
      this.ended.delete(sessionId);
      socket.send(JSON.stringify({ type: 'end', reason: gone.reason }));
      socket.close(1000);
      return true;
    }
    if (role === 'device') {
      if (!sameHash(ticket, session.deviceTicket)) return false;
      session.deviceTicket = null; // Chipta bir martalik.
      session.device = socket;
      socket.on('message', (data, isBinary) => {
        const viewer = session.viewer;
        if (!isBinary) {
          session.lastInfo = String(data).slice(0, 500);
          if (viewer?.readyState === viewer?.OPEN) viewer?.send(session.lastInfo);
          return;
        }
        if (!viewer || viewer.readyState !== viewer.OPEN || viewer.bufferedAmount > MAX_VIEWER_BUFFER) return;
        viewer.send(data, { binary: true });
      });
    } else {
      if (!sameHash(ticket, session.viewerTicket)) return false;
      session.viewerTicket = null;
      session.viewer = socket;
      socket.send(JSON.stringify({ type: 'session', control: session.control, deviceName: session.deviceName }));
      if (session.lastInfo) socket.send(session.lastInfo);
      socket.on('message', (data, isBinary) => {
        if (isBinary || !session.control) return;
        const device = session.device;
        if (!device || device.readyState !== device.OPEN) return;
        let event: RemoteInput;
        try {
          event = RemoteInput.parse(JSON.parse(String(data)));
        } catch {
          return; // Sxemaga mos kelmagan hodisa kioskka yuborilmaydi.
        }
        device.send(JSON.stringify(event));
      });
    }
    socket.on('close', () => this.end(session, role === 'device' ? 'Kiosk ekrani uzildi' : 'Ko‘ruvchi yopdi'));
    socket.on('error', () => socket.terminate());
    return true;
  }

  private end(session: Session, reason: string): void {
    if (!this.sessions.delete(session.id)) return;
    for (const t of session.timers) clearTimeout(t);
    if (!session.viewer && session.viewerTicket) {
      this.ended.set(session.id, { reason, viewerTicket: session.viewerTicket });
      setTimeout(() => this.ended.delete(session.id), 60_000).unref();
    }
    const payload = JSON.stringify({ type: 'end', reason });
    for (const socket of [session.viewer, session.device]) {
      if (!socket || socket.readyState !== socket.OPEN) continue;
      if (socket === session.viewer) socket.send(payload);
      socket.close(1000);
    }
    this.ctx.hub.send(session.deviceId, { type: 'remoteStop', sessionId: session.id });
    void audit(this.ctx.db, session.actor, 'remote.end', session.deviceId, {
      name: session.deviceName,
      seconds: Math.round((Date.now() - session.startedAt) / 1000),
      reason,
    }).catch(() => undefined);
  }
}

export async function remoteRoutes(app: FastifyInstance, ctx: Ctx): Promise<void> {
  const Query = z.object({
    session: z.string().uuid(),
    role: z.enum(['device', 'viewer']),
    ticket: z.string().min(20).max(200),
  });

  // Kiosk oynasi va admin brauzeri shu manzilga ulanadi. Brauzer WebSocket sarlavha qo'sha olmaydi,
  // shuning uchun bir martalik chipta so'rov satrida keladi.
  app.get('/api/remote/ws', { websocket: true }, (socket, req) => {
    const parsed = Query.safeParse(req.query);
    if (!parsed.success || !ctx.remote.join(parsed.data.session, parsed.data.role, parsed.data.ticket, socket)) {
      socket.close(4003, 'invalid ticket');
    }
  });
}
