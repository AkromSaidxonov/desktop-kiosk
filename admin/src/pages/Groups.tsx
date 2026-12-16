import { useEffect, useState, type FormEvent } from 'react';
import { api, APP_ICONS, type AllowedApp, type AppIcon, type Group, type Policy } from '../api';
import { Icon } from '../icons';
import { Dialog, useData } from '../ui';

const ICON_LABELS: Record<AppIcon, string> = {
  app: 'Umumiy',
  cash: 'Kassa',
  chart: 'Hisobot',
  document: 'Hujjat',
  globe: 'Brauzer',
  calculator: 'Kalkulyator',
  printer: 'Printer',
  folder: 'Papka',
  mail: 'Pochta',
  table: 'Jadval',
  slides: 'Taqdimot',
  chat: 'Xabarlar',
};

const LOGO_MAX_BYTES = 250_000;

const lines = (text: string) => text.split('\n').map((l) => l.trim()).filter(Boolean);
const slug = (name: string) =>
  name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40) || 'app';

interface Draft {
  name: string;
  channel: 'stable' | 'test';
  policy: Policy;
  pin: string;
  clearPin: boolean;
}

function toDraft(g: Group): Draft {
  const { hasExitPin: _omit, ...policy } = g.policy;
  return { name: g.name, channel: g.channel, policy, pin: '', clearPin: false };
}

/** Guruhlar ro'yxati; guruhga bosilganda uning sozlamalari sahifasi ochiladi. */
export function Groups({ id }: { id: string | null }) {
  return id ? <GroupEditor id={id} /> : <GroupList />;
}

