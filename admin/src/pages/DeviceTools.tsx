import { useEffect, useRef, useState } from 'react';
import { api, type Device, type RecycleReport } from '../api';
import { Dialog, formatSize, timeAgo, useData } from '../ui';

type Mode = 'view' | 'control';

/**
 * Kiosk ekranini real vaqtda ko'rsatadi va (ruxsat bo'lsa) sichqoncha/klaviatura hodisalarini uzatadi.
 * Escape tugmasi ham kioskka ketishi kerak, shuning uchun bu oyna oddiy Dialog emas: faqat «Yopish» bilan yopiladi.
 */
export function RemoteViewer({ device, onClose }: { device: Device; onClose: () => void }) {
  const [mode, setMode] = useState<Mode>('view');
  const [phase, setPhase] = useState<'connecting' | 'live' | 'ended'>('connecting');
  const [message, setMessage] = useState('');
  const [control, setControl] = useState(false);
  const [size, setSize] = useState('');
  const imgRef = useRef<HTMLImageElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const wsRef = useRef<WebSocket | null>(null);
  const lastMove = useRef(0);

  useEffect(() => {
    let cancelled = false;
    let ws: WebSocket | null = null;
    let lastUrl: string | null = null;
    setPhase('connecting');
    setMessage('');
    setControl(false);

    const end = (reason: string) => {
      if (cancelled) return;
      setMessage((m) => m || reason);
      setPhase('ended');
    };

    (async () => {
      try {
        const session = await api<{ sessionId: string; viewerTicket: string }>('POST', `/api/devices/${device.id}/remote`, {
          control: mode === 'control',
        });
        if (cancelled) return;
        const scheme = location.protocol === 'https:' ? 'wss' : 'ws';
        ws = new WebSocket(
          `${scheme}://${location.host}/api/remote/ws?session=${session.sessionId}&role=viewer&ticket=${encodeURIComponent(session.viewerTicket)}`,
        );
        ws.binaryType = 'blob';
        wsRef.current = ws;
        ws.onmessage = (e) => {
          if (typeof e.data === 'string') {
            const msg = JSON.parse(e.data);
            if (msg.type === 'session') setControl(Boolean(msg.control));
            else if (msg.type === 'info') setSize(`${msg.width}×${msg.height}`);
            else if (msg.type === 'end') end(String(msg.reason ?? 'Sessiya yopildi'));
            return;
          }
          const url = URL.createObjectURL(e.data as Blob);
          const img = imgRef.current;
          if (img) img.src = url;
          if (lastUrl) URL.revokeObjectURL(lastUrl);
          lastUrl = url;
          setPhase((p) => (p === 'ended' ? p : 'live'));
        };
        ws.onclose = () => end('Aloqa uzildi');
      } catch (err) {
        end((err as Error).message);
      }
    })();

    return () => {
      cancelled = true;
      wsRef.current = null;
      ws?.close();
      if (lastUrl) URL.revokeObjectURL(lastUrl);
    };
  }, [device.id, mode]);

  useEffect(() => {
    if (phase === 'live' && control) stageRef.current?.focus();
  }, [phase, control]);

  const send = (event: Record<string, unknown>) => {
    const ws = wsRef.current;
    if (control && ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(event));
  };
  const point = (e: { clientX: number; clientY: number }) => {
    const rect = imgRef.current?.getBoundingClientRect();
    if (!rect || rect.width === 0 || rect.height === 0) return null;
    const clamp = (v: number) => Math.min(1, Math.max(0, v));
    return { x: clamp((e.clientX - rect.left) / rect.width), y: clamp((e.clientY - rect.top) / rect.height) };
  };

  const status =
    phase === 'connecting' ? 'Ulanmoqda…'
    : phase === 'ended' ? message || 'Sessiya yopildi'
    : control ? `Boshqaruv yoqilgan${size ? ` · ${size}` : ''}`
    : `Faqat ko‘rish${size ? ` · ${size}` : ''}`;

  return (
    <div className="viewer" role="dialog" aria-modal="true" aria-label={`${device.name} ekrani`}>
      <div className="viewer-bar">
        <strong>{device.name}</strong>
        <div className="segmented" role="group" aria-label="Rejim">
          <button aria-pressed={mode === 'view'} onClick={() => setMode('view')}>Ko‘rish</button>
          <button aria-pressed={mode === 'control'} onClick={() => setMode('control')}>Boshqarish</button>
        </div>
        <span className="grow small" role="status">{status}</span>
        {mode === 'control' && phase === 'live' && !control && (
          <span className="small">Bu guruhda faqat ko‘rishga ruxsat berilgan.</span>
        )}
        <button className="btn" onClick={onClose}>Yopish</button>
      </div>
      <div
        ref={stageRef}
        className="viewer-stage"
        tabIndex={0}
        onKeyDown={(e) => {
          if (!control) return;
          e.preventDefault();
          send({ t: 'key', down: true, vk: e.keyCode });
        }}
        onKeyUp={(e) => {
          if (!control) return;
          e.preventDefault();
          send({ t: 'key', down: false, vk: e.keyCode });
        }}
      >
        {phase === 'ended' && (
          <div className="viewer-note">
            <p>{message || 'Sessiya yopildi'}</p>
            <button className="btn prominent" onClick={() => setMode((m) => (m === 'view' ? 'control' : 'view'))}>
              {mode === 'view' ? 'Boshqarish Rejimida Ulanish' : 'Ko‘rish Rejimida Ulanish'}
            </button>
          </div>
        )}
        {phase === 'connecting' && <div className="viewer-note"><p>Kiosk ekraniga ulanmoqda…</p></div>}
        <img
          ref={imgRef}
          alt={`${device.name} ekrani`}
          draggable={false}
          style={{ display: phase === 'live' ? 'block' : 'none', cursor: control ? 'crosshair' : 'default' }}
          onContextMenu={(e) => e.preventDefault()}
          onMouseMove={(e) => {
            const now = performance.now();
            if (now - lastMove.current < 33) return; // Sekundiga 30 tadan ko'p emas.
            lastMove.current = now;
            const p = point(e);
            if (p) send({ t: 'move', ...p });
          }}
          onMouseDown={(e) => {
            stageRef.current?.focus();
            const p = point(e);
            if (p && e.button <= 2) send({ t: 'down', b: e.button, ...p });
            e.preventDefault();
          }}
          onMouseUp={(e) => {
            const p = point(e);
            if (p && e.button <= 2) send({ t: 'up', b: e.button, ...p });
          }}
          onWheel={(e) => {
            const p = point(e);
            if (p && e.deltaY !== 0) send({ t: 'wheel', dy: e.deltaY > 0 ? -120 : 120, ...p });
          }}
        />
      </div>
    </div>
  );
}

