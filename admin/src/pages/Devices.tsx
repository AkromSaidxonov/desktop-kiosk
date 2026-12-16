import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { api, COMMAND_LABELS, STATUS_LABELS, type Command, type Device, type Group } from '../api';
import { Icon } from '../icons';
import { Dialog, StateBadge, formatUptime, timeAgo, useData } from '../ui';
import { RecycleDialog, RemoteViewer } from './DeviceTools';

type PowerType = 'reboot' | 'shutdown' | 'logoff';
type DialogState =
  | { kind: 'remote' }
  | { kind: 'recycle' }
  | { kind: 'power'; type: PowerType }
  | { kind: 'message' }
  | { kind: 'edit' }
  | { kind: 'delete' }
  | { kind: 'add' }
  | null;

const POWER_TEXT: Record<PowerType, { title: (n: string) => string; body: string; action: string }> = {
  reboot: {
    title: (n) => `${n} qayta yuklansinmi?`,
    body: 'Saqlanmagan ish yo‘qolishi mumkin.',
    action: 'Qayta Yuklash',
  },
  shutdown: {
    title: (n) => `${n} o‘chirilsinmi?`,
    body: 'Kompyuterni masofadan qayta yoqib bo‘lmaydi. Saqlanmagan ish yo‘qolishi mumkin.',
    action: 'O‘chirish',
  },
  logoff: {
    title: (n) => `${n} foydalanuvchisi chiqarilsinmi?`,
    body: 'Ochiq dasturlar yopiladi. Saqlanmagan ish yo‘qolishi mumkin.',
    action: 'Chiqarish',
  },
};