function GroupList() {
  const groups = useData(() => api<Group[]>('GET', '/api/groups'), 8000);
  const [adding, setAdding] = useState(false);
  const open = (g: Group) => {
    location.hash = `groups/${g.id}`;
  };
  return (
    <section className="main">
      <div className="row">
        <h1 className="grow">Guruhlar va dasturlar</h1>
        <button className="btn prominent" onClick={() => setAdding(true)}>Guruh Qo‘shish</button>
      </div>
      <p className="secondary small">Har bir kompyuter bitta guruhga kiradi. Ruxsat etilgan dasturlar, cheklovlar va kiosk ko‘rinishi guruh bo‘yicha sozlanadi.</p>
      {groups.error && <p className="error" role="alert">{groups.error}</p>}
      <div className="table-wrap">
        <table>
          <thead>
            <tr><th scope="col">Guruh</th><th scope="col">Kompyuterlar</th><th scope="col">Rejim</th><th scope="col">Dasturlar</th><th scope="col">Fayl o‘chirish</th><th scope="col">Masofadan ekran</th><th scope="col">Kanal</th></tr>
          </thead>
          <tbody>
            {(groups.data ?? []).map((g) => (
              <tr key={g.id} className="clickable" tabIndex={0} onClick={() => open(g)} onKeyDown={(e) => (e.key === 'Enter' || e.key === ' ') && open(g)}>
                <th scope="row">
                  <span className="file-name">
                    {g.policy.logo ? <img className="logo-thumb" src={g.policy.logo} alt="" /> : <Icon name="shield" size={18} />}
                    {g.name}
                  </span>
                  <small>{g.policy.companyName}{g.isDefault ? ' · asosiy guruh' : ''}</small>
                </th>
                <td>{g.deviceCount}</td>
                <td>{g.policy.shellMode === 'desktop' ? 'Ish stoli' : 'Kiosk oynasi'}</td>
                <td>{g.policy.allowedApps.length === 0 ? <span className="secondary">Yo‘q</span> : g.policy.allowedApps.map((a) => a.name).join(', ')}</td>
                <td>{g.policy.deleteMode === 'recycle' ? 'Korzinkaga' : g.policy.deleteMode === 'block' ? 'Taqiqlangan' : 'Cheklovsiz'}</td>
                <td>{g.policy.remoteAccess === 'control' ? 'Ko‘rish va boshqarish' : g.policy.remoteAccess === 'view' ? 'Faqat ko‘rish' : 'O‘chirilgan'}</td>
                <td>{g.channel === 'stable' ? 'Asosiy' : 'Sinov'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {adding && (
        <AddGroupDialog
          onClose={() => setAdding(false)}
          onCreated={(newId) => {
            location.hash = `groups/${newId}`;
          }}
        />
      )}
    </section>
  );
}

function GroupEditor({ id }: { id: string }) {
  const groups = useData(() => api<Group[]>('GET', '/api/groups'));
  const [draft, setDraft] = useState<Draft | null>(null);
  const [baseline, setBaseline] = useState('');
  const [appDialog, setAppDialog] = useState<{ index: number | null } | null>(null);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');

  const selected = groups.data?.find((g) => g.id === id) ?? null;
  const back = () => {
    location.hash = 'groups';
  };

  // Guruh almashganda yoki serverdan yangi versiya kelganda qoralamani qayta to'ldiramiz.
  useEffect(() => {
    if (!selected) return;
    const d = toDraft(selected);
    setDraft(d);
    setBaseline(JSON.stringify(d));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selected?.id, selected?.policyVersion, selected?.name, selected?.channel]);

  if (!groups.data || !selected || !draft) {
    return (
      <section className="main">
        <div><button className="btn plain back" onClick={back}><Icon name="back" size={16} />Guruhlar</button></div>
        {groups.error ? <p className="error" role="alert">{groups.error}</p>
          : groups.data ? <p className="error" role="alert">Guruh topilmadi.</p>
          : <p className="secondary">Yuklanmoqda…</p>}
      </section>
    );
  }

  const dirty = JSON.stringify(draft) !== baseline;
  const setPolicy = (patch: Partial<Policy>) => setDraft({ ...draft, policy: { ...draft.policy, ...patch } });

  const save = async () => {
    setError('');
    setMessage('');
    if (draft.pin && !/^\d{4,12}$/.test(draft.pin)) {
      setError('PIN 4 dan 12 tagacha raqamdan iborat bo‘lishi kerak.');
      return;
    }
    try {
      await api('PATCH', `/api/groups/${selected.id}`, {
        name: draft.name.trim(),
        channel: draft.channel,
        policy: draft.policy,
        ...(draft.clearPin ? { exitPin: null } : draft.pin ? { exitPin: draft.pin } : {}),
      });
      setMessage(`Saqlandi. Siyosat guruhdagi ${selected.deviceCount} ta kompyuterga yuborildi; offline kompyuterlar ulanganda oladi.`);
      await groups.reload();
    } catch (err) {
      setError((err as Error).message);
    }
  };

  const saveApp = (app: AllowedApp, index: number | null) => {
    const apps = [...draft.policy.allowedApps];
    if (index === null) {
      let id = slug(app.name);
      for (let n = 2; apps.some((a) => a.id === id); n++) id = `${slug(app.name)}-${n}`;
      apps.push({ ...app, id });
    } else {
      apps[index] = { ...app, id: apps[index]!.id };
    }
    setPolicy({ allowedApps: apps });
    setAppDialog(null);
  };
  const moveApp = (index: number, delta: number) => {
    const apps = [...draft.policy.allowedApps];
    const target = index + delta;
    if (target < 0 || target >= apps.length) return;
    [apps[index], apps[target]] = [apps[target]!, apps[index]!];
    setPolicy({ allowedApps: apps });
  };

  return (
    <section className="main">
      <div>
        <button
          className="btn plain back"
          onClick={() => {
            if (dirty && !confirm('Saqlanmagan o‘zgarishlar bor. Chiqilsinmi?')) return;
            back();
          }}
        >
          <Icon name="back" size={16} />Guruhlar
        </button>
      </div>
      <div className="row">
        <div className="grow">
          <h1>{selected.name}</h1>
          <p className="secondary small">{selected.deviceCount} ta kompyuter{selected.isDefault ? ' · asosiy guruh' : ''}</p>
        </div>
        <button className="btn prominent" disabled={!dirty} onClick={save}>Saqlash</button>
      </div>

      {message && <p className="small status ok" role="status">{message}</p>}
      {error && <p className="error" role="alert">{error}</p>}

      <div className="card form-grid">
        <label className="field"><span>Guruh nomi</span><input value={draft.name} maxLength={60} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></label>
        <label className="field">
          <span>Yangilanish kanali</span>
          <select value={draft.channel} onChange={(e) => setDraft({ ...draft, channel: e.target.value as Draft['channel'] })}>
            <option value="stable">Asosiy (stable)</option>
            <option value="test">Sinov (test): yangi versiyalar avval shu yerga chiqadi</option>
          </select>
        </label>
      </div>

      <div>
        <h3>Kiosk ko‘rinishi</h3>
        <div className="card form-grid">
          <label className="field"><span>Kompaniya nomi (kiosk ekranida ko‘rinadi)</span><input value={draft.policy.companyName} maxLength={60} onChange={(e) => setPolicy({ companyName: e.target.value })} /></label>
          <div className="field">
            <span>Kompaniya logosi</span>
            <div className="row">
              {draft.policy.logo ? <img className="logo-preview" src={draft.policy.logo} alt="Joriy logo" /> : <span className="logo-preview empty-logo">Logo yo‘q</span>}
              <label className="btn small">
                Rasm Tanlash
                <input
                  type="file"
                  accept="image/png,image/jpeg,image/webp"
                  hidden
                  onChange={(e) => {
                    const file = e.target.files?.[0];
                    e.target.value = '';
                    if (!file) return;
                    if (file.size > LOGO_MAX_BYTES) {
                      setError('Logo fayli 250 KB dan kichik bo‘lishi kerak (PNG, JPEG yoki WebP).');
                      return;
                    }
                    const reader = new FileReader();
                    reader.onload = () => {
                      setError('');
                      setPolicy({ logo: String(reader.result) });
                    };
                    reader.readAsDataURL(file);
                  }}
                />
              </label>
              {draft.policy.logo && <button className="btn plain small danger" onClick={() => setPolicy({ logo: null })}>Olib Tashlash</button>}
            </div>
          </div>
          <label className="field" style={{ gridColumn: '1 / -1' }}>
            <span>Ish rejimi</span>
            <select value={draft.policy.shellMode} onChange={(e) => setPolicy({ shellMode: e.target.value as Policy['shellMode'] })}>
              <option value="kiosk">Kiosk oynasi: Windows ish stoli o‘rnida faqat bizning oyna (eng yopiq)</option>
              <option value="desktop">Windows ish stoli: odatdagi ish stoli, unda ruxsat etilgan dasturlar yorliqlari</option>
            </select>
          </label>
          {draft.policy.shellMode === 'desktop' && (
            <p className="small secondary" style={{ gridColumn: '1 / -1' }}>
              Ish stoli rejimida Windows ning fayl menejeri ochiq bo‘ladi: xodim papkalarni ko‘radi. Ruxsat etilmagan dastur ochilsa, agent uni baribir yopadi.
              Rejim o‘zgarishi kiosk hisobi keyingi safar tizimga kirganda to‘liq kuchga kiradi.
            </p>
          )}
        </div>
      </div>

      <div>
        <div className="row between" style={{ marginBottom: 6 }}>
          <h3 style={{ margin: '0 0 0 14px' }}>Ruxsat etilgan dasturlar</h3>
          <button className="btn small" onClick={() => setAppDialog({ index: null })}>Dastur Qo‘shish</button>
        </div>
        <div className="table-wrap">
          {draft.policy.allowedApps.length === 0 ? (
            <p className="empty">Hali dastur qo‘shilmagan. Kiosk ekranida faqat shu ro‘yxatdagi dasturlar ko‘rinadi.</p>
          ) : (
            <table>
              <thead>
                <tr><th scope="col">Nomi</th><th scope="col">Fayl yo‘li</th><th scope="col">Belgi</th><th scope="col">Amallar</th></tr>
              </thead>
              <tbody>
                {draft.policy.allowedApps.map((app, i) => (
                  <tr key={app.id}>
                    <th scope="row">{app.name}<small>{app.description}</small></th>
                    <td className="wrap mono">{app.path}{app.args ? ` ${app.args}` : ''}</td>
                    <td>{ICON_LABELS[app.icon]}</td>
                    <td>
                      <button className="btn plain small" aria-label={`${app.name}: yuqoriga`} disabled={i === 0} onClick={() => moveApp(i, -1)}>↑</button>
                      <button className="btn plain small" aria-label={`${app.name}: pastga`} disabled={i === draft.policy.allowedApps.length - 1} onClick={() => moveApp(i, 1)}>↓</button>
                      <button className="btn plain small" onClick={() => setAppDialog({ index: i })}>Tahrirlash</button>
                      <button className="btn plain small danger" onClick={() => setPolicy({ allowedApps: draft.policy.allowedApps.filter((_, j) => j !== i) })}>Olib Tashlash</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
      </div>

      <div>
        <h3>Cheklovlar</h3>
        <div className="card" style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          <label className="check">
            <input type="checkbox" checked={draft.policy.enforceProcessWhitelist} onChange={(e) => setPolicy({ enforceProcessWhitelist: e.target.checked })} />
            <span>Faqat ruxsat etilgan dasturlar ishlasin<small>Ro‘yxatda yo‘q dastur kiosk foydalanuvchisi sessiyasida ochilsa, agent uni to‘xtatadi.</small></span>
          </label>
          <label className="check">
            <input type="checkbox" checked={draft.policy.hardening} onChange={(e) => setPolicy({ hardening: e.target.checked })} />
            <span>Tizim vositalarini yopish<small>Task Manager, buyruq satri, Registry muharriri va Win tugmasi kombinatsiyalari o‘chiriladi.</small></span>
          </label>
          <label className="field">
            <span>Himoyalangan papkalarda fayl o‘chirish</span>
            <select value={draft.policy.deleteMode} onChange={(e) => setPolicy({ deleteMode: e.target.value as Policy['deleteMode'] })}>
              <option value="recycle">Korzinkaga tushadi: foydalanuvchi o‘chiradi, fayl yashirin omborda qoladi va tiklanadi</option>
              <option value="block">Taqiqlangan: o‘chirib ham, nomini o‘zgartirib ham bo‘lmaydi</option>
              <option value="off">Cheklov yo‘q</option>
            </select>
          </label>
          <label className="field">
            <span>Himoyalangan papkalar (har biri alohida qatorda)</span>
            <textarea value={draft.policy.protectedPaths.join('\n')} placeholder={'C:\\Kiosk\\Data\nD:\\Hujjatlar'} disabled={draft.policy.deleteMode === 'off'} onChange={(e) => setPolicy({ protectedPaths: lines(e.target.value) })} />
          </label>
          {draft.policy.deleteMode === 'recycle' && (
            <div className="form-grid">
              <label className="field">
                <span>Korzinkada saqlash muddati (kun)</span>
                <input type="number" min={1} max={365} value={draft.policy.recycleDays} onChange={(e) => setPolicy({ recycleDays: Math.min(365, Math.max(1, Math.round(Number(e.target.value) || 1))) })} />
              </label>
              <label className="field">
                <span>Korzinka uchun eng ko‘p joy (GB)</span>
                <input type="number" min={1} max={500} value={draft.policy.recycleMaxGb} onChange={(e) => setPolicy({ recycleMaxGb: Math.min(500, Math.max(1, Number(e.target.value) || 1)) })} />
              </label>
              <p className="small secondary" style={{ gridColumn: '1 / -1' }}>
                Faqat NTFS disklarda ishlaydi; ombor papka bilan bir diskda turadi va qo‘shimcha joy olmaydi. O‘chirishdan himoya qiladi: fayl ichini o‘zgartirib saqlash saqlanib qolmaydi.
              </p>
            </div>
          )}
          <label className="field">
            <span>Masofadan ekran</span>
            <select value={draft.policy.remoteAccess} onChange={(e) => setPolicy({ remoteAccess: e.target.value as Policy['remoteAccess'] })}>
              <option value="control">Ko‘rish va boshqarish</option>
              <option value="view">Faqat ko‘rish</option>
              <option value="off">O‘chirilgan</option>
            </select>
          </label>
          <label className="field">
            <span>Qo‘shimcha ruxsat etilgan yo‘llar: ekranda ko‘rinmaydi, lekin ishlashiga ruxsat (.exe yoki papka, har biri alohida qatorda)</span>
            <textarea value={draft.policy.extraAllowedPaths.join('\n')} placeholder={'C:\\Program Files\\Printer\\'} onChange={(e) => setPolicy({ extraAllowedPaths: lines(e.target.value) })} />
          </label>
          <label className="check">
            <input type="checkbox" checked={draft.policy.autoUpdate} onChange={(e) => setPolicy({ autoUpdate: e.target.checked })} />
            <span>Avtomatik yangilanish<small>Kanalda yangi versiya chiqsa, kompyuterlar o‘zi yuklab o‘rnatadi.</small></span>
          </label>
        </div>
      </div>

      <div>
        <h3>Kioskdan chiqish PIN kodi</h3>
        <div className="card form-grid">
          <p className="small secondary" style={{ gridColumn: '1 / -1' }}>
            {selected.policy.hasExitPin
              ? 'PIN o‘rnatilgan. Texnik xodim kiosk ekranidagi «Administrator Kirishi» orqali shu PIN bilan xizmat rejimiga o‘tadi.'
              : 'PIN o‘rnatilmagan: kiosk ekranidan xizmat rejimiga o‘tib bo‘lmaydi.'}
          </p>
          <label className="field">
            <span>Yangi PIN (4–12 raqam)</span>
            <input type="password" inputMode="numeric" autoComplete="new-password" value={draft.pin} disabled={draft.clearPin} onChange={(e) => setDraft({ ...draft, pin: e.target.value.replace(/\D/g, '').slice(0, 12) })} />
          </label>
          {selected.policy.hasExitPin && (
            <label className="check" style={{ alignSelf: 'end', paddingBottom: 8 }}>
              <input type="checkbox" checked={draft.clearPin} onChange={(e) => setDraft({ ...draft, clearPin: e.target.checked, pin: '' })} />
              <span>PIN ni olib tashlash</span>
            </label>
          )}
        </div>
      </div>

      {!selected.isDefault && (
        <div>
          <button
            className="btn plain danger"
            onClick={async () => {
              if (!confirm(`«${selected.name}» guruhi o‘chirilsinmi?`)) return;
              try {
                await api('DELETE', `/api/groups/${selected.id}`);
                back();
              } catch (err) {
                setError((err as Error).message);
              }
            }}
          >
            Guruhni O‘chirish
          </button>
        </div>
      )}

      {appDialog && (
        <AppDialog
          app={appDialog.index === null ? null : draft.policy.allowedApps[appDialog.index] ?? null}
          onClose={() => setAppDialog(null)}
          onSave={(app) => saveApp(app, appDialog.index)}
        />
      )}
    </section>
  );
}

function AppDialog({ app, onClose, onSave }: { app: AllowedApp | null; onClose: () => void; onSave: (app: AllowedApp) => void }) {
  const [form, setForm] = useState<AllowedApp>(app ?? { id: '', name: '', description: '', path: '', args: '', icon: 'app' });
  const set = (patch: Partial<AllowedApp>) => setForm({ ...form, ...patch });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    onSave({ ...form, name: form.name.trim(), path: form.path.trim(), args: form.args.trim(), description: form.description.trim() });
  };
  return (
    <Dialog title={app ? 'Dasturni tahrirlash' : 'Dastur qo‘shish'} onClose={onClose} wide>
      <form onSubmit={submit} style={{ display: 'contents' }}>
        <label className="field"><span>Nomi</span><input value={form.name} maxLength={60} onChange={(e) => set({ name: e.target.value })} required /></label>
        <label className="field"><span>Qisqa izoh (ixtiyoriy)</span><input value={form.description} maxLength={120} onChange={(e) => set({ description: e.target.value })} /></label>
        <label className="field"><span>.exe faylining to‘liq yo‘li yoki faqat nomi (masalan excel.exe: agent o‘zi topadi)</span><input className="mono" value={form.path} maxLength={400} placeholder="C:\Program Files\Dastur\dastur.exe" onChange={(e) => set({ path: e.target.value })} required minLength={3} /></label>
        <label className="field"><span>Ishga tushirish parametrlari (ixtiyoriy)</span><input className="mono" value={form.args} maxLength={400} onChange={(e) => set({ args: e.target.value })} /></label>
        <label className="field">
          <span>Belgi</span>
          <select value={form.icon} onChange={(e) => set({ icon: e.target.value as AppIcon })}>
            {APP_ICONS.map((i) => <option key={i} value={i}>{ICON_LABELS[i]}</option>)}
          </select>
        </label>
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
          <button className="btn prominent">{app ? 'Tayyor' : 'Qo‘shish'}</button>
        </div>
      </form>
    </Dialog>
  );
}

function AddGroupDialog({ onClose, onCreated }: { onClose: () => void; onCreated: (id: string) => void }) {
  const [name, setName] = useState('');
  const [error, setError] = useState('');
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    try {
      const g = await api<Group>('POST', '/api/groups', { name: name.trim() });
      onCreated(g.id);
    } catch (err) {
      setError((err as Error).message);
    }
  };
  return (
    <Dialog title="Guruh qo‘shish" onClose={onClose}>
      <form onSubmit={submit} style={{ display: 'contents' }}>
        <label className="field"><span>Guruh nomi</span><input value={name} maxLength={60} placeholder="Masalan: Kassa zali" onChange={(e) => setName(e.target.value)} required /></label>
        {error && <p className="error" role="alert">{error}</p>}
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
          <button className="btn prominent">Qo‘shish</button>
        </div>
      </form>
    </Dialog>
  );
}
