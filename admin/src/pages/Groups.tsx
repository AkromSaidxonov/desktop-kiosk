import { useEffect, useState, type FormEvent } from 'react';
import { api, APP_ICONS, type AllowedApp, type AppIcon, type Group, type Policy } from '../api';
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
};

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

export function Groups() {
  const groups = useData(() => api<Group[]>('GET', '/api/groups'));
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [baseline, setBaseline] = useState('');
  const [appDialog, setAppDialog] = useState<{ index: number | null } | null>(null);
  const [adding, setAdding] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');

  const selected = groups.data?.find((g) => g.id === selectedId) ?? groups.data?.[0] ?? null;

  // Guruh almashganda yoki serverdan yangi versiya kelganda qoralamani qayta to'ldiramiz.
  useEffect(() => {
    if (!selected) return;
    const d = toDraft(selected);
    setDraft(d);
    setBaseline(JSON.stringify(d));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selected?.id, selected?.policyVersion, selected?.name, selected?.channel]);

  if (!groups.data || !selected || !draft) {
    return <section className="main"><h1>Guruhlar va dasturlar</h1>{groups.error && <p className="error" role="alert">{groups.error}</p>}</section>;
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
      <div className="row">
        <h1 className="grow">Guruhlar va dasturlar</h1>
        <button className="btn" onClick={() => setAdding(true)}>Guruh Qo‘shish</button>
        <button className="btn prominent" disabled={!dirty} onClick={save}>Saqlash</button>
      </div>
      <p className="secondary small">Har bir kompyuter bitta guruhga kiradi. Ruxsat etilgan dasturlar va cheklovlar guruh bo‘yicha belgilanadi.</p>

      <div className="segmented" role="group" aria-label="Guruh" style={{ flexWrap: 'wrap', alignSelf: 'flex-start' }}>
        {groups.data.map((g) => (
          <button
            key={g.id}
            aria-pressed={g.id === selected.id}
            onClick={() => {
              if (dirty && !confirm('Saqlanmagan o‘zgarishlar bor. Boshqa guruhga o‘tilsinmi?')) return;
              setSelectedId(g.id);
              setMessage('');
              setError('');
            }}
          >
            {g.name} ({g.deviceCount})
          </button>
        ))}
      </div>

      {message && <p className="small status ok" role="status">{message}</p>}
      {error && <p className="error" role="alert">{error}</p>}

      <div className="card form-grid">
        <label className="field"><span>Guruh nomi</span><input value={draft.name} maxLength={60} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></label>
        <label className="field"><span>Kiosk ekranidagi tashkilot nomi</span><input value={draft.policy.companyName} maxLength={60} onChange={(e) => setPolicy({ companyName: e.target.value })} /></label>
        <label className="field">
          <span>Yangilanish kanali</span>
          <select value={draft.channel} onChange={(e) => setDraft({ ...draft, channel: e.target.value as Draft['channel'] })}>
            <option value="stable">Asosiy (stable)</option>
            <option value="test">Sinov (test): yangi versiyalar avval shu yerga chiqadi</option>
          </select>
        </label>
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
                setSelectedId(null);
                await groups.reload();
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
      {adding && (
        <AddGroupDialog
          onClose={() => setAdding(false)}
          onCreated={async (id) => {
            setAdding(false);
            await groups.reload();
            setSelectedId(id);
          }}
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
        <label className="field"><span>.exe faylining kiosk kompyuteridagi to‘liq yo‘li</span><input className="mono" value={form.path} maxLength={400} placeholder="C:\Program Files\Dastur\dastur.exe" onChange={(e) => set({ path: e.target.value })} required minLength={3} /></label>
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
