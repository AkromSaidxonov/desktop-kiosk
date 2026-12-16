import { api, COMMAND_LABELS, type AuditEntry } from '../api';
import { formatDateTime, useData } from '../ui';

const ACTIONS: Record<string, string> = {
  login: 'Tizimga kirdi',
  'device.enroll': 'Kompyuter ro‘yxatdan o‘tdi',
  'device.update': 'Kompyuter tahrirlandi',
  'device.delete': 'Kompyuter ro‘yxatdan chiqarildi',
  'device.help-request': 'Yordam so‘raldi',
  'group.create': 'Guruh yaratildi',
  'group.update': 'Guruh siyosati o‘zgartirildi',
  'group.delete': 'Guruh o‘chirildi',
  'enrollment-key.create': 'O‘rnatish kaliti yaratildi',
  'enrollment-key.delete': 'O‘rnatish kaliti o‘chirildi',
  'release.create': 'Versiya yuklandi',
  'release.delete': 'Versiya o‘chirildi',
  'schedule.create': 'Jadval qo‘shildi',
  'schedule.update': 'Jadval o‘zgartirildi',
  'schedule.delete': 'Jadval o‘chirildi',
};

function actionText(action: string): string {
  if (ACTIONS[action]) return ACTIONS[action];
  const cmd = action.split('.').pop() ?? '';
  const label = COMMAND_LABELS[cmd];
  if (action.startsWith('command.') && label) return `Buyruq: ${label}`;
  if (action.startsWith('group.command.') && label) return `Guruhga buyruq: ${label}`;
  if (action.startsWith('schedule.run.') && label) return `Jadval bo‘yicha: ${label}`;
  return action;
}

function detailsText(details: Record<string, unknown>): string {
  return Object.entries(details)
    .map(([k, v]) => `${k}: ${typeof v === 'object' ? JSON.stringify(v) : String(v)}`)
    .join(', ');
}

export function Audit() {
  const log = useData(() => api<AuditEntry[]>('GET', '/api/audit?limit=200'), 10_000);
  return (
    <section className="main">
      <h1>Buyruqlar jurnali</h1>
      <p className="secondary small">Kim, qachon, qaysi kompyuterga nima qilgani. So‘nggi 200 ta yozuv.</p>
      {log.error && <p className="error" role="alert">{log.error}</p>}
      <div className="table-wrap">
        <table>
          <thead>
            <tr><th scope="col">Vaqt</th><th scope="col">Kim</th><th scope="col">Amal</th><th scope="col">Tafsilot</th></tr>
          </thead>
          <tbody>
            {(log.data ?? []).map((e) => (
              <tr key={e.id}>
                <td className="secondary">{formatDateTime(e.createdAt)}</td>
                <td>{e.actor}</td>
                <th scope="row">{actionText(e.action)}</th>
                <td className="wrap small">{detailsText(e.details)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}
