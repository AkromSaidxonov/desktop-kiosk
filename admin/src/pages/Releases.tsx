import { useState, type FormEvent } from 'react';
import { api, type Release } from '../api';
import { Dialog, formatDateTime, formatSize, useData } from '../ui';

export function Releases() {
  const releases = useData(() => api<Release[]>('GET', '/api/releases'));
  const [uploading, setUploading] = useState(false);
  const [error, setError] = useState('');

  return (
    <section className="main">
      <div className="row">
        <h1 className="grow">Yangilanishlar</h1>
        <button className="btn prominent" onClick={() => setUploading(true)}>Versiya Yuklash</button>
      </div>
      <p className="secondary small">
        Kompyuterlar o‘z guruhining kanalidagi eng yangi versiyani avtomatik o‘rnatadi. Avval «Sinov» kanaliga yuklab, bir-ikki kompyuterda tekshiring, keyin «Asosiy» kanalga chiqaring.
      </p>
      {(releases.error || error) && <p className="error" role="alert">{releases.error || error}</p>}
      <div className="table-wrap">
        {releases.data?.length === 0 ? (
          <p className="empty">Hali versiya yuklanmagan.</p>
        ) : (
          <table>
            <thead>
              <tr><th scope="col">Versiya</th><th scope="col">Kanal</th><th scope="col">Imzo</th><th scope="col">Hajmi</th><th scope="col">Yuklangan</th><th scope="col">Izoh</th><th scope="col">Amallar</th></tr>
            </thead>
            <tbody>
              {(releases.data ?? []).map((r) => (
                <tr key={r.id}>
                  <th scope="row">{r.version}</th>
                  <td>{r.channel === 'stable' ? 'Asosiy' : 'Sinov'}</td>
                  <td>{r.signed ? <span className="status ok">Imzolangan</span> : <span className="status bad">Imzosiz: agentlar o‘rnatmaydi</span>}</td>
                  <td>{formatSize(r.size)}</td>
                  <td className="secondary">{formatDateTime(r.createdAt)}</td>
                  <td className="wrap">{r.notes}</td>
                  <td>
                    <button
                      className="btn plain small danger"
                      onClick={async () => {
                        if (!confirm(`${r.version} versiyasi o‘chirilsinmi? O‘rnatib bo‘lgan kompyuterlarga ta’sir qilmaydi.`)) return;
                        try {
                          await api('DELETE', `/api/releases/${r.id}`);
                          await releases.reload();
                        } catch (err) {
                          setError((err as Error).message);
                        }
                      }}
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
      {uploading && (
        <UploadDialog
          onClose={() => setUploading(false)}
          onDone={() => {
            setUploading(false);
            void releases.reload();
          }}
        />
      )}
    </section>
  );
}

function UploadDialog({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const [version, setVersion] = useState('');
  const [channel, setChannel] = useState('test');
  const [signature, setSignature] = useState('');
  const [notes, setNotes] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!file) return;
    setBusy(true);
    setError('');
    const form = new FormData();
    form.set('version', version.trim());
    form.set('channel', channel);
    form.set('signature', signature.trim());
    form.set('notes', notes.trim());
    form.set('file', file); // Fayl oxirida: server avval maydonlarni o'qiydi.
    try {
      await api('POST', '/api/releases', form);
      onDone();
    } catch (err) {
      setError((err as Error).message);
      setBusy(false);
    }
  };

  return (
    <Dialog title="Yangi versiya yuklash" onClose={onClose} wide>
      <form onSubmit={submit} style={{ display: 'contents' }}>
        <div className="form-grid">
          <label className="field"><span>Versiya</span><input value={version} placeholder="1.2.0" pattern="\d+\.\d+\.\d+" onChange={(e) => setVersion(e.target.value)} required /></label>
          <label className="field">
            <span>Kanal</span>
            <select value={channel} onChange={(e) => setChannel(e.target.value)}>
              <option value="test">Sinov</option>
              <option value="stable">Asosiy</option>
            </select>
          </label>
        </div>
        <label className="field"><span>Paket (publish.ps1 yaratgan .zip)</span><input type="file" accept=".zip" onChange={(e) => setFile(e.target.files?.[0] ?? null)} required /></label>
        <label className="field">
          <span>Imzo (sign-release.mjs chiqargan satr)</span>
          <textarea value={signature} rows={3} onChange={(e) => setSignature(e.target.value)} placeholder="Base64 ko‘rinishidagi ECDSA imzo" />
        </label>
        <label className="field"><span>Izoh (ixtiyoriy)</span><input value={notes} maxLength={2000} onChange={(e) => setNotes(e.target.value)} /></label>
        {error && <p className="error" role="alert">{error}</p>}
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Bekor Qilish</button>
          <button className="btn prominent" disabled={busy || !file}>{busy ? 'Yuklanmoqda…' : 'Yuklash'}</button>
        </div>
      </form>
    </Dialog>
  );
}
