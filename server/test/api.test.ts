import assert from 'node:assert/strict';
import { mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, test } from 'node:test';
import type { FastifyInstance } from 'fastify';
import WebSocket from 'ws';
import { buildApp, type Ctx } from '../src/app.js';
import { loadConfig } from '../src/config.js';
import { createPool, migrate, seed, type Db } from '../src/db.js';
import { expireCommands, runSchedules } from '../src/scheduler.js';

// Sinov uchun alohida, bo'sh baza kerak: TEST_DATABASE_URL=postgres://.../kiosk_test
const databaseUrl = process.env.TEST_DATABASE_URL;
if (!databaseUrl) throw new Error('TEST_DATABASE_URL berilmagan');

let db: Db;
let app: FastifyInstance;
let ctx: Ctx;
let base: string;
let auth: Record<string, string>;
let groupId: string;

before(async () => {
  db = createPool(databaseUrl);
  await db.query('DROP SCHEMA public CASCADE; CREATE SCHEMA public;');
  const config = loadConfig({
    DATABASE_URL: databaseUrl,
    JWT_SECRET: 'test-secret-test-secret-test-secret-1234',
    RELEASES_DIR: mkdtempSync(path.join(tmpdir(), 'kiosk-rel-')),
    MIGRATIONS_DIR: path.resolve('migrations'),
    LOG: 'off',
  });
  await migrate(db, config.migrationsDir);
  await seed(db, 'admin', 'parol-12345');
  ({ app, ctx } = await buildApp(db, config));
  await app.listen({ port: 0, host: '127.0.0.1' });
  const addr = app.server.address();
  if (!addr || typeof addr === 'string') throw new Error('no address');
  base = `http://127.0.0.1:${addr.port}`;

  const login = await api('POST', '/api/auth/login', { username: 'admin', password: 'parol-12345' }, {});
  auth = { authorization: `Bearer ${login.body.token}` };
  const groups = await api('GET', '/api/groups');
  groupId = groups.body[0].id;
});

after(async () => {
  await app.close();
  await db.end();
});