export function Devices() {
  const devices = useData(() => api<Device[]>('GET', '/api/devices'), 4000);
  const groups = useData(() => api<Group[]>('GET', '/api/groups'));
  const [filter, setFilter] = useState<'all' | 'online' | 'offline'>('all');
  const [query, setQuery] = useState('');
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [dialog, setDialog] = useState<DialogState>(null);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');

  const all = devices.data ?? [];
  const visible = useMemo(() => {
    const q = query.trim().toLowerCase();
    return all.filter(
      (d) =>
        (filter === 'all' || (filter === 'online' ? d.online : !d.online)) &&
        (!q || `${d.name} ${d.location} ${d.hostname} ${d.groupName}`.toLowerCase().includes(q)),
    );
  }, [all, filter, query]);
  const selected = all.find((d) => d.id === selectedId) ?? visible[0] ?? null;

  const history = useData(
    () => (selected ? api<Command[]>('GET', `/api/devices/${selected.id}/commands`) : Promise.resolve([])),
    4000,
  );
  useEffect(() => {
    setNotice('');
    setError('');
    void history.reload();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selected?.id]);

  const send = async (type: string, payload: Record<string, unknown> = {}) => {
    if (!selected) return;
    setError('');
    try {
      const res = await api<{ status: string }>('POST', `/api/devices/${selected.id}/commands`, { type, payload });
      setNotice(
        res.status === 'sent'
          ? `Buyruq yuborildi: ${COMMAND_LABELS[type] ?? type}.`
          : 'Kompyuter offline. Buyruq navbatga qo‘yildi; belgilangan muddatda ulanmasa, bekor bo‘ladi.',
      );
      void history.reload();
    } catch (err) {
      setError((err as Error).message);
    }
  };

  const counts = {
    online: all.filter((d) => d.state === 'ok').length,
    offline: all.filter((d) => !d.online).length,
    other: all.filter((d) => d.online && d.state !== 'ok').length,
  };

  return (
    <>
      <section className="main">
        <div className="row">
          <h1 className="grow">Kompyuterlar</h1>
          <label className="search">
            <Icon name="search" size={16} />
            <input type="search" aria-label="Kompyuter qidirish" placeholder="Qidirish" value={query} onChange={(e) => setQuery(e.target.value)} />
          </label>
          <button className="btn prominent" onClick={() => setDialog({ kind: 'add' })}>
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
          </span>
        </div>

        {devices.error && <p className="error" role="alert">{devices.error}</p>}

        <div className="table-wrap">
          {devices.data && visible.length === 0 ? (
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
                {visible.map((d) => (
                  <tr
                    key={d.id}
                    className="clickable"
                    aria-selected={selected?.id === d.id}
                    tabIndex={0}
                    onClick={() => setSelectedId(d.id)}
                    onKeyDown={(e) => (e.key === 'Enter' || e.key === ' ') && setSelectedId(d.id)}
                  >
                    <th scope="row">
                      {d.name}
                      <small>{d.location || d.hostname}</small>
                    </th>
                    <td>
                      <StateBadge state={d.state} />
                      {d.helpRequestedAt && <span className="status warn small"> · Yordam so‘ralgan</span>}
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
      </section>

      {selected && (
        <aside className="inspector" aria-label="Tanlangan kompyuter">
          <div className="card">
            <div className="row between">
              <h2>{selected.name}</h2>
              <span className="small"><StateBadge state={selected.state} /></span>
            </div>
            <p className="secondary small">{selected.location || 'Joylashuv kiritilmagan'}</p>
            <dl className="kv">
              <div><dt>IP manzil</dt><dd>{selected.ip || 'Noma’lum'}</dd></div>
              <div><dt>Windows</dt><dd>{selected.os || 'Noma’lum'}</dd></div>
              <div><dt>Kiosk versiyasi</dt><dd>{selected.agentVersion || 'Noma’lum'}</dd></div>
              <div><dt>Ishlash vaqti</dt><dd>{selected.online ? formatUptime(selected.uptimeSec) : 'Offline'}</dd></div>
              <div><dt>Bo‘sh joy</dt><dd>{selected.online ? `${selected.diskFreeGb.toFixed(0)} GB` : 'Noma’lum'}</dd></div>
              <div><dt>Siyosat</dt><dd>{selected.policyCurrent ? 'Yangilangan' : 'Hali qo‘llanmagan'}</dd></div>
            </dl>
            <div className="row" style={{ marginTop: 12 }}>
              <button className="btn small" onClick={() => setDialog({ kind: 'edit' })}>Tahrirlash</button>
              <button className="btn plain small danger" onClick={() => setDialog({ kind: 'delete' })}>Ro‘yxatdan Chiqarish</button>
            </div>
          </div>

          {selected.helpRequestedAt && (
            <div className="banner" role="status">
              <Icon name="help" />
              <span className="grow">Foydalanuvchi yordam so‘ragan: {timeAgo(selected.helpRequestedAt)}.</span>
              <button
                className="btn small"
                onClick={async () => {
                  await api('POST', `/api/devices/${selected.id}/help/clear`);
                  void devices.reload();
                }}
              >
                Ko‘rildi
              </button>
            </div>
          )}
          {notice && (
            <div className="card small row" role="status" style={{ padding: '12px 16px', flexWrap: 'nowrap' }}>
              <span className="status ok"><Icon name="check" /></span>
              <span>{notice}</span>
            </div>
          )}
          {error && <p className="error" role="alert">{error}</p>}

          <div>
            <h3>Buyruqlar</h3>
            <div className="list">
              <button disabled={!selected.online} onClick={() => setDialog({ kind: 'remote' })}><Icon name="screen" />Ekranni Ko‘rish va Boshqarish…</button>
              <button onClick={() => setDialog({ kind: 'recycle' })}><Icon name="trash" />Korzinka ({selected.recycleCount})…</button>
              <button onClick={() => send('lock')}><Icon name="lock" />Ekranni Bloklash</button>
              <button onClick={() => setDialog({ kind: 'power', type: 'reboot' })}><Icon name="refresh" />Qayta Yuklash…</button>
              <button onClick={() => send('restartShell')}><Icon name="restart" />Kioskni Qayta Ishga Tushirish</button>
              <button onClick={() => setDialog({ kind: 'message' })}><Icon name="message" />Xabar Yuborish…</button>
              <button onClick={() => send('updateNow')}><Icon name="download" />Hozir Yangilash</button>
              <button onClick={() => setDialog({ kind: 'power', type: 'logoff' })}><Icon name="logout" />Foydalanuvchini Chiqarish…</button>
              <button onClick={() => send('cancelShutdown')}><Icon name="cancel" />O‘chirishni Bekor Qilish</button>
              <button className="danger" onClick={() => setDialog({ kind: 'power', type: 'shutdown' })}><Icon name="power" />O‘chirish…</button>
            </div>
          </div>

          <div>
            <h3>So‘nggi buyruqlar</h3>
            <div className="list">
              {(history.data ?? []).slice(0, 6).map((c) => (
                <div key={c.id}>
                  <span>
                    {COMMAND_LABELS[c.type] ?? c.type}
                    <small className="secondary" style={{ display: 'block', fontSize: 12 }}>
                      {timeAgo(c.createdAt)} · {c.createdBy}
                      {c.status === 'failed' && c.result ? ` · ${c.result}` : ''}
                    </small>
                  </span>
                  <span className={c.status === 'failed' ? 'status bad' : 'secondary'}>{STATUS_LABELS[c.status]}</span>
                </div>
              ))}
              {history.data?.length === 0 && <div className="secondary">Hali buyruq yuborilmagan.</div>}
            </div>
          </div>
        </aside>
      )}

      {dialog?.kind === 'remote' && selected && <RemoteViewer device={selected} onClose={() => setDialog(null)} />}
      {dialog?.kind === 'recycle' && selected && <RecycleDialog device={selected} onClose={() => setDialog(null)} />}
      {dialog?.kind === 'power' && selected && (
        <PowerDialog
          device={selected}
          type={dialog.type}
          onClose={() => setDialog(null)}
          onConfirm={(delaySec) => {
            setDialog(null);
            void send(dialog.type, dialog.type === 'logoff' ? {} : { delaySec });
          }}
        />
      )}
      {dialog?.kind === 'message' && selected && (
        <MessageDialog
          device={selected}
          onClose={() => setDialog(null)}
          onSend={(text) => {
            setDialog(null);
            void send('message', { text });
          }}
        />
      )}
      {dialog?.kind === 'edit' && selected && (
        <EditDialog
          device={selected}
          groups={groups.data ?? []}
          onClose={() => setDialog(null)}
          onSaved={() => {
            setDialog(null);
            void devices.reload();
          }}
        />
      )}
      {dialog?.kind === 'delete' && selected && (
        <Dialog title={`${selected.name} ro‘yxatdan chiqarilsinmi?`} onClose={() => setDialog(null)}>
          <p className="secondary small">
            Kompyuter serverga ulana olmay qoladi va uni qaytadan kalit bilan ro‘yxatdan o‘tkazish kerak bo‘ladi.
            Kompyuterdagi cheklovlar o‘z holicha qoladi.
          </p>
          <div className="dialog-actions">
            <button className="btn" onClick={() => setDialog(null)}>Bekor Qilish</button>
            <button
              className="btn destructive"
              onClick={async () => {
                await api('DELETE', `/api/devices/${selected.id}`);
                setDialog(null);
                setSelectedId(null);
                void devices.reload();
              }}
            >
              Chiqarish
            </button>
          </div>
        </Dialog>
      )}
      {dialog?.kind === 'add' && <AddDialog groups={groups.data ?? []} onClose={() => setDialog(null)} />}
    </>
  );
}

function PowerDialog({
  device,
  type,
  onClose,
  onConfirm,
}: {
  device: Device;
  type: PowerType;
  onClose: () => void;
  onConfirm: (delaySec: number) => void;
}) {
  const [delay, setDelay] = useState(60);
  const text = POWER_TEXT[type];
  return (
    <Dialog title={text.title(device.name)} onClose={onClose}>
      <p className="secondary small">{text.body}</p>
      {type !== 'logoff' && (
        <label className="field">
          <span>Foydalanuvchiga ogohlantirish</span>
          <select value={delay} onChange={(e) => setDelay(Number(e.target.value))}>
            <option value={60}>60 soniya oldin ogohlantirish</option>
            <option value={300}>5 daqiqa oldin ogohlantirish</option>
            <option value={0}>Darhol, ogohlantirishsiz</option>
          </select>
        </label>
      )}
      {!device.online && (
        <p className="small status warn">Kompyuter offline: buyruq navbatda 10 daqiqa turadi, keyin bekor bo‘ladi.</p>
      )}
      <div className="dialog-actions">
        <button className="btn" onClick={onClose}>Bekor Qilish</button>
        <button className={`btn ${type === 'shutdown' ? 'destructive' : 'prominent'}`} onClick={() => onConfirm(delay)}>
          {text.action}
        </button>
      </div>
    </Dialog>
  );
}

function MessageDialog({ device, onClose, onSend }: { device: Device; onClose: () => void; onSend: (text: string) => void }) {
  const [text, setText] = useState('');
  return (
    <Dialog title={`${device.name} ga xabar`} onClose={onClose}>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          if (text.trim()) onSend(text.trim());
        }}
        style={{ display: 'contents' }}
      >
        <label className="field">
          <span>Kiosk ekranida ko‘rsatiladigan matn</span>
          <textarea value={text} maxLength={500} onChange={(e) => setText(e.target.value)} style={{ fontFamily: 'inherit', fontSize: 14 }} required />
        </label>
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
          <button className="btn prominent" disabled={!text.trim()}>Yuborish</button>
        </div>
      </form>
    </Dialog>
  );
}

function EditDialog({ device, groups, onClose, onSaved }: { device: Device; groups: Group[]; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(device.name);
  const [location, setLocation] = useState(device.location);
  const [groupId, setGroupId] = useState(device.groupId);
  const [error, setError] = useState('');
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    try {
      await api('PATCH', `/api/devices/${device.id}`, { name: name.trim(), location: location.trim(), groupId });
      onSaved();
    } catch (err) {
      setError((err as Error).message);
    }
  };
  return (
    <Dialog title="Kompyuterni tahrirlash" onClose={onClose}>
      <form onSubmit={submit} style={{ display: 'contents' }}>
        <label className="field"><span>Nomi</span><input value={name} maxLength={60} onChange={(e) => setName(e.target.value)} required /></label>
        <label className="field"><span>Joylashuvi</span><input value={location} maxLength={120} placeholder="Masalan: 1-qavat, kassa zali" onChange={(e) => setLocation(e.target.value)} /></label>
        <label className="field">
          <span>Guruh (siyosat shu guruhdan olinadi)</span>
          <select value={groupId} onChange={(e) => setGroupId(e.target.value)}>
            {groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
          </select>
        </label>
        {error && <p className="error" role="alert">{error}</p>}
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
          <button className="btn prominent">Saqlash</button>
        </div>
      </form>
    </Dialog>
  );
}

function AddDialog({ groups, onClose }: { groups: Group[]; onClose: () => void }) {
  const [groupId, setGroupId] = useState(groups.find((g) => g.isDefault)?.id ?? groups[0]?.id ?? '');
  const [note, setNote] = useState('');
  const [key, setKey] = useState('');
  const [error, setError] = useState('');
  useEffect(() => {
    if (!groupId && groups[0]) setGroupId(groups.find((g) => g.isDefault)?.id ?? groups[0].id);
  }, [groups, groupId]);

  const create = async (e: FormEvent) => {
    e.preventDefault();
    try {
      const res = await api<{ key: string }>('POST', '/api/enrollment-keys', { groupId, note, expiresInDays: 7 });
      setKey(res.key);
    } catch (err) {
      setError((err as Error).message);
    }
  };
  const command = `powershell -ExecutionPolicy Bypass -File install.ps1 -ServerUrl "${location.origin}" -EnrollmentKey "${key}"`;

  return (
    <Dialog title="Kompyuter qo‘shish" onClose={onClose} wide>
      {!key ? (
        <form onSubmit={create} style={{ display: 'contents' }}>
          <p className="secondary small">
            O‘rnatish kaliti yaratiladi. Kalit 7 kun amal qiladi va u bilan bir nechta kompyuterni ro‘yxatdan o‘tkazish mumkin.
          </p>
          <label className="field">
            <span>Guruh</span>
            <select value={groupId} onChange={(e) => setGroupId(e.target.value)} required>
              {groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
            </select>
          </label>
          <label className="field"><span>Izoh (ixtiyoriy)</span><input value={note} maxLength={120} placeholder="Masalan: kassa zali kompyuterlari" onChange={(e) => setNote(e.target.value)} /></label>
          {error && <p className="error" role="alert">{error}</p>}
          <div className="dialog-actions">
            <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
            <button className="btn prominent" disabled={!groupId}>Kalit Yaratish</button>
          </div>
        </form>
      ) : (
        <>
          <p className="secondary small">
            Kalit faqat hozir ko‘rsatiladi. Kiosk kompyuterida o‘rnatish paketi papkasida, administrator nomidan quyidagi buyruqni ishga tushiring:
          </p>
          <label className="field"><span>O‘rnatish kaliti</span><input className="mono" readOnly value={key} onFocus={(e) => e.target.select()} /></label>
          <label className="field"><span>Buyruq</span><textarea readOnly value={command} rows={4} onFocus={(e) => e.target.select()} /></label>
          <div className="dialog-actions">
            <button className="btn" onClick={() => void navigator.clipboard?.writeText(command)}>Buyruqdan Nusxa Olish</button>
            <button className="btn prominent" onClick={onClose}>Tayyor</button>
          </div>
        </>
      )}
    </Dialog>
  );
}
