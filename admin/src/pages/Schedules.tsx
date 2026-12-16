import { useState, type FormEvent } from 'react';
import { api, COMMAND_LABELS, type Group, type Schedule } from '../api';
import { Dialog, useData } from '../ui';

const DAYS = ['Yak', 'Dush', 'Sesh', 'Chor', 'Pay', 'Jum', 'Shan'];
const SCHEDULABLE = ['reboot', 'shutdown', 'lock', 'logoff', 'restartShell', 'updateNow'];

const daysText = (days: number[]) =>
  days.length === 7 ? 'Har kuni' : [...days].sort().map((d) => DAYS[d]).join(', ');

export function Schedules() {
  const schedules = useData(() => api<Schedule[]>('GET', '/api/schedules'));
  const groups = useData(() => api<Group[]>('GET', '/api/groups'));
  const [adding, setAdding] = useState(false);
  const [error, setError] = useState('');

  const act = async (fn: () => Promise<unknown>) => {
    try {
      await fn();
      await schedules.reload();
    } catch (err) {
      setError((err as Error).message);
    }
  };

  return (
    <section className="main">
      <div className="row">
        <h1 className="grow">Jadval</h1>
        <button className="btn prominent" onClick={() => setAdding(true)}>Jadval Qo‘shish</button>
      </div>
      <p className="secondary small">
        Buyruq belgilangan vaqtda guruhdagi barcha kompyuterlarga yuboriladi. O‘sha paytda offline bo‘lgan kompyuter buyruqni 10 daqiqa ichida ulansa oladi, aks holda o‘tkazib yuboradi.
      </p>
      {(schedules.error || error) && <p className="error" role="alert">{schedules.error || error}</p>}
      <div className="table-wrap">
        {schedules.data?.length === 0 ? (
          <p className="empty">Hali jadval yo‘q. Masalan, har kuni 23:00 da kompyuterlarni o‘chirishni qo‘shing.</p>
        ) : (
          <table>
            <thead>
              <tr><th scope="col">Nomi</th><th scope="col">Buyruq</th><th scope="col">Guruh</th><th scope="col">Vaqt</th><th scope="col">Kunlar</th><th scope="col">Holat</th><th scope="col">Amallar</th></tr>
            </thead>
            <tbody>
              {(schedules.data ?? []).map((s) => (
                <tr key={s.id}>
                  <th scope="row">{s.name}</th>
                  <td>{COMMAND_LABELS[s.type] ?? s.type}</td>
                  <td>{s.groupName}</td>
                  <td>{s.timeOfDay}</td>
                  <td>{daysText(s.days)}</td>
                  <td className={s.enabled ? '' : 'secondary'}>{s.enabled ? 'Yoqilgan' : 'To‘xtatilgan'}</td>
                  <td>
                    <button className="btn plain small" onClick={() => act(() => api('PATCH', `/api/schedules/${s.id}`, { enabled: !s.enabled }))}>
                      {s.enabled ? 'To‘xtatish' : 'Yoqish'}
                    </button>
                    <button
                      className="btn plain small danger"
                      onClick={() => confirm(`«${s.name}» jadvali o‘chirilsinmi?`) && act(() => api('DELETE', `/api/schedules/${s.id}`))}
                    >
                      O‘chirish
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
      {adding && (
        <AddDialog
          groups={groups.data ?? []}
          onClose={() => setAdding(false)}
          onDone={() => {
            setAdding(false);
            void schedules.reload();
          }}
        />
      )}
    </section>
  );
}

function AddDialog({ groups, onClose, onDone }: { groups: Group[]; onClose: () => void; onDone: () => void }) {
  const [name, setName] = useState('');
  const [groupId, setGroupId] = useState(groups[0]?.id ?? '');
  const [type, setType] = useState('shutdown');
  const [timeOfDay, setTimeOfDay] = useState('23:00');
  const [days, setDays] = useState<number[]>([0, 1, 2, 3, 4, 5, 6]);
  const [error, setError] = useState('');
  const hasDelay = type === 'reboot' || type === 'shutdown';

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    try {
      await api('POST', '/api/schedules', {
        name: name.trim(),
        groupId: groupId || groups[0]?.id,
        type,
        payload: hasDelay ? { delaySec: 300 } : {},
        timeOfDay,
        days,
      });
      onDone();
    } catch (err) {
      setError((err as Error).message);
    }
  };

  return (
    <Dialog title="Jadval qo‘shish" onClose={onClose} wide>
      <form onSubmit={submit} style={{ display: 'contents' }}>
        <label className="field"><span>Nomi</span><input value={name} maxLength={60} placeholder="Masalan: Kechki o‘chirish" onChange={(e) => setName(e.target.value)} required /></label>
        <div className="form-grid">
          <label className="field">
            <span>Buyruq</span>
            <select value={type} onChange={(e) => setType(e.target.value)}>
              {SCHEDULABLE.map((t) => <option key={t} value={t}>{COMMAND_LABELS[t]}</option>)}
            </select>
          </label>
          <label className="field">
            <span>Guruh</span>
            <select value={groupId || groups[0]?.id} onChange={(e) => setGroupId(e.target.value)}>
              {groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
            </select>
          </label>
          <label className="field"><span>Vaqt (server vaqti bo‘yicha)</span><input type="time" value={timeOfDay} onChange={(e) => setTimeOfDay(e.target.value)} required /></label>
        </div>
        <fieldset style={{ border: 0, padding: 0, margin: 0 }}>
          <legend className="small secondary" style={{ padding: 0, marginBottom: 6 }}>Hafta kunlari</legend>
          <div className="row" style={{ gap: 14 }}>
            {DAYS.map((label, d) => (
              <label key={d} className="check">
                <input type="checkbox" checked={days.includes(d)} onChange={(e) => setDays(e.target.checked ? [...days, d] : days.filter((x) => x !== d))} />
                <span>{label}</span>
              </label>
            ))}
          </div>
        </fieldset>
        {hasDelay && <p className="small secondary">Foydalanuvchi ekranida 5 daqiqa oldin ogohlantirish chiqadi.</p>}
        {error && <p className="error" role="alert">{error}</p>}
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
          <button className="btn prominent" disabled={days.length === 0}>Qo‘shish</button>
        </div>
      </form>
    </Dialog>
  );
}