async function api(method: string, url: string, body?: unknown, headers: Record<string, string> = auth) {
  const res = await fetch(base + url, {
    method,
    headers: { ...headers, ...(body === undefined ? {} : { 'content-type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await res.text();
  return { status: res.status, body: text ? JSON.parse(text) : null };
}

/** Sinov agenti: kelgan xabarlarni yig'adi va kerakli turdagi xabarni kutadi. */
class TestAgent {
  readonly received: any[] = [];
  private waiters: Array<{ type: string; resolve: (m: any) => void }> = [];
  private constructor(readonly ws: WebSocket) {
    ws.on('message', (raw) => {
      const msg = JSON.parse(String(raw));
      const i = this.waiters.findIndex((w) => w.type === msg.type);
      if (i >= 0) this.waiters.splice(i, 1)[0]!.resolve(msg);
      else this.received.push(msg);
    });
  }
  static async connect(token: string): Promise<TestAgent> {
    const ws = new WebSocket(base.replace('http', 'ws') + '/api/agent/ws', {
      headers: { authorization: `Bearer ${token}` },
    });
    await new Promise<void>((resolve, reject) => {
      ws.once('open', () => resolve());
      ws.once('error', reject);
      ws.once('unexpected-response', (_req, res) => reject(new Error(`HTTP ${res.statusCode}`)));
    });
    return new TestAgent(ws);
  }
  send(msg: unknown) {
    this.ws.send(JSON.stringify(msg));
  }
  next(type: string, timeoutMs = 3000): Promise<any> {
    const i = this.received.findIndex((m) => m.type === type);
    if (i >= 0) return Promise.resolve(this.received.splice(i, 1)[0]);
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error(`"${type}" xabari kelmadi`)), timeoutMs);
      this.waiters.push({ type, resolve: (m) => (clearTimeout(timer), resolve(m)) });
    });
  }
  async close() {
    this.ws.close();
    await new Promise((r) => this.ws.once('close', r));
    await new Promise((r) => setTimeout(r, 50));
  }
}

async function enroll(hostname: string): Promise<{ deviceId: string; token: string }> {
  const key = await api('POST', '/api/enrollment-keys', { groupId, note: 'test' });
  assert.equal(key.status, 201);
  const res = await api('POST', '/api/agent/enroll', { enrollmentKey: key.body.key, hostname, os: 'Windows 11 Pro' }, {});
  assert.equal(res.status, 201);
  return res.body;
}

test('login: noto‘g‘ri parol rad etiladi, tokensiz API yopiq', async () => {
  const bad = await api('POST', '/api/auth/login', { username: 'admin', password: 'xato' }, {});
  assert.equal(bad.status, 401);
  const noAuth = await api('GET', '/api/devices', undefined, {});
  assert.equal(noAuth.status, 401);
});

test('ro‘yxatdan o‘tish: noto‘g‘ri kalit rad etiladi', async () => {
  const res = await api('POST', '/api/agent/enroll', { enrollmentKey: 'x'.repeat(20), hostname: 'PC' }, {});
  assert.equal(res.status, 403);
});

test('agent noto‘g‘ri token bilan ulana olmaydi', async () => {
  await assert.rejects(TestAgent.connect('notogri-token'), /HTTP 401/);
});

test('agent ulanadi, siyosat oladi, buyruq bajarilib natija qaytadi', async () => {
  const { deviceId, token } = await enroll('KASSA-01');
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'KASSA-01', os: 'Windows 11 Pro' });
  const policy = await agent.next('policy');
  assert.equal(policy.deviceName, 'KASSA-01');
  assert.equal(policy.policy.deleteMode, 'block');
  assert.equal(policy.policy.remoteAccess, 'control');

  agent.send({ type: 'heartbeat', status: { state: 'ok', currentApp: 'Kassa', uptimeSec: 60, policyVersion: policy.version } });
  await new Promise((r) => setTimeout(r, 100));
  const list = await api('GET', '/api/devices');
  const device = list.body.find((d: any) => d.id === deviceId);
  assert.equal(device.online, true);
  assert.equal(device.state, 'ok');
  assert.equal(device.currentApp, 'Kassa');
  assert.equal(device.policyCurrent, true);

  const sent = await api('POST', `/api/devices/${deviceId}/commands`, { type: 'reboot', payload: { delaySec: 30 } });
  assert.equal(sent.status, 201);
  assert.equal(sent.body.status, 'sent');
  const cmd = await agent.next('command');
  assert.equal(cmd.command, 'reboot');
  assert.equal(cmd.payload.delaySec, 30);

  agent.send({ type: 'commandResult', id: cmd.id, ok: true, message: 'ok' });
  await new Promise((r) => setTimeout(r, 100));
  const history = await api('GET', `/api/devices/${deviceId}/commands`);
  assert.equal(history.body[0].status, 'done');
  await agent.close();

  const after = await api('GET', '/api/devices');
  assert.equal(after.body.find((d: any) => d.id === deviceId).state, 'offline');
});

test('noma‘lum buyruq va noto‘g‘ri parametr rad etiladi', async () => {
  const { deviceId } = await enroll('KASSA-02');
  const unknown = await api('POST', `/api/devices/${deviceId}/commands`, { type: 'exec', payload: { cmd: 'format c:' } });
  assert.equal(unknown.status, 400);
  const bad = await api('POST', `/api/devices/${deviceId}/commands`, { type: 'reboot', payload: { delaySec: -5 } });
  assert.equal(bad.status, 400);
});

test('oflayn kompyuterga buyruq navbatda turadi va ulanganda yetkaziladi', async () => {
  const { deviceId, token } = await enroll('OMBOR-01');
  const queued = await api('POST', `/api/devices/${deviceId}/commands`, { type: 'message', payload: { text: 'Salom' } });
  assert.equal(queued.body.status, 'queued');
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'OMBOR-01' });
  const cmd = await agent.next('command');
  assert.equal(cmd.payload.text, 'Salom');
  await agent.close();
});

test('muddati o‘tgan buyruq yetkazilmaydi', async () => {
  const { deviceId, token } = await enroll('OMBOR-02');
  const queued = await api('POST', `/api/devices/${deviceId}/commands`, { type: 'reboot', ttlSec: 30 });
  await db.query(`UPDATE commands SET expires_at = now() - interval '1 second' WHERE id = $1`, [queued.body.id]);
  await expireCommands(ctx);
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'OMBOR-02' });
  await agent.next('policy');
  await assert.rejects(agent.next('command', 300));
  const history = await api('GET', `/api/devices/${deviceId}/commands`);
  assert.equal(history.body[0].status, 'expired');
  await agent.close();
});

