import { z } from 'zod';

/** Kiosk oynasida ko'rsatiladigan belgi nomlari (shell ichida chizilgan). */
export const APP_ICONS = ['app', 'cash', 'chart', 'document', 'globe', 'calculator', 'printer', 'folder', 'mail'] as const;

export const AllowedApp = z.object({
  id: z.string().min(1).max(64).regex(/^[a-z0-9-]+$/),
  name: z.string().min(1).max(60),
  description: z.string().max(120).default(''),
  /** .exe ning to'liq yo'li, masalan C:\Program Files\App\app.exe */
  path: z.string().min(3).max(400),
  args: z.string().max(400).default(''),
  icon: z.enum(APP_ICONS).default('app'),
});
export type AllowedApp = z.infer<typeof AllowedApp>;

/** Guruh siyosati. exitPinHash faqat server va agent o'rtasida yuradi, admin API ga chiqmaydi. */
export const PolicyObject = z.object({
  companyName: z.string().max(60).default('Kiosk'),
  allowedApps: z.array(AllowedApp).max(40).default([]),
  /**
   * Himoyalangan papkalardagi o'chirish:
   *  block   - o'chirish (va nomini o'zgartirish) NTFS darajasida taqiqlanadi;
   *  recycle - foydalanuvchi o'chiradi, lekin fayl yashirin omborda (korzinka) qoladi va tiklanishi mumkin;
   *  off     - cheklov yo'q.
   */
  deleteMode: z.enum(['off', 'block', 'recycle']).default('block'),
  protectedPaths: z.array(z.string().min(3).max(400)).max(20).default([]),
  /** Korzinkadagi fayllar shuncha kundan keyin butunlay o'chiriladi. */
  recycleDays: z.number().int().min(1).max(365).default(30),
  /** Korzinka shu hajmdan oshsa, eng eski fayllar o'chiriladi. */
  recycleMaxGb: z.number().min(1).max(500).default(10),
  /** Ro'yxatda yo'q dasturlar kiosk sessiyasida avtomatik to'xtatiladi. */
  enforceProcessWhitelist: z.boolean().default(true),
  /** Ko'rsatilmaydigan, lekin ishlashiga ruxsat berilgan qo'shimcha .exe yo'llari yoki papkalar. */
  extraAllowedPaths: z.array(z.string().min(3).max(400)).max(40).default([]),
  /** Task Manager, cmd, regedit, Win tugmalari va h.k. ni o'chirish. */
  hardening: z.boolean().default(true),
  autoUpdate: z.boolean().default(true),
  /** Masofadan ekran: off - yopiq, view - faqat ko'rish, control - ko'rish va boshqarish. */
  remoteAccess: z.enum(['off', 'view', 'control']).default('control'),
  exitPinHash: z.string().nullable().default(null),
});

/** Eski siyosatlarda deleteMode o'rnida blockDelete (boolean) bo'lgan. */
function migrateLegacy(value: unknown): unknown {
  if (value && typeof value === 'object' && !('deleteMode' in value) && 'blockDelete' in value) {
    return { ...value, deleteMode: (value as { blockDelete: unknown }).blockDelete === false ? 'off' : 'block' };
  }
  return value;
}

export const Policy = z.preprocess(migrateLegacy, PolicyObject);
export type Policy = z.infer<typeof PolicyObject>;

export function defaultPolicy(): Policy {
  return PolicyObject.parse({});
}

/** Agent bajaradigan buyruqlarning yopiq ro'yxati. Ixtiyoriy shell buyrug'i yo'q. */
const EntryId = z.object({ entryId: z.string().min(1).max(64).regex(/^[A-Za-z0-9-]+$/) });
export const CommandPayloads = {
  reboot: z.object({ delaySec: z.number().int().min(0).max(3600).default(60) }),
  shutdown: z.object({ delaySec: z.number().int().min(0).max(3600).default(60) }),
  cancelShutdown: z.object({}),
  lock: z.object({}),
  logoff: z.object({}),
  restartShell: z.object({}),
  message: z.object({ text: z.string().min(1).max(500) }),
  killApp: z.object({ appId: z.string().min(1).max(64) }),
  updateNow: z.object({}),
  recycleRestore: EntryId,
  recyclePurge: EntryId,
  recycleEmpty: z.object({}),
} as const;
export type CommandType = keyof typeof CommandPayloads;
export const COMMAND_TYPES = Object.keys(CommandPayloads) as CommandType[];

