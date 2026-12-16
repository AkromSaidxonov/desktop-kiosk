import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { api, type Device, type EnrollmentKey, type Group } from '../api';
import { Icon } from '../icons';
import { Dialog, StateBadge, formatDateTime, timeAgo, useData } from '../ui';
import { DevicePage } from './DevicePage';

/** Kompyuterlar ro'yxati. Qatorga bosilganda shu kompyuterning sahifasi ochiladi. */
export function Devices({ id }: { id: string | null }) {
  return id ? <DevicePage id={id} /> : <DeviceList />;
}

function DeviceList() {
  const devices = useData(() => api<Device[]>('GET', '/api/devices'), 4000);
  const keys = useData(() => api<EnrollmentKey[]>('GET', '/api/enrollment-keys'), 4000);
  const groups = useData(() => api<Group[]>('GET', '/api/groups'));
  const [filter, setFilter] = useState<'all' | 'online' | 'offline'>('all');
  const [query, setQuery] = useState('');
  const [adding, setAdding] = useState(false);

  const all = devices.data ?? [];
  const pending = (keys.data ?? []).filter((k) => k.pending);
  const visible = useMemo(() => {
    const q = query.trim().toLowerCase();
    return all.filter(
      (d) =>
        (filter === 'all' || (filter === 'online' ? d.online : !d.online)) &&
        (!q || `${d.name} ${d.location} ${d.hostname} ${d.groupName}`.toLowerCase().includes(q)),
    );
  }, [all, filter, query]);

  const counts = {
    online: all.filter((d) => d.state === 'ok').length,
    offline: all.filter((d) => !d.online).length,
    other: all.filter((d) => d.online && d.state !== 'ok').length,
  };
  const open = (d: Device) => {
    location.hash = `devices/${d.id}`;
  };

  return (
    <section className="main">
      <div className="row">
        <h1 className="grow">Kompyuterlar</h1>
        <label className="search">
          <Icon name="search" size={16} />
          <input type="search" aria-label="Kompyuter qidirish" placeholder="Qidirish" value={query} onChange={(e) => setQuery(e.target.value)} />
        </label>
        <button className="btn prominent" onClick={() => setAdding(true)}>
          Kompyuter Qo‘shish
        </button>
      </div>

      <div className="row">
        <div className="segmented" role="group" aria-label="Holat bo‘yicha filtr">
          {(['all', 'online', 'offline'] as const).map((f) => (
            <button key={f} aria-pressed={filter === f} onClick={() => setFilter(f)}>
              {f === 'all' ? 'Hammasi' : f === 'online' ? 'Online' : 'Offline'}
            </button>
          ))}
        </div>
        <span className="secondary small">
          {all.length} ta kompyuter: {counts.online} online, {counts.other} boshqa holatda, {counts.offline} offline
          {pending.length > 0 ? `, ${pending.length} ta ulanishi kutilmoqda` : ''}
        </span>
      </div>

      {devices.error && <p className="error" role="alert">{devices.error}</p>}

      <div className="table-wrap">
        {devices.data && visible.length === 0 && pending.length === 0 ? (
          <p className="empty">
            {all.length === 0
              ? 'Hali kompyuter qo‘shilmagan. «Kompyuter Qo‘shish» orqali o‘rnatish kalitini oling.'
              : 'Bu shartga mos kompyuter topilmadi.'}
          </p>
        ) : (
          <table>
            <thead>
              <tr>
                <th scope="col">Kompyuter</th>
                <th scope="col">Holat</th>
                <th scope="col">Guruh</th>
                <th scope="col">Versiya</th>
                <th scope="col">Joriy dastur</th>
                <th scope="col">Oxirgi aloqa</th>
              </tr>
            </thead>
            <tbody>
              {filter !== 'online' &&
                pending.map((k) => (
                  <tr key={k.id} className="pending">
                    <th scope="row">
                      {k.note || 'Yangi kompyuter'}
                      <small>O‘rnatuvchi ishga tushirilishi kutilmoqda</small>
                    </th>
                    <td><span className="status warn"><Icon name="clock" size={14} /> Kutilmoqda</span></td>
                    <td>{k.groupName}</td>
                    <td className="secondary" colSpan={2}>
                      {k.expiresAt ? `Kalit ${formatDateTime(k.expiresAt)} gacha amal qiladi` : 'Kalit muddatsiz'}
                    </td>
                    <td>
                      <button
                        className="btn plain small danger"
                        onClick={async () => {
                          if (!confirm('Kalit bekor qilinsinmi? U bilan endi kompyuter qo‘shib bo‘lmaydi.')) return;
                          await api('DELETE', `/api/enrollment-keys/${k.id}`);
                          void keys.reload();
                        }}
                      >
                        Bekor Qilish
                      </button>
                    </td>
                  </tr>
                ))}
              {visible.map((d) => (
                <tr
                  key={d.id}
                  className="clickable"
                  tabIndex={0}
                  onClick={() => open(d)}
                  onKeyDown={(e) => (e.key === 'Enter' || e.key === ' ') && open(d)}
                >
                  <th scope="row">
                    {d.name}
                    <small>{d.location || d.hostname}</small>
                  </th>
                  <td>
                    <StateBadge state={d.state} />
                    {d.helpRequestedAt && <span className="status warn small"> · Yordam so‘ralgan</span>}
                    {d.unreadChat > 0 && <span className="status bad small"> · {d.unreadChat} ta yangi xabar</span>}
                  </td>
                  <td>{d.groupName}</td>
                  <td>{d.agentVersion || 'Noma’lum'}</td>
                  <td className={d.currentApp ? '' : 'secondary'}>{d.currentApp || 'Yo‘q'}</td>
                  <td className="secondary">{d.online ? 'Hozir' : timeAgo(d.lastSeenAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>

      {adding && (
        <AddDialog
          groups={groups.data ?? []}
          onCreated={() => void keys.reload()}
          onClose={() => {
            setAdding(false);
            void keys.reload();
          }}
        />
      )}
    </section>
  );
}

/**
 * Kalit yaratilgach, ro'yxatda «Kutilmoqda» qatori paydo bo'ladi va kompyuter ulanguncha turadi.
 * Kalitning o'zi faqat shu oynada ko'rinadi (serverda uning xeshi saqlanadi), shuning uchun oyna
 * kompyuter ulanganini ham o'zi kuzatadi.
 */
function AddDialog({ groups, onClose, onCreated }: { groups: Group[]; onClose: () => void; onCreated: () => void }) {
  const [groupId, setGroupId] = useState(groups.find((g) => g.isDefault)?.id ?? groups[0]?.id ?? '');
  const [note, setNote] = useState('');
  const [created, setCreated] = useState<{ id: string; key: string } | null>(null);
  const [joined, setJoined] = useState(false);
  const [copied, setCopied] = useState(false);
  const [error, setError] = useState('');
  useEffect(() => {
    if (!groupId && groups[0]) setGroupId(groups.find((g) => g.isDefault)?.id ?? groups[0].id);
  }, [groups, groupId]);

  // Kalit ishlatilganini (kompyuter ulanganini) kuzatamiz.
  useEffect(() => {
    if (!created || joined) return;
    const timer = setInterval(async () => {
      try {
        const list = await api<EnrollmentKey[]>('GET', '/api/enrollment-keys');
        if ((list.find((k) => k.id === created.id)?.usedCount ?? 0) > 0) setJoined(true);
      } catch {
        // Keyingi urinishda qayta tekshiriladi.
      }
    }, 3000);
    return () => clearInterval(timer);
  }, [created, joined]);

  const create = async (e: FormEvent) => {
    e.preventDefault();
    try {
      const res = await api<{ id: string; key: string }>('POST', '/api/enrollment-keys', { groupId, note: note.trim(), expiresInDays: 7 });
      setCreated(res);
      onCreated();
    } catch (err) {
      setError((err as Error).message);
    }
  };
  const copy = (text: string) => {
    void navigator.clipboard?.writeText(text);
    setCopied(true);
  };

  return (
    <Dialog title="Kompyuter qo‘shish" onClose={onClose} wide>
      {!created ? (
        <form onSubmit={create} style={{ display: 'contents' }}>
          <p className="secondary small">
            O‘rnatish kaliti yaratiladi va ro‘yxatda «Kutilmoqda» qatori paydo bo‘ladi. Kompyuter ulangach, qator o‘rniga o‘sha kompyuter chiqadi.
          </p>
          <label className="field"><span>Nomi yoki izoh</span><input value={note} maxLength={120} placeholder="Masalan: Kassa zali, 3-kompyuter" onChange={(e) => setNote(e.target.value)} /></label>
          <label className="field">
            <span>Guruh</span>
            <select value={groupId} onChange={(e) => setGroupId(e.target.value)} required>
              {groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
            </select>
          </label>
          {error && <p className="error" role="alert">{error}</p>}
          <div className="dialog-actions">
            <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
            <button className="btn prominent" disabled={!groupId}>Kalit Yaratish</button>
          </div>
        </form>
      ) : (
        <>
          {joined ? (
            <p className="status ok" role="status"><Icon name="check" /> Kompyuter ulandi. U ro‘yxatda paydo bo‘ldi.</p>
          ) : (
            <p className="status warn" role="status"><Icon name="clock" /> Kompyuter ulanishi kutilmoqda…</p>
          )}
          <p className="secondary small">
            Kiosk kompyuterida <strong>kiosk-setup</strong> o‘rnatuvchisini ishga tushiring va quyidagi ikki qiymatni kiriting.
            Kalit faqat shu oynada ko‘rinadi: oynani yopsangiz, «Kutilmoqda» qatori qoladi, lekin kalitni qayta ko‘rib bo‘lmaydi.
          </p>
          <label className="field"><span>Server manzili</span><input className="mono" readOnly value={location.origin} onFocus={(e) => e.target.select()} /></label>
          <label className="field"><span>O‘rnatish kaliti</span><input className="mono" readOnly value={created.key} onFocus={(e) => e.target.select()} /></label>
          <div className="dialog-actions">
            <button className="btn" onClick={() => copy(created.key)}>{copied ? 'Nusxa Olindi' : 'Kalitdan Nusxa Olish'}</button>
            <button className="btn prominent" onClick={onClose}>{joined ? 'Tayyor' : 'Yopish'}</button>
          </div>
        </>
      )}
    </Dialog>
  );
}