test('siyosat o‘zgarsa, agentga yangi versiya yuboriladi; PIN xeshi admin API ga chiqmaydi', async () => {
  const { token } = await enroll('QABUL-01');
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'QABUL-01' });
  const first = await agent.next('policy');

  const groups = await api('GET', '/api/groups');
  const policy = { ...groups.body[0].policy };
  delete policy.hasExitPin;
  policy.allowedApps = [
    { id: 'kassa', name: 'Kassa', description: 'Savdo', path: 'C:\\Apps\\Kassa\\kassa.exe', args: '', icon: 'cash' },
  ];
  policy.protectedPaths = ['C:\\Kiosk\\Data'];
  const updated = await api('PATCH', `/api/groups/${groupId}`, { policy, exitPin: '4821' });
  assert.equal(updated.status, 200);
  assert.equal(updated.body.policy.hasExitPin, true);
  assert.equal('exitPinHash' in updated.body.policy, false);

  const second = await agent.next('policy');
  assert.equal(second.version, first.version + 1);
  assert.equal(second.policy.allowedApps[0].id, 'kassa');
  assert.match(second.policy.exitPinHash, /^[A-Za-z0-9+/=]+:[A-Za-z0-9+/=]+$/);
  await agent.close();
});

test('yordam so‘rovi kompyuterda belgilanadi', async () => {
  const { deviceId, token } = await enroll('OPERATOR-01');
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'helpRequest' });
  await new Promise((r) => setTimeout(r, 100));
  const list = await api('GET', '/api/devices');
  assert.ok(list.body.find((d: any) => d.id === deviceId).helpRequestedAt);
  await agent.close();
});

test('reliz yuklanadi, agent eng yangi versiyani oladi va yuklab oladi', async () => {
  const { token } = await enroll('OPERATOR-02');
  const agentAuth = { authorization: `Bearer ${token}` };
  const none = await fetch(base + '/api/agent/releases/latest', { headers: agentAuth });
  assert.equal(none.status, 204);

  for (const version of ['1.2.0', '1.10.0']) {
    const form = new FormData();
    form.set('version', version);
    form.set('channel', 'stable');
    form.set('signature', 'c2lnbmF0dXJl');
    form.set('file', new Blob([`paket ${version}`]), 'kiosk.zip');
    const res = await fetch(base + '/api/releases', { method: 'POST', headers: auth, body: form });
    assert.equal(res.status, 201);
  }
  const latest = await (await fetch(base + '/api/agent/releases/latest', { headers: agentAuth })).json();
  assert.equal(latest.version, '1.10.0'); // 1.10.0 > 1.2.0 (satr emas, versiya sifatida)
  assert.equal(latest.sha256.length, 64);
  const file = await fetch(base + latest.url, { headers: agentAuth });
  assert.equal(await file.text(), 'paket 1.10.0');
  const anon = await fetch(base + latest.url);
  assert.equal(anon.status, 401);
});

test('jadval belgilangan vaqtda guruhga buyruq qo‘yadi va kuniga bir marta ishlaydi', async () => {
  const { deviceId } = await enroll('KASSA-03');
  const now = new Date();
  const hhmm = `${String(now.getHours()).padStart(2, '0')}:${String(now.getMinutes()).padStart(2, '0')}`;
  const created = await api('POST', '/api/schedules', {
    name: 'Kechki o‘chirish',
    groupId,
    type: 'shutdown',
    payload: { delaySec: 120 },
    timeOfDay: hhmm,
    days: [0, 1, 2, 3, 4, 5, 6],
  });
  assert.equal(created.status, 201);
  assert.equal(await runSchedules(ctx, now), 1);
  assert.equal(await runSchedules(ctx, now), 0);
  const history = await api('GET', `/api/devices/${deviceId}/commands`);
  assert.equal(history.body[0].type, 'shutdown');
  assert.equal(history.body[0].createdBy, 'jadval: Kechki o‘chirish');
});

test('eski siyosatdagi blockDelete yangi deleteMode ga o‘tadi', async () => {
  const created = await api('POST', '/api/groups', { name: 'Eski format' });
  await db.query(`UPDATE groups SET policy = '{"companyName":"Eski","blockDelete":false}'::jsonb WHERE id = $1`, [created.body.id]);
  const groups = await api('GET', '/api/groups');
  const legacy = groups.body.find((g: any) => g.id === created.body.id);
  assert.equal(legacy.policy.deleteMode, 'off');
  assert.equal(legacy.policy.recycleDays, 30);
  await api('DELETE', `/api/groups/${created.body.id}`);
});

