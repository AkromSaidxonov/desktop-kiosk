const TOKEN_KEY = 'kiosk-admin-token';

export function getToken(): string | null {
  return localStorage.getItem(TOKEN_KEY);
}
export function setToken(token: string | null): void {
  if (token) localStorage.setItem(TOKEN_KEY, token);
  else localStorage.removeItem(TOKEN_KEY);
}

/** 401 kelganda App login oynasiga qaytishi uchun. */
export const authEvents = new EventTarget();

export async function api<T = unknown>(method: string, url: string, body?: unknown): Promise<T> {
  const isForm = body instanceof FormData;
  const headers: Record<string, string> = {};
  const token = getToken();
  if (token) headers.authorization = `Bearer ${token}`;
  if (body !== undefined && !isForm) headers['content-type'] = 'application/json';

  let res: Response;
  try {
    res = await fetch(url, {
      method,
      headers,
      body: body === undefined ? undefined : isForm ? (body as FormData) : JSON.stringify(body),
    });
  } catch {
    throw new Error('Serverga ulanib bo‘lmadi. Tarmoqni tekshiring.');
  }
  if (res.status === 401 && url !== '/api/auth/login') {
    setToken(null);
    authEvents.dispatchEvent(new Event('logout'));
  }
  const text = await res.text();
  const data = text ? JSON.parse(text) : null;
  if (!res.ok) throw new Error(data?.error ?? `Xatolik (${res.status})`);
  return data as T;
}

export type DeviceState = 'ok' | 'locked' | 'updating' | 'no-session' | 'maintenance' | 'offline';

export interface Device {
  id: string;
  name: string;
  location: string;
  groupId: string;
  groupName: string;
  hostname: string;
  os: string;
  agentVersion: string;
  online: boolean;
  state: DeviceState;
  currentApp: string;
  uptimeSec: number;
  diskFreeGb: number;
  ip: string;
  policyCurrent: boolean;
  recycleCount: number;
  unreadChat: number;
  helpRequestedAt: string | null;
  lastSeenAt: string | null;
}

export const APP_ICONS = ['app', 'cash', 'chart', 'document', 'globe', 'calculator', 'printer', 'folder', 'mail', 'table', 'slides', 'chat'] as const;
export type AppIcon = (typeof APP_ICONS)[number];

export interface AllowedApp {
  id: string;
  name: string;
  description: string;
  path: string;
  args: string;
  icon: AppIcon;
}

export interface Policy {
  companyName: string;
  logo: string | null;
  shellMode: 'kiosk' | 'desktop';
  allowWallpaper: boolean;
  allowedApps: AllowedApp[];
  deleteMode: 'off' | 'block' | 'recycle';
  protectedPaths: string[];
  recycleDays: number;
  recycleMaxGb: number;
  enforceProcessWhitelist: boolean;
  extraAllowedPaths: string[];
  hardening: boolean;
  autoUpdate: boolean;
  remoteAccess: 'off' | 'view' | 'control';
  hasExitPin?: boolean;
}

export interface InstalledApp {
  name: string;
  path: string;
}

export interface DeviceApps {
  groupApps: AllowedApp[];
  deviceApps: AllowedApp[];
  installed: InstalledApp[];
  installedAt: string | null;
}

export interface ChatMessage {
  id: number;
  from: 'admin' | 'device';
  author: string;
  text: string;
  at: string;
}

export interface FsEntry {
  name: string;
  dir: boolean;
  size: number;
  modified: string;
}

export interface FsListing {
  path: string;
  truncated: boolean;
  entries: FsEntry[];
}

export interface EnrollmentKey {
  id: string;
  note: string;
  groupId: string;
  groupName: string;
  expiresAt: string | null;
  usedCount: number;
  pending: boolean;
  createdAt: string;
}

export interface RecycleEntry {
  id: string;
  name: string;
  dir: string;
  size: number;
  deletedAt: string;
  kind: 'deleted' | 'replaced';
}

export interface RecycleReport {
  totalCount: number;
  totalBytes: number;
  entries: RecycleEntry[];
  updatedAt: string | null;
}

export interface Group {
  id: string;
  name: string;
  channel: 'stable' | 'test';
  isDefault: boolean;
  policyVersion: number;
  deviceCount: number;
  policy: Policy;
}

export interface Command {
  id: string;
  type: string;
  payload: Record<string, unknown>;
  status: 'queued' | 'sent' | 'done' | 'failed' | 'expired';
  result: string;
  createdBy: string;
  createdAt: string;
}

export interface Release {
  id: string;
  version: string;
  channel: 'stable' | 'test';
  size: number;
  sha256: string;
  signed: boolean;
  notes: string;
  createdAt: string;
}

export interface Schedule {
  id: string;
  name: string;
  groupId: string;
  groupName: string;
  type: string;
  payload: Record<string, unknown>;
  timeOfDay: string;
  days: number[];
  enabled: boolean;
  lastRunDate: string | null;
}

export interface AuditEntry {
  id: number;
  actor: string;
  action: string;
  target: string;
  details: Record<string, unknown>;
  createdAt: string;
}

export const COMMAND_LABELS: Record<string, string> = {
  reboot: 'Qayta yuklash',
  shutdown: 'O‘chirish',
  cancelShutdown: 'O‘chirishni bekor qilish',
  lock: 'Ekranni bloklash',
  logoff: 'Foydalanuvchini chiqarish',
  restartShell: 'Kioskni qayta ishga tushirish',
  message: 'Xabar',
  killApp: 'Dasturni yopish',
  updateNow: 'Hozir yangilash',
  recycleRestore: 'Korzinkadan tiklash',
  recyclePurge: 'Korzinkadan butunlay o‘chirish',
  recycleEmpty: 'Korzinkani tozalash',
};

export const STATUS_LABELS: Record<Command['status'], string> = {
  queued: 'Navbatda',
  sent: 'Yuborildi',
  done: 'Bajarildi',
  failed: 'Xato',
  expired: 'Muddati o‘tdi',
};
