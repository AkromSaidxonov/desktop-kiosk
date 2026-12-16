import { randomUUID } from 'node:crypto';
import type { Readable } from 'node:stream';
import type { Hub } from './hub.js';
import type { FsEntry } from './protocol.js';
import { newToken } from './security.js';

const LIST_TIMEOUT_MS = 15_000;
const SEND_TIMEOUT_MS = 30_000;
const TICKET_TTL_MS = 60_000;

export class FileError extends Error {
  constructor(
    readonly statusCode: number,
    message: string,
  ) {
    super(message);
  }
}

export interface FsListing {
  path: string;
  truncated: boolean;
  entries: FsEntry[];
}

interface Incoming {
  stream: Readable;
  size: number | null;
  /** Yuklab olish tugaganda (yoki uzilganda) chaqiriladi: agentning so'rovi shundan keyin yopiladi. */
  finish: () => void;
}

interface Waiter<T> {
  deviceId: string;
  resolve: (value: T) => void;
  reject: (err: Error) => void;
  timer: NodeJS.Timeout;
}

/**
 * Kompyuterdagi fayllarni ko'rish va yuklab olish. Server fayllarni saqlamaydi:
 * ro'yxat agentdan WebSocket orqali keladi, fayl esa agentning HTTP so'rovidan to'g'ridan-to'g'ri
 * administratorning yuklab olish so'roviga uzatiladi.
 */
export class FileBroker {
  private readonly lists = new Map<string, Waiter<FsListing>>();
  private readonly sends = new Map<string, Waiter<Incoming>>();
  private readonly tickets = new Map<string, { deviceId: string; path: string; actor: string; expires: number }>();

  constructor(private readonly hub: Hub) {}

  list(deviceId: string, path: string): Promise<FsListing> {
    return this.ask<FsListing>(this.lists, deviceId, LIST_TIMEOUT_MS, (reqId) => ({ type: 'fsList', reqId, path }));
  }

  /** Agentdan faylni so'raydi; agent uni /api/agent/files/:reqId ga yuborganda oqim qaytadi. */
  requestFile(deviceId: string, path: string): Promise<Incoming> {
    return this.ask<Incoming>(this.sends, deviceId, SEND_TIMEOUT_MS, (reqId) => ({ type: 'fsSend', reqId, path }));
  }

  /** Agentning fsResult xabari: ro'yxat natijasi yoki yuborishdagi xato. */
  onResult(deviceId: string, msg: { reqId: string; ok: boolean; message: string; path: string; truncated: boolean; entries: FsEntry[] }): void {
    const list = this.lists.get(msg.reqId);
    if (list && list.deviceId === deviceId) {
      this.lists.delete(msg.reqId);
      clearTimeout(list.timer);
      if (msg.ok) list.resolve({ path: msg.path, truncated: msg.truncated, entries: msg.entries });
      else list.reject(new FileError(404, msg.message || 'Papkani o‘qib bo‘lmadi'));
      return;
    }
    const send = this.sends.get(msg.reqId);
    if (send && send.deviceId === deviceId && !msg.ok) {
      this.sends.delete(msg.reqId);
      clearTimeout(send.timer);
      send.reject(new FileError(404, msg.message || 'Faylni o‘qib bo‘lmadi'));
    }
  }

  /** Agent fayl oqimini olib keldi. Kutayotgan so'rov bo'lmasa null; aks holda uzatish tugaganda hal bo'ladigan va'da. */
  acceptUpload(deviceId: string, reqId: string, stream: Readable, size: number | null): Promise<void> | null {
    const send = this.sends.get(reqId);
    if (!send || send.deviceId !== deviceId) return null;
    this.sends.delete(reqId);
    clearTimeout(send.timer);
    return new Promise<void>((finish) => send.resolve({ stream, size, finish }));
  }

  /** Brauzer faylni oddiy havola orqali yuklab olishi uchun bir martalik, qisqa muddatli chipta. */
  createTicket(deviceId: string, path: string, actor: string): string {
    const now = Date.now();
    for (const [key, t] of this.tickets) if (t.expires < now) this.tickets.delete(key);
    const ticket = newToken();
    this.tickets.set(ticket, { deviceId, path, actor, expires: now + TICKET_TTL_MS });
    return ticket;
  }

  takeTicket(ticket: string): { deviceId: string; path: string; actor: string } | null {
    const found = this.tickets.get(ticket);
    if (!found) return null;
    this.tickets.delete(ticket);
    return found.expires >= Date.now() ? found : null;
  }

  private ask<T>(
    map: Map<string, Waiter<T>>,
    deviceId: string,
    timeoutMs: number,
    message: (reqId: string) => { type: 'fsList' | 'fsSend'; reqId: string; path: string },
  ): Promise<T> {
    return new Promise<T>((resolve, reject) => {
      const reqId = randomUUID();
      const timer = setTimeout(() => {
        map.delete(reqId);
        reject(new FileError(409, 'Kompyuter javob bermadi'));
      }, timeoutMs);
      map.set(reqId, { deviceId, resolve, reject, timer });
      if (!this.hub.send(deviceId, message(reqId))) {
        map.delete(reqId);
        clearTimeout(timer);
        reject(new FileError(409, 'Kompyuter offline'));
      }
    });
  }
}