test('korzinka: agent hisoboti saqlanadi, tiklash buyrug‘i agentga yetadi', async () => {
  const { deviceId, token } = await enroll('KORZINKA-01');
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'KORZINKA-01' });
  await agent.next('policy');
  agent.send({
    type: 'recycleReport',
    report: {
      totalCount: 1,
      totalBytes: 2048,
      entries: [{ id: 'a1b2c3', name: 'hisobot.xlsx', dir: 'C:\\Kiosk\\Data', size: 2048, deletedAt: '2026-12-15T10:00:00Z', kind: 'deleted' }],
    },
  });
  await new Promise((r) => setTimeout(r, 100));
  const recycle = await api('GET', `/api/devices/${deviceId}/recycle`);
  assert.equal(recycle.body.totalCount, 1);
  assert.equal(recycle.body.entries[0].name, 'hisobot.xlsx');
  const list = await api('GET', '/api/devices');
  assert.equal(list.body.find((d: any) => d.id === deviceId).recycleCount, 1);

  const sent = await api('POST', `/api/devices/${deviceId}/commands`, { type: 'recycleRestore', payload: { entryId: 'a1b2c3' } });
  assert.equal(sent.status, 201);
  const cmd = await agent.next('command');
  assert.equal(cmd.command, 'recycleRestore');
  assert.equal(cmd.payload.entryId, 'a1b2c3');
  const bad = await api('POST', `/api/devices/${deviceId}/commands`, { type: 'recyclePurge', payload: { entryId: '..\\..\\x' } });
  assert.equal(bad.status, 400);
  await agent.close();
});

/** Masofaviy sessiya uchun oddiy WebSocket mijozi: kelgan xabarlarni navbatga yig'adi. */
class RemoteSocket {
  private readonly queue: Array<{ data: Buffer; binary: boolean }> = [];
  private waiter: ((m: { data: Buffer; binary: boolean }) => void) | null = null;
  closed: Promise<number>;
  private constructor(readonly ws: WebSocket) {
    ws.on('message', (data, binary) => {
      const msg = { data: data as Buffer, binary };
      if (this.waiter) {
        const w = this.waiter;
        this.waiter = null;
        w(msg);
      } else this.queue.push(msg);
    });
    this.closed = new Promise((resolve) => ws.once('close', (code) => resolve(code)));
  }
  static async open(session: string, role: string, ticket: string): Promise<RemoteSocket> {
    const ws = new WebSocket(`${base.replace('http', 'ws')}/api/remote/ws?session=${session}&role=${role}&ticket=${encodeURIComponent(ticket)}`);
    const socket = new RemoteSocket(ws);
    await new Promise<void>((resolve, reject) => {
      ws.once('open', () => resolve());
      ws.once('error', reject);
    });
    return socket;
  }
  next(timeoutMs = 2000): Promise<{ data: Buffer; binary: boolean }> {
    const queued = this.queue.shift();
    if (queued) return Promise.resolve(queued);
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.waiter = null;
        reject(new Error('xabar kelmadi'));
      }, timeoutMs);
      this.waiter = (m) => (clearTimeout(timer), resolve(m));
    });
  }
  async nextJson(): Promise<any> {
    const m = await this.next();
    assert.equal(m.binary, false);
    return JSON.parse(String(m.data));
  }
}

test('masofaviy ekran: offline kompyuterga sessiya ochilmaydi', async () => {
  const { deviceId } = await enroll('REMOTE-OFF');
  const res = await api('POST', `/api/devices/${deviceId}/remote`, { control: true });
  assert.equal(res.status, 409);
});

