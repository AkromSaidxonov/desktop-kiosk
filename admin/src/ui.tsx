import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import type { DeviceState } from './api';

/** Modal oyna: Escape bilan yopiladi, fokus ichkariga o'tadi. */
export function Dialog({
  title,
  children,
  onClose,
  wide,
}: {
  title: string;
  children: ReactNode;
  onClose: () => void;
  wide?: boolean;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;
  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    ref.current?.querySelector<HTMLElement>('input, textarea, select, button')?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') closeRef.current();
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
      previous?.focus();
    };
  }, []);
  return (
    <div className="backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div ref={ref} className={`dialog${wide ? ' wide' : ''}`} role="dialog" aria-modal="true" aria-label={title}>
        <h2>{title}</h2>
        {children}
      </div>
    </div>
  );
}

const STATE_VIEW: Record<DeviceState, { label: string; tone: string; shape: 'dot' | 'ring' | 'lock' | 'spin' }> = {
  ok: { label: 'Online', tone: 'ok', shape: 'dot' },
  locked: { label: 'Bloklangan', tone: 'bad', shape: 'lock' },
  updating: { label: 'Yangilanmoqda', tone: 'warn', shape: 'spin' },
  'no-session': { label: 'Foydalanuvchi kirmagan', tone: 'warn', shape: 'ring' },
  maintenance: { label: 'Xizmat rejimi', tone: 'warn', shape: 'ring' },
  offline: { label: 'Offline', tone: 'off', shape: 'ring' },
};

/** Holat faqat rang bilan emas: shakl va matn ham farq qiladi. */
export function StateBadge({ state }: { state: DeviceState }) {
  const v = STATE_VIEW[state] ?? STATE_VIEW.offline;
  return (
    <span className={`status ${v.tone}`}>
      {v.shape === 'dot' && (
        <svg aria-hidden="true" width="10" height="10" viewBox="0 0 10 10">
          <circle cx="5" cy="5" r="5" fill="currentColor" />
        </svg>
      )}
      {v.shape === 'ring' && (
        <svg aria-hidden="true" width="10" height="10" viewBox="0 0 10 10">
          <circle cx="5" cy="5" r="4" fill="none" stroke="currentColor" strokeWidth="2" />
        </svg>
      )}
      {v.shape === 'lock' && (
        <svg aria-hidden="true" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round">
          <rect x="5" y="11" width="14" height="10" rx="2" />
          <path d="M8 11V8a4 4 0 0 1 8 0v3" />
        </svg>
      )}
      {v.shape === 'spin' && (
        <svg aria-hidden="true" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round">
          <path d="M20 12a8 8 0 1 1-2.3-5.6" />
          <path d="M20 3v5h-5" />
        </svg>
      )}
      {v.label}
    </span>
  );
}

/** Ma'lumotni yuklaydi va (intervalMs berilsa) davriy yangilaydi. */
export function useData<T>(load: () => Promise<T>, intervalMs?: number) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState('');
  const loadRef = useRef(load);
  loadRef.current = load;

  const reload = useCallback(async () => {
    try {
      setData(await loadRef.current());
      setError('');
    } catch (err) {
      setError((err as Error).message);
    }
  }, []);

  useEffect(() => {
    void reload();
    if (!intervalMs) return;
    const timer = setInterval(() => {
      if (!document.hidden) void reload();
    }, intervalMs);
    return () => clearInterval(timer);
  }, [reload, intervalMs]);

  return { data, error, reload };
}

export function timeAgo(iso: string | null): string {
  if (!iso) return 'Hech qachon';
  const sec = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
  if (sec < 45) return 'Hozir';
  if (sec < 3600) return `${Math.round(sec / 60)} daqiqa oldin`;
  if (sec < 86_400) return `${Math.round(sec / 3600)} soat oldin`;
  return formatDateTime(iso);
}

export function formatDateTime(iso: string): string {
  const d = new Date(iso);
  const p = (n: number) => String(n).padStart(2, '0');
  return `${p(d.getDate())}.${p(d.getMonth() + 1)}.${d.getFullYear()} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

export function formatUptime(sec: number): string {
  const d = Math.floor(sec / 86_400);
  const h = Math.floor((sec % 86_400) / 3600);
  const m = Math.floor((sec % 3600) / 60);
  if (d > 0) return `${d} kun ${h} soat`;
  if (h > 0) return `${h} soat ${m} daqiqa`;
  return `${m} daqiqa`;
}

export function formatSize(bytes: number): string {
  if (bytes >= 1_048_576) return `${(bytes / 1_048_576).toFixed(1)} MB`;
  return `${Math.max(1, Math.round(bytes / 1024))} KB`;
}
