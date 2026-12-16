import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import {
  api,
  COMMAND_LABELS,
  STATUS_LABELS,
  type AllowedApp,
  type ChatMessage,
  type Command,
  type Device,
  type DeviceApps,
  type FsListing,
  type Group,
} from '../api';
import { Icon } from '../icons';
import { Dialog, StateBadge, formatDateTime, formatSize, formatUptime, timeAgo, useData } from '../ui';
import { RecycleDialog, RemoteViewer } from './DeviceTools';

type Tab = 'overview' | 'apps' | 'files' | 'chat';
type PowerType = 'reboot' | 'shutdown' | 'logoff';
type DialogState = { kind: 'remote' } | { kind: 'recycle' } | { kind: 'power'; type: PowerType } | { kind: 'edit' } | { kind: 'delete' } | null;

const POWER_TEXT: Record<PowerType, { title: (n: string) => string; body: string; action: string }> = {
  reboot: { title: (n) => `${n} qayta yuklansinmi?`, body: 'Saqlanmagan ish yo‘qolishi mumkin.', action: 'Qayta Yuklash' },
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

/** Bitta kompyuterning sahifasi: holat, buyruqlar, dasturlar, fayllar va suhbat shu yerda. */
export function DevicePage({ id }: { id: string }) {
  const device = useData(() => api<Device>('GET', `/api/devices/${id}`), 4000);
  const groups = useData(() => api<Group[]>('GET', '/api/groups'));
  const [tab, setTab] = useState<Tab>('overview');
  const [dialog, setDialog] = useState<DialogState>(null);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const d = device.data;

  const back = () => {
    location.hash = 'devices';
  };

  if (!d) {
    return (
      <section className="main">
        <div><button className="btn plain back" onClick={back}><Icon name="back" size={16} />Kompyuterlar</button></div>
        {device.error ? <p className="error" role="alert">{device.error}</p> : <p className="secondary">Yuklanmoqda…</p>}
      </section>
    );
  }

  const send = async (type: string, payload: Record<string, unknown> = {}) => {
    setError('');
    try {
      const res = await api<{ status: string }>('POST', `/api/devices/${d.id}/commands`, { type, payload });
      setNotice(
        res.status === 'sent'
          ? `Buyruq yuborildi: ${COMMAND_LABELS[type] ?? type}.`
          : 'Kompyuter offline. Buyruq navbatga qo‘yildi; belgilangan muddatda ulanmasa, bekor bo‘ladi.',
      );
    } catch (err) {
      setError((err as Error).message);
    }
  };

  const tabs: Array<{ id: Tab; label: string; icon: string }> = [
    { id: 'overview', label: 'Umumiy', icon: 'info' },
    { id: 'apps', label: 'Dasturlar', icon: 'apps' },
    { id: 'files', label: 'Fayllar', icon: 'folder' },
    { id: 'chat', label: d.unreadChat > 0 && tab !== 'chat' ? `Suhbat (${d.unreadChat})` : 'Suhbat', icon: 'chat' },
  ];

  return (
    <section className="main">
      <div><button className="btn plain back" onClick={back}><Icon name="back" size={16} />Kompyuterlar</button></div>
      <div className="row">
        <div className="grow">
          <h1>{d.name}</h1>
          <p className="secondary small">
            <StateBadge state={d.state} /> · {d.location || 'Joylashuv kiritilmagan'} · {d.groupName}
          </p>
        </div>
        <button className="btn prominent" disabled={!d.online} onClick={() => setDialog({ kind: 'remote' })}>
          Ekranni Ko‘rish va Boshqarish
        </button>
        <button className="btn" onClick={() => setDialog({ kind: 'edit' })}>Tahrirlash</button>
      </div>

      <div className="segmented tabs" role="group" aria-label="Kompyuter bo‘limlari">
        {tabs.map((t) => (
          <button key={t.id} aria-pressed={tab === t.id} onClick={() => setTab(t.id)}>
            <Icon name={t.icon} size={15} /> {t.label}
          </button>
        ))}
      </div>

      {d.helpRequestedAt && (
        <div className="banner" role="status">
          <Icon name="help" />
          <span className="grow">Foydalanuvchi yordam so‘ragan: {timeAgo(d.helpRequestedAt)}.</span>
          <button
            className="btn small"
            onClick={async () => {
              await api('POST', `/api/devices/${d.id}/help/clear`);
              void device.reload();
            }}
          >
            Ko‘rildi
          </button>
        </div>
      )}
      {notice && <p className="small status ok" role="status"><Icon name="check" /> {notice}</p>}
      {error && <p className="error" role="alert">{error}</p>}

      {tab === 'overview' && <Overview device={d} send={send} open={setDialog} notice={notice} />}
      {tab === 'apps' && <AppsTab device={d} />}
      {tab === 'files' && <FilesTab device={d} />}
      {tab === 'chat' && <ChatTab device={d} />}

      {dialog?.kind === 'remote' && <RemoteViewer device={d} onClose={() => setDialog(null)} />}
      {dialog?.kind === 'recycle' && <RecycleDialog device={d} onClose={() => setDialog(null)} />}
      {dialog?.kind === 'power' && (
        <PowerDialog
          device={d}
          type={dialog.type}
          onClose={() => setDialog(null)}
          onConfirm={(delaySec) => {
            const type = dialog.type;
            setDialog(null);
            void send(type, type === 'logoff' ? {} : { delaySec });
          }}
        />
      )}
      {dialog?.kind === 'edit' && (
        <EditDialog
          device={d}
          groups={groups.data ?? []}
          onClose={() => setDialog(null)}
          onSaved={() => {
            setDialog(null);
            void device.reload();
          }}
        />
      )}
      {dialog?.kind === 'delete' && (
        <Dialog title={`${d.name} ro‘yxatdan chiqarilsinmi?`} onClose={() => setDialog(null)}>
          <p className="secondary small">
            Kompyuter serverga ulana olmay qoladi va uni qaytadan kalit bilan ro‘yxatdan o‘tkazish kerak bo‘ladi.
            Kompyuterdagi cheklovlar o‘z holicha qoladi.
          </p>
          <div className="dialog-actions">
            <button className="btn" onClick={() => setDialog(null)}>Bekor Qilish</button>
            <button
              className="btn destructive"
              onClick={async () => {
                await api('DELETE', `/api/devices/${d.id}`);
                back();
              }}
            >
              Chiqarish
            </button>
          </div>
        </Dialog>
      )}
    </section>
  );
}

// ---------- Umumiy ----------

function Overview({
  device: d,
  send,
  open,
  notice,
}: {
  device: Device;
  send: (type: string, payload?: Record<string, unknown>) => Promise<void>;
  open: (dialog: DialogState) => void;
  notice: string;
}) {
  const history = useData(() => api<Command[]>('GET', `/api/devices/${d.id}/commands`), 4000);
  useEffect(() => {
    void history.reload();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [notice]);

  return (
    <div className="columns">
      <div className="stack">
        <div className="card">
          <h2>Ma’lumot</h2>
          <dl className="kv">
            <div><dt>Kompyuter nomi</dt><dd>{d.hostname || 'Noma’lum'}</dd></div>
            <div><dt>IP manzil</dt><dd>{d.ip || 'Noma’lum'}</dd></div>
            <div><dt>Windows</dt><dd>{d.os || 'Noma’lum'}</dd></div>
            <div><dt>Kiosk versiyasi</dt><dd>{d.agentVersion || 'Noma’lum'}</dd></div>
            <div><dt>Joriy dastur</dt><dd>{d.currentApp || 'Yo‘q'}</dd></div>
            <div><dt>Ishlash vaqti</dt><dd>{d.online ? formatUptime(d.uptimeSec) : 'Offline'}</dd></div>
            <div><dt>Bo‘sh joy</dt><dd>{d.online ? `${d.diskFreeGb.toFixed(0)} GB` : 'Noma’lum'}</dd></div>
            <div><dt>Siyosat</dt><dd>{d.policyCurrent ? 'Yangilangan' : 'Hali qo‘llanmagan'}</dd></div>
            <div><dt>Oxirgi aloqa</dt><dd>{d.online ? 'Hozir' : timeAgo(d.lastSeenAt)}</dd></div>
          </dl>
        </div>
        <div>
          <h3>So‘nggi buyruqlar</h3>
          <div className="list">
            {(history.data ?? []).slice(0, 8).map((c) => (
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
      </div>

      <div className="stack">
        <div>
          <h3>Buyruqlar</h3>
          <div className="list">
            <button onClick={() => send('lock')}><Icon name="lock" />Ekranni Bloklash</button>
            <button onClick={() => open({ kind: 'power', type: 'reboot' })}><Icon name="refresh" />Qayta Yuklash…</button>
            <button onClick={() => send('restartShell')}><Icon name="restart" />Kioskni Qayta Ishga Tushirish</button>
            <button onClick={() => send('updateNow')}><Icon name="download" />Hozir Yangilash</button>
            <button onClick={() => open({ kind: 'recycle' })}><Icon name="trash" />Korzinka ({d.recycleCount})…</button>
            <button onClick={() => open({ kind: 'power', type: 'logoff' })}><Icon name="logout" />Foydalanuvchini Chiqarish…</button>
            <button onClick={() => send('cancelShutdown')}><Icon name="cancel" />O‘chirishni Bekor Qilish</button>
            <button className="danger" onClick={() => open({ kind: 'power', type: 'shutdown' })}><Icon name="power" />O‘chirish…</button>
          </div>
        </div>
        <div>
          <button className="btn plain danger" onClick={() => open({ kind: 'delete' })}>Ro‘yxatdan Chiqarish…</button>
        </div>
      </div>
    </div>
  );
}

// ---------- Dasturlar ----------

const baseName = (path: string) => path.split(/[\\/]/).pop()!.toLowerCase();
const slug = (name: string) => name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40) || 'app';

/** Ruxsat ro'yxatidagi yozuv shu faylga tegishlimi: to'liq yo'l yoki faqat fayl nomi (excel.exe) bo'yicha. */
function matches(app: AllowedApp, path: string): boolean {
  const a = app.path.toLowerCase();
  return a === path.toLowerCase() || (!/[\\/]/.test(a) && a === baseName(path));
}

function AppsTab({ device }: { device: Device }) {
  const apps = useData(() => api<DeviceApps>('GET', `/api/devices/${device.id}/apps`), 8000);
  const [query, setQuery] = useState('');
  const [manual, setManual] = useState(false);
  const [error, setError] = useState('');
  const data = apps.data;

  const installed = useMemo(() => {
    const q = query.trim().toLowerCase();
    return (data?.installed ?? []).filter((a) => !q || `${a.name} ${a.path}`.toLowerCase().includes(q));
  }, [data, query]);

  if (!data) return apps.error ? <p className="error" role="alert">{apps.error}</p> : <p className="secondary">Yuklanmoqda…</p>;

  const save = async (deviceApps: AllowedApp[]) => {
    setError('');
    try {
      await api('PUT', `/api/devices/${device.id}/apps`, { deviceApps });
      await apps.reload();
    } catch (err) {
      setError((err as Error).message);
    }
  };
  const allow = (name: string, path: string) => {
    const taken = new Set([...data.groupApps, ...data.deviceApps].map((a) => a.id));
    let id = `d-${slug(name)}`;
    for (let n = 2; taken.has(id); n++) id = `d-${slug(name)}-${n}`;
    return save([...data.deviceApps, { id, name: name.slice(0, 60), description: '', path, args: '', icon: 'app' }]);
  };

  return (
    <div className="stack">
      {error && <p className="error" role="alert">{error}</p>}
      <div>
        <div className="row between" style={{ marginBottom: 6 }}>
          <h3 style={{ margin: '0 0 0 14px' }}>Ruxsat etilgan dasturlar</h3>
          <button className="btn small" onClick={() => setManual(true)}>Yo‘l Bilan Qo‘shish</button>
        </div>
        <div className="table-wrap">
          <table>
            <thead><tr><th scope="col">Dastur</th><th scope="col">Fayl</th><th scope="col">Manba</th><th scope="col">Amal</th></tr></thead>
            <tbody>
              {data.groupApps.map((a) => (
                <tr key={`g-${a.id}`}>
                  <th scope="row">{a.name}<small>{a.description}</small></th>
                  <td className="wrap mono">{a.path}</td>
                  <td className="secondary">Guruh: {device.groupName}</td>
                  <td><a className="btn plain small" href={`#groups/${device.groupId}`}>Guruhda O‘zgartirish</a></td>
                </tr>
              ))}
              {data.deviceApps.map((a) => (
                <tr key={a.id}>
                  <th scope="row">{a.name}</th>
                  <td className="wrap mono">{a.path}</td>
                  <td>Faqat shu kompyuter</td>
                  <td>
                    <button className="btn plain small danger" onClick={() => save(data.deviceApps.filter((x) => x.id !== a.id))}>
                      Ruxsatni Olib Tashlash
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <p className="small secondary" style={{ margin: '6px 14px 0' }}>
          Guruh dasturlari guruhdagi barcha kompyuterlarga tegishli. Kompyuterda o‘rnatilmagan dastur kiosk ekranida ko‘rinmaydi.
        </p>
      </div>

      <div>
        <div className="row between" style={{ marginBottom: 6 }}>
          <h3 style={{ margin: '0 0 0 14px' }}>Kompyuterda o‘rnatilgan dasturlar</h3>
          <label className="search">
            <Icon name="search" size={16} />
            <input type="search" aria-label="Dastur qidirish" placeholder="Qidirish" value={query} onChange={(e) => setQuery(e.target.value)} />
          </label>
        </div>
        <div className="table-wrap">
          {data.installed.length === 0 ? (
            <p className="empty">
              {device.online
                ? 'Kompyuter dasturlar ro‘yxatini hali yubormagan. Bir necha soniyadan so‘ng paydo bo‘ladi.'
                : 'Kompyuter offline: ro‘yxat u ulanganda keladi.'}
            </p>
          ) : (
            <table>
              <thead><tr><th scope="col">Dastur</th><th scope="col">Fayl</th><th scope="col">Holat</th></tr></thead>
              <tbody>
                {installed.map((a) => {
                  const viaGroup = data.groupApps.some((g) => matches(g, a.path));
                  const viaDevice = data.deviceApps.some((g) => matches(g, a.path));
                  return (
                    <tr key={a.path}>
                      <th scope="row">{a.name}</th>
                      <td className="wrap mono">{a.path}</td>
                      <td>
                        {viaGroup ? <span className="status ok">Ruxsat bor (guruh)</span>
                          : viaDevice ? <span className="status ok">Ruxsat bor</span>
                          : <button className="btn small" onClick={() => allow(a.name, a.path)}>Ruxsat Berish</button>}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          )}
        </div>
        {data.installedAt && <p className="small secondary" style={{ margin: '6px 14px 0' }}>Ro‘yxat yangilangan: {timeAgo(data.installedAt)}.</p>}
      </div>

      {manual && (
        <ManualAppDialog
          onClose={() => setManual(false)}
          onAdd={(name, path) => {
            setManual(false);
            void allow(name, path);
          }}
        />
      )}
    </div>
  );
}

function ManualAppDialog({ onClose, onAdd }: { onClose: () => void; onAdd: (name: string, path: string) => void }) {
  const [name, setName] = useState('');
  const [path, setPath] = useState('');
  return (
    <Dialog title="Dasturga ruxsat berish" onClose={onClose} wide>
      <form
        style={{ display: 'contents' }}
        onSubmit={(e) => {
          e.preventDefault();
          onAdd(name.trim(), path.trim());
        }}
      >
        <label className="field"><span>Nomi</span><input value={name} maxLength={60} onChange={(e) => setName(e.target.value)} required /></label>
        <label className="field">
          <span>.exe faylining shu kompyuterdagi to‘liq yo‘li</span>
          <input className="mono" value={path} maxLength={400} minLength={3} placeholder="C:\Program Files\Dastur\dastur.exe" onChange={(e) => setPath(e.target.value)} required />
        </label>
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
          <button className="btn prominent">Ruxsat Berish</button>
        </div>
      </form>
    </Dialog>
  );
}

// ---------- Fayllar ----------

const joinPath = (dir: string, name: string) => (!dir ? name : dir.endsWith('\\') ? dir + name : `${dir}\\${name}`);

function FilesTab({ device }: { device: Device }) {
  const [path, setPath] = useState('');
  const [listing, setListing] = useState<FsListing | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError('');
    api<FsListing>('GET', `/api/devices/${device.id}/files?path=${encodeURIComponent(path)}`)
      .then((res) => {
        if (!cancelled) setListing(res);
      })
      .catch((err) => {
        if (cancelled) return;
        setError((err as Error).message);
        setListing(null);
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [device.id, path, device.online]);

  // "C:\Users\kiosk" -> ["C:\", "C:\Users", "C:\Users\kiosk"]
  const crumbs = useMemo(() => {
    const parts = path.split('\\').filter(Boolean);
    return parts.map((part, i) => ({ label: part, path: i === 0 ? `${part}\\` : parts.slice(0, i + 1).join('\\') }));
  }, [path]);

  const download = async (name: string) => {
    setError('');
    try {
      const { url } = await api<{ url: string }>('POST', `/api/devices/${device.id}/files/download`, { path: joinPath(path, name) });
      const link = document.createElement('a');
      link.href = url;
      link.download = name;
      document.body.appendChild(link);
      link.click();
      link.remove();
    } catch (err) {
      setError((err as Error).message);
    }
  };

  return (
    <div className="stack">
      <nav className="crumbs" aria-label="Papka yo‘li">
        <button className="btn plain small" onClick={() => setPath('')}><Icon name="drive" size={15} /> Disklar</button>
        {crumbs.map((c) => (
          <span key={c.path}>
            <span aria-hidden="true">›</span>
            <button className="btn plain small" onClick={() => setPath(c.path)}>{c.label}</button>
          </span>
        ))}
        {loading && <span className="secondary small">Yuklanmoqda…</span>}
      </nav>
      {error && <p className="error" role="alert">{error}</p>}
      <div className="table-wrap">
        {listing && listing.entries.length === 0 ? (
          <p className="empty">Papka bo‘sh.</p>
        ) : (
          <table>
            <thead><tr><th scope="col">Nomi</th><th scope="col">Hajmi</th><th scope="col">O‘zgartirilgan</th><th scope="col">Amal</th></tr></thead>
            <tbody>
              {(listing?.entries ?? []).map((e) => (
                <tr
                  key={e.name}
                  className={e.dir ? 'clickable' : undefined}
                  tabIndex={e.dir ? 0 : undefined}
                  onClick={e.dir ? () => setPath(joinPath(path, e.name)) : undefined}
                  onKeyDown={e.dir ? (ev) => ev.key === 'Enter' && setPath(joinPath(path, e.name)) : undefined}
                >
                  <th scope="row"><span className="file-name"><Icon name={e.dir ? (path ? 'folder' : 'drive') : 'file'} size={16} />{e.name}</span></th>
                  <td className="secondary">{e.dir ? '' : formatSize(e.size)}</td>
                  <td className="secondary">{e.modified ? formatDateTime(e.modified) : ''}</td>
                  <td>{!e.dir && <button className="btn plain small" onClick={() => download(e.name)}>Yuklab Olish</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
      {listing?.truncated && <p className="small secondary">Papkada fayllar juda ko‘p: faqat birinchi qismi ko‘rsatildi.</p>}
      <p className="small secondary">Fayllar faqat ko‘riladi va yuklab olinadi. Har bir yuklab olish buyruqlar jurnaliga yoziladi.</p>
    </div>
  );
}

// ---------- Suhbat ----------

function ChatTab({ device }: { device: Device }) {
  const chat = useData(() => api<ChatMessage[]>('GET', `/api/devices/${device.id}/chat`), 3000);
  const [text, setText] = useState('');
  const [error, setError] = useState('');
  const endRef = useRef<HTMLDivElement>(null);
  const count = chat.data?.length ?? 0;
  useEffect(() => {
    endRef.current?.scrollIntoView({ block: 'nearest' });
  }, [count]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const body = text.trim();
    if (!body) return;
    setError('');
    try {
      await api('POST', `/api/devices/${device.id}/chat`, { text: body });
      setText('');
      await chat.reload();
    } catch (err) {
      setError((err as Error).message);
    }
  };

  return (
    <div className="chat card">
      <div className="chat-log" role="log" aria-label="Suhbat">
        {count === 0 && <p className="secondary small">Hali xabar yo‘q. Xodim kiosk ekranidagi «Suhbat» tugmasi orqali yozadi.</p>}
        {(chat.data ?? []).map((m) => (
          <div key={m.id} className={`bubble ${m.from === 'admin' ? 'mine' : 'theirs'}`}>
            <p>{m.text}</p>
            <small>{m.from === 'admin' ? m.author || 'Administrator' : device.name} · {formatDateTime(m.at)}</small>
          </div>
        ))}
        <div ref={endRef} />
      </div>
      {!device.online && <p className="small status warn">Kompyuter offline: xabar u ulanganda ko‘rinadi.</p>}
      {error && <p className="error" role="alert">{error}</p>}
      <form className="chat-form" onSubmit={submit}>
        <input aria-label="Xabar" value={text} maxLength={1000} placeholder="Xabar yozing" onChange={(e) => setText(e.target.value)} />
        <button className="btn prominent" disabled={!text.trim()}>Yuborish</button>
      </form>
    </div>
  );
}

// ---------- Oynalar ----------

function PowerDialog({ device, type, onClose, onConfirm }: { device: Device; type: PowerType; onClose: () => void; onConfirm: (delaySec: number) => void }) {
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
      {!device.online && <p className="small status warn">Kompyuter offline: buyruq navbatda 10 daqiqa turadi, keyin bekor bo‘ladi.</p>}
      <div className="dialog-actions">
        <button className="btn" onClick={onClose}>Bekor Qilish</button>
        <button className={`btn ${type === 'shutdown' ? 'destructive' : 'prominent'}`} onClick={() => onConfirm(delay)}>{text.action}</button>
      </div>
    </Dialog>
  );
}

function EditDialog({ device, groups, onClose, onSaved }: { device: Device; groups: Group[]; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(device.name);
  const [place, setPlace] = useState(device.location);
  const [groupId, setGroupId] = useState(device.groupId);
  const [error, setError] = useState('');
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    try {
      await api('PATCH', `/api/devices/${device.id}`, { name: name.trim(), location: place.trim(), groupId });
      onSaved();
    } catch (err) {
      setError((err as Error).message);
    }
  };
  return (
    <Dialog title="Kompyuterni tahrirlash" onClose={onClose}>
      <form onSubmit={submit} style={{ display: 'contents' }}>
        <label className="field"><span>Nomi</span><input value={name} maxLength={60} onChange={(e) => setName(e.target.value)} required /></label>
        <label className="field"><span>Joylashuvi</span><input value={place} maxLength={120} placeholder="Masalan: 1-qavat, kassa zali" onChange={(e) => setPlace(e.target.value)} /></label>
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