const KIND_LABEL = { deleted: 'O‘chirilgan', replaced: 'Eski versiya' } as const;

/** Kioskdagi korzinka: foydalanuvchi o'chirgan, lekin diskda saqlanayotgan fayllar. */
export function RecycleDialog({ device, onClose }: { device: Device; onClose: () => void }) {
  const report = useData(() => api<RecycleReport>('GET', `/api/devices/${device.id}/recycle`), 3000);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');

  const send = async (type: string, payload: Record<string, unknown>, done: string) => {
    setError('');
    try {
      const res = await api<{ status: string }>('POST', `/api/devices/${device.id}/commands`, { type, payload });
      setNotice(res.status === 'sent' ? done : 'Kompyuter offline: buyruq navbatga qo‘yildi.');
    } catch (err) {
      setError((err as Error).message);
    }
  };

  const data = report.data;
  return (
    <Dialog title={`${device.name}: korzinka`} onClose={onClose} wide>
      <p className="secondary small">
        Foydalanuvchi o‘chirgan fayllar kompyuterning o‘zida, yashirin omborda saqlanadi. Tiklangan fayl avvalgi joyiga qaytadi.
        {data ? ` Jami ${data.totalCount} ta fayl, ${formatSize(data.totalBytes)}.` : ''}
        {data && data.totalCount > data.entries.length ? ` Eng so‘nggi ${data.entries.length} tasi ko‘rsatilgan.` : ''}
      </p>
      {notice && <p className="small status ok" role="status">{notice}</p>}
      {(error || report.error) && <p className="error" role="alert">{error || report.error}</p>}
      <div className="list" style={{ maxHeight: '50vh', overflowY: 'auto' }}>
        {data?.entries.length === 0 && <div className="secondary">Korzinka bo‘sh.</div>}
        {(data?.entries ?? []).map((entry) => (
          <div key={entry.id}>
            <span className="grow" style={{ minWidth: 0 }}>
              <span style={{ display: 'block', overflowWrap: 'anywhere' }}>{entry.name}</span>
              <small className="secondary" style={{ display: 'block', fontSize: 12, overflowWrap: 'anywhere' }}>
                {entry.dir} · {formatSize(entry.size)} · {KIND_LABEL[entry.kind]} · {timeAgo(entry.deletedAt)}
              </small>
            </span>
            <span style={{ whiteSpace: 'nowrap' }}>
              <button className="btn plain small" onClick={() => send('recycleRestore', { entryId: entry.id }, `Tiklash buyrug‘i yuborildi: ${entry.name}`)}>
                Tiklash
              </button>
              <button
                className="btn plain small danger"
                onClick={() => confirm(`«${entry.name}» butunlay o‘chirilsinmi? Qaytarib bo‘lmaydi.`) && send('recyclePurge', { entryId: entry.id }, `Butunlay o‘chirildi: ${entry.name}`)}
              >
                Butunlay O‘chirish
              </button>
            </span>
          </div>
        ))}
      </div>
      <div className="dialog-actions">
        <button
          className="btn"
          disabled={!data || data.totalCount === 0}
          onClick={() => confirm('Korzinkadagi barcha fayllar butunlay o‘chirilsinmi? Qaytarib bo‘lmaydi.') && send('recycleEmpty', {}, 'Korzinka tozalandi.')}
        >
          Korzinkani Tozalash
        </button>
        <button className="btn prominent" onClick={onClose}>Yopish</button>
      </div>
    </Dialog>
  );
}