/** Buyruq shu vaqt ichida yetkazilmasa, bekor bo'ladi (oflayn kompyuter kutilmaganda o'chib qolmasligi uchun). */
export const DEFAULT_TTL_SEC: Record<CommandType, number> = {
  reboot: 600,
  shutdown: 600,
  cancelShutdown: 600,
  lock: 600,
  logoff: 600,
  restartShell: 600,
  message: 3600,
  killApp: 600,
  updateNow: 86_400,
  recycleRestore: 3600,
  recyclePurge: 3600,
  recycleEmpty: 600,
};

export function parseCommand(type: string, payload: unknown): { type: CommandType; payload: Record<string, unknown> } {
  if (!COMMAND_TYPES.includes(type as CommandType)) {
    throw new z.ZodError([{ code: 'custom', path: ['type'], message: `Noma'lum buyruq: ${type}` }]);
  }
  const t = type as CommandType;
  return { type: t, payload: CommandPayloads[t].parse(payload ?? {}) as Record<string, unknown> };
}

/** Korzinkadagi bitta fayl (agent yuboradi, admin panel ko'rsatadi). */
export const RecycleEntry = z.object({
  id: z.string().min(1).max(64),
  name: z.string().max(260),
  dir: z.string().max(400),
  size: z.number().nonnegative(),
  deletedAt: z.string().max(40),
  /** deleted - foydalanuvchi o'chirgan; replaced - ustidan yangi fayl yozilgan (eski versiya). */
  kind: z.enum(['deleted', 'replaced']),
});
export const RecycleReport = z.object({
  totalCount: z.number().int().nonnegative(),
  totalBytes: z.number().nonnegative(),
  entries: z.array(RecycleEntry).max(300),
});
export type RecycleReport = z.infer<typeof RecycleReport>;

/** Agent -> server xabarlari. */
export const AgentMessage = z.discriminatedUnion('type', [
  z.object({
    type: z.literal('hello'),
    agentVersion: z.string().max(32),
    hostname: z.string().max(100),
    os: z.string().max(100).default(''),
  }),
  z.object({
    type: z.literal('heartbeat'),
    status: z.object({
      state: z.enum(['ok', 'locked', 'updating', 'no-session', 'maintenance']).default('ok'),
      currentApp: z.string().max(100).default(''),
      uptimeSec: z.number().nonnegative().default(0),
      diskFreeGb: z.number().nonnegative().default(0),
      ip: z.string().max(64).default(''),
      policyVersion: z.number().int().default(0),
    }),
  }),
  z.object({
    type: z.literal('commandResult'),
    id: z.string().uuid(),
    ok: z.boolean(),
    message: z.string().max(500).default(''),
  }),
  z.object({ type: z.literal('helpRequest') }),
  z.object({ type: z.literal('recycleReport'), report: RecycleReport }),
  /** Agent masofaviy sessiyani boshlay olmaganda (kiosk sessiyasi yo'q, siyosat taqiqlagan va h.k.). */
  z.object({
    type: z.literal('remoteResult'),
    sessionId: z.string().uuid(),
    ok: z.boolean(),
    message: z.string().max(300).default(''),
  }),
]);
export type AgentMessage = z.infer<typeof AgentMessage>;

/** Server -> agent xabarlari. */
export type ServerMessage =
  | { type: 'policy'; version: number; deviceName: string; policy: Policy }
  | { type: 'command'; id: string; command: CommandType; payload: Record<string, unknown>; expiresAt: string }
  | { type: 'updateAvailable' }
  | { type: 'remoteStart'; sessionId: string; ticket: string; control: boolean }
  | { type: 'remoteStop'; sessionId: string };

/** Admin (ko'ruvchi) -> kiosk: sichqoncha va klaviatura hodisalari. Koordinatalar 0..1 oralig'ida. */
const Unit = z.number().min(0).max(1);
export const RemoteInput = z.discriminatedUnion('t', [
  z.object({ t: z.literal('move'), x: Unit, y: Unit }),
  z.object({ t: z.literal('down'), b: z.number().int().min(0).max(2), x: Unit, y: Unit }),
  z.object({ t: z.literal('up'), b: z.number().int().min(0).max(2), x: Unit, y: Unit }),
  z.object({ t: z.literal('wheel'), dy: z.number().int().min(-1200).max(1200), x: Unit, y: Unit }),
  /** vk: Windows virtual-key kodi. */
  z.object({ t: z.literal('key'), down: z.boolean(), vk: z.number().int().min(1).max(254) }),
]);
export type RemoteInput = z.infer<typeof RemoteInput>;
