import { useEffect, useState } from 'react';
import { authEvents, getToken, setToken } from './api';
import { Icon } from './icons';
import { Audit } from './pages/Audit';
import { Devices } from './pages/Devices';
import { Groups } from './pages/Groups';
import { Login } from './pages/Login';
import { Releases } from './pages/Releases';
import { Schedules } from './pages/Schedules';

const PAGES = [
  { id: 'devices', label: 'Kompyuterlar', icon: 'monitor', view: Devices },
  { id: 'groups', label: 'Guruhlar va dasturlar', icon: 'shield', view: Groups },
  { id: 'releases', label: 'Yangilanishlar', icon: 'refresh', view: Releases },
  { id: 'schedules', label: 'Jadval', icon: 'clock', view: Schedules },
  { id: 'audit', label: 'Buyruqlar jurnali', icon: 'log', view: Audit },
] as const;

const pageFromHash = () => PAGES.find((p) => `#${p.id}` === location.hash)?.id ?? 'devices';

export function App() {
  const [authed, setAuthed] = useState(() => getToken() !== null);
  const [page, setPage] = useState<string>(pageFromHash);

  useEffect(() => {
    const onLogout = () => setAuthed(false);
    const onHash = () => setPage(pageFromHash());
    authEvents.addEventListener('logout', onLogout);
    window.addEventListener('hashchange', onHash);
    return () => {
      authEvents.removeEventListener('logout', onLogout);
      window.removeEventListener('hashchange', onHash);
    };
  }, []);

  if (!authed) return <Login onDone={() => setAuthed(true)} />;

  const View = PAGES.find((p) => p.id === page)?.view ?? Devices;
  return (
    <div className="shell">
      <nav className="sidebar" aria-label="Asosiy bo‘limlar">
        <div className="brand">
          <Icon name="monitor" size={26} />
          Kiosk Nazorat
        </div>
        {PAGES.map((p) => (
          <button
            key={p.id}
            className="nav"
            aria-current={p.id === page ? 'page' : undefined}
            onClick={() => {
              location.hash = p.id;
            }}
          >
            <Icon name={p.icon} />
            {p.label}
          </button>
        ))}
        <div className="sidebar-foot">
          <span>Administrator</span>
          <button
            className="btn plain small"
            onClick={() => {
              setToken(null);
              setAuthed(false);
            }}
          >
            Chiqish
          </button>
        </div>
      </nav>
      <div className="content">
        <View />
      </div>
    </div>
  );
}