test('masofaviy ekran: kadrlar ko‘ruvchiga, boshqaruv hodisalari kioskka uzatiladi', async () => {
  const { deviceId, token } = await enroll('REMOTE-01');
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'REMOTE-01' });
  await agent.next('policy');

  const started = await api('POST', `/api/devices/${deviceId}/remote`, { control: true });
  assert.equal(started.status, 201);
  assert.equal(started.body.control, true);
  const start = await agent.next('remoteStart');
  assert.equal(start.sessionId, started.body.sessionId);

  // Noto'g'ri chipta rad etiladi.
  const wrong = await RemoteSocket.open(start.sessionId, 'viewer', 'x'.repeat(43));
  assert.equal(await wrong.closed, 4003);

  const device = await RemoteSocket.open(start.sessionId, 'device', start.ticket);
  device.ws.send(JSON.stringify({ type: 'info', width: 1920, height: 1080 }));
  const viewer = await RemoteSocket.open(start.sessionId, 'viewer', started.body.viewerTicket);
  assert.deepEqual(await viewer.nextJson(), { type: 'session', control: true, deviceName: 'REMOTE-01' });
  assert.equal((await viewer.nextJson()).width, 1920); // Ko'ruvchi kech ulansa ham ekran o'lchamini oladi.

  // Chipta bir martalik: xuddi shu chipta bilan ikkinchi ulanish rad etiladi.
  const reuse = await RemoteSocket.open(start.sessionId, 'viewer', started.body.viewerTicket);
  assert.equal(await reuse.closed, 4003);

  const frame = Buffer.from([0xff, 0xd8, 1, 2, 3, 0xff, 0xd9]);
  device.ws.send(frame);
  const got = await viewer.next();
  assert.equal(got.binary, true);
  assert.deepEqual(got.data, frame);

  viewer.ws.send(JSON.stringify({ t: 'down', b: 0, x: 0.5, y: 0.25 }));
  assert.deepEqual(JSON.parse(String((await device.next()).data)), { t: 'down', b: 0, x: 0.5, y: 0.25 });
  // Sxemaga mos kelmagan hodisa kioskka yetmaydi.
  viewer.ws.send(JSON.stringify({ t: 'key', down: true, vk: 9999 }));
  viewer.ws.send(JSON.stringify({ t: 'exec', cmd: 'calc' }));
  viewer.ws.send(JSON.stringify({ t: 'key', down: true, vk: 65 }));
  assert.deepEqual(JSON.parse(String((await device.next()).data)), { t: 'key', down: true, vk: 65 });

  viewer.ws.close();
  assert.equal(await device.closed, 1000);
  const stop = await agent.next('remoteStop');
  assert.equal(stop.sessionId, start.sessionId);
  await agent.close();
});

test('masofaviy ekran: "faqat ko‘rish" siyosatida boshqaruv hodisalari uzatilmaydi', async () => {
  const group = await api('POST', '/api/groups', { name: 'Faqat ko‘rish' });
  const policy = { ...group.body.policy, remoteAccess: 'view' };
  delete policy.hasExitPin;
  await api('PATCH', `/api/groups/${group.body.id}`, { policy });
  const { deviceId, token } = await enroll('REMOTE-VIEW');
  await api('PATCH', `/api/devices/${deviceId}`, { groupId: group.body.id });
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'REMOTE-VIEW' });

  const started = await api('POST', `/api/devices/${deviceId}/remote`, { control: true });
  assert.equal(started.body.control, false);
  const start = await agent.next('remoteStart');
  assert.equal(start.control, false);
  const device = await RemoteSocket.open(start.sessionId, 'device', start.ticket);
  const viewer = await RemoteSocket.open(start.sessionId, 'viewer', started.body.viewerTicket);
  await viewer.nextJson();
  viewer.ws.send(JSON.stringify({ t: 'move', x: 0.1, y: 0.1 }));
  await assert.rejects(device.next(300));

  // "O'chirilgan" siyosatda sessiya umuman ochilmaydi.
  await api('PATCH', `/api/groups/${group.body.id}`, { policy: { ...policy, remoteAccess: 'off' } });
  const denied = await api('POST', `/api/devices/${deviceId}/remote`, { control: false });
  assert.equal(denied.status, 403);
  await agent.close();
});

test('masofaviy ekran: agent boshlay olmasa, ko‘ruvchiga sabab yetadi', async () => {
  const { deviceId, token } = await enroll('REMOTE-FAIL');
  const agent = await TestAgent.connect(token);
  agent.send({ type: 'hello', agentVersion: '1.0.0', hostname: 'REMOTE-FAIL' });
  const started = await api('POST', `/api/devices/${deviceId}/remote`, {});
  const start = await agent.next('remoteStart');
  const viewer = await RemoteSocket.open(start.sessionId, 'viewer', started.body.viewerTicket);
  await viewer.nextJson();
  agent.send({ type: 'remoteResult', sessionId: start.sessionId, ok: false, message: 'Ekran bloklangan' });
  assert.deepEqual(await viewer.nextJson(), { type: 'end', reason: 'Ekran bloklangan' });
  assert.equal(await viewer.closed, 1000);
  await agent.close();
});

test('audit jurnali amallarni yozadi', async () => {
  const log = await api('GET', '/api/audit?limit=200');
  const actions = log.body.map((e: any) => e.action);
  assert.ok(actions.includes('command.reboot'));
  assert.ok(actions.includes('group.update'));
  assert.ok(actions.includes('device.enroll'));
});
