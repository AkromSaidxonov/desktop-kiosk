import type { WebSocket } from 'ws';
import type { Db } from './db.js';
import { DEFAULT_TTL_SEC, Policy, type CommandType, type ServerMessage } from './protocol.js';

/** Ulangan agentlar ro'yxati va ularga xabar yetkazish. */
export class Hub {
  private readonly sockets = new Map<string, WebSocket>();

  constructor(private readonly db: Db) {}

  attach(deviceId: string, socket: WebSocket): void {
    // Bitta qurilmadan faqat bitta ulanish: eskisini yopamiz.
    this.sockets.get(deviceId)?.close(4000, 'replaced');
    this.sockets.set(deviceId, socket);
  }

  detach(deviceId: string, socket: WebSocket): void {
    if (this.sockets.get(deviceId) === socket) this.sockets.delete(deviceId);
  }

  /** Qurilma o'chirilganda uning ulanishini uzadi. */
  kick(deviceId: string): void {
    this.sockets.get(deviceId)?.close(4001, 'removed');
    this.sockets.delete(deviceId);
  }

  isOnline(deviceId: string): boolean {
    return this.sockets.has(deviceId);
  }

  onlineCount(): number {
    return this.sockets.size;
  }

  send(deviceId: string, message: ServerMessage): boolean {
    const socket = this.sockets.get(deviceId);
    if (!socket || socket.readyState !== socket.OPEN) return false;
    socket.send(JSON.stringify(message));
    return true;
  }

  closeAll(): void {
    for (const socket of this.sockets.values()) socket.close(1001, 'server shutting down');
    this.sockets.clear();
  }

  async sendPolicy(deviceId: string): Promise<void> {
    const { rows } = await this.db.query(
      `SELECT d.name, g.policy, g.policy_version
       FROM devices d JOIN groups g ON g.id = d.group_id WHERE d.id = $1`,
      [deviceId],
    );
    const row = rows[0];
    if (!row) return;
    this.send(deviceId, {
      type: 'policy',
      version: row.policy_version,
      deviceName: row.name,
      policy: Policy.parse(row.policy),
    });
  }

  async sendPolicyToGroup(groupId: string): Promise<void> {
    const { rows } = await this.db.query('SELECT id FROM devices WHERE group_id = $1', [groupId]);
    await Promise.all(rows.filter((r) => this.isOnline(r.id)).map((r) => this.sendPolicy(r.id)));
  }

  /** Buyruqni navbatga qo'yadi; qurilma onlayn bo'lsa, darhol yuboradi. */
  async enqueue(
    deviceId: string,
    type: CommandType,
    payload: Record<string, unknown>,
    actor: string,
    ttlSec = DEFAULT_TTL_SEC[type],
  ): Promise<{ id: string; status: string }> {
    const { rows } = await this.db.query(
      `INSERT INTO commands (device_id, type, payload, created_by, expires_at)
       VALUES ($1, $2, $3::jsonb, $4, now() + make_interval(secs => $5))
       RETURNING id`,
      [deviceId, type, JSON.stringify(payload), actor, ttlSec],
    );
    const id: string = rows[0].id;
    await this.dispatchQueued(deviceId);
    const after = await this.db.query('SELECT status FROM commands WHERE id = $1', [id]);
    return { id, status: after.rows[0].status };
  }

  /** Navbatdagi, muddati o'tmagan buyruqlarni yaratilgan tartibda yuboradi. */
  async dispatchQueued(deviceId: string): Promise<void> {
    if (!this.isOnline(deviceId)) return;
    await this.db.query(
      `UPDATE commands SET status = 'expired', finished_at = now()
       WHERE device_id = $1 AND status = 'queued' AND expires_at <= now()`,
      [deviceId],
    );
    const { rows } = await this.db.query(
      `SELECT id, type, payload, expires_at FROM commands
       WHERE device_id = $1 AND status = 'queued' ORDER BY created_at`,
      [deviceId],
    );
    for (const row of rows) {
      const sent = this.send(deviceId, {
        type: 'command',
        id: row.id,
        command: row.type,
        payload: row.payload,
        expiresAt: new Date(row.expires_at).toISOString(),
      });
      if (!sent) return;
      await this.db.query(`UPDATE commands SET status = 'sent', sent_at = now() WHERE id = $1`, [row.id]);
    }
  }

  async notifyUpdate(channel: string): Promise<void> {
    const { rows } = await this.db.query(
      'SELECT d.id FROM devices d JOIN groups g ON g.id = d.group_id WHERE g.channel = $1',
      [channel],
    );
    for (const row of rows) this.send(row.id, { type: 'updateAvailable' });
  }
}
