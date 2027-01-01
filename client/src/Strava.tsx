import { useState, type FormEvent } from 'react';
import { Button, Link } from '@fluentui/react-components';
import { errorText, type Api } from './api.ts';
import type { Dashboard, StravaStatus } from './health.ts';

interface Props {
  api: Api;
  status: StravaStatus;
  timeZone: string;
  changed: (dashboard: Dashboard) => void;
  pending: boolean;
  setPending: (value: boolean) => void;
}

export function StravaProfile({ api, status, timeZone, changed, pending, setPending }: Props) {
  const [file, setFile] = useState<File>();
  const [token, setToken] = useState('');
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const [confirmClear, setConfirmClear] = useState(false);

  async function run(action: () => Promise<string>) {
    if (pending) return;
    setPending(true);
    setError('');
    setNotice('');
    setConfirmClear(false);
    try {
      const message = await action();
      changed(await api.dashboard());
      setNotice(message);
    } catch (cause) {
      setError(errorText(cause));
    } finally { setPending(false); }
  }

  function upload(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!file) return;
    if (file.size === 0 || file.size > 8 * 1024 * 1024) {
      setError('Choose a non-empty CSV or JSON file up to 8 MiB.');
      return;
    }
    const form = event.currentTarget;
    void run(async () => {
      await api.importStrava(file);
      form.reset();
      setFile(undefined);
      return 'Import complete. Open Fitness to see your workouts.';
    });
  }

  return (
    <section className="strava-profile" aria-label="Strava imports">
      <div>
        <h2>Strava imports</h2>
        <p>{status.imported.toLocaleString()} workouts · {status.matched.toLocaleString()} matched to Google
          {status.lastImportedAt && <> · Last import: {status.lastImportCount.toLocaleString()} on{' '}
            {new Date(status.lastImportedAt).toLocaleString('en-US', { timeZone, dateStyle: 'medium', timeStyle: 'short' })}</>}
        </p>
      </div>
      <p>Choose <strong>activities.csv</strong> from your unzipped{' '}
        <Link href="https://support.strava.com/en-us/articles/15401919-how-do-i-export-my-strava-data"
          target="_blank" rel="noopener noreferrer">Strava export</Link> (English) or an Agent Automation JSON activity list.
        Matching uses the workout time, activity type and measurements. Importing the same ID updates it in place.</p>
      <form onSubmit={upload}>
        <label>Workout summaries (up to 8 MiB)
          <input type="file" accept=".csv,.json" disabled={pending} onChange={e => {
            setFile(e.currentTarget.files?.[0]); setError(''); setNotice('');
          }} />
        </label>
        <div className="endurain-buttons">
          <Button type="submit" appearance="primary" disabled={pending || !file}>Import workouts</Button>
        </div>
      </form>
      <details>
        <summary>Automatic delivery · {status.receiving ? 'Enabled' : 'Off'}</summary>
        <div className="strava-inbox">
          <p>Agent Automation can send summaries to this server. Use a webhook connection with the URL below
            and a bearer key. The key can add or update your Strava workouts, not read or delete them.{' '}
            <Link href="https://github.com/long2know/health-dashboard#strava-imports" target="_blank" rel="noopener noreferrer">Setup guide</Link>
          </p>
          <label>Webhook URL<input readOnly value={status.inboxUrl} onFocus={e => e.currentTarget.select()} /></label>
          {token && status.receiving && <label>Delivery key · Copy now, shown only once
            <input readOnly value={token} autoComplete="off" spellCheck={false} onFocus={e => e.currentTarget.select()} />
          </label>}
          <div className="endurain-buttons">
            <Button disabled={pending} onClick={() => run(async () => {
              setToken(await api.issueStravaKey());
              return 'Delivery enabled. Only the newest key is valid.';
            })}>{status.receiving ? 'Replace delivery key' : 'Create delivery key'}</Button>
            {status.receiving && <Button disabled={pending} onClick={() => run(async () => {
              await api.revokeStravaKey();
              setToken('');
              return 'Key revoked. Imported workouts were kept.';
            })}>Revoke key</Button>}
          </div>
        </div>
      </details>
      {status.imported > 0 && <div className="endurain-buttons">
        {confirmClear ? <>
          <p>Remove all Strava summaries from this dashboard and revoke the delivery key? Original recordings and saved links stay intact.</p>
          <Button disabled={pending} className="delete-button" onClick={() => run(async () => {
            await api.clearStrava();
            setToken('');
            return 'Removed Strava imports and disabled automatic delivery.';
          })}>Confirm removal</Button>
          <Button disabled={pending} onClick={() => setConfirmClear(false)}>Cancel</Button>
        </> : <Button disabled={pending} onClick={() => setConfirmClear(true)}>Remove Strava imports</Button>}
      </div>}
      {pending && <output>Saving…</output>}
      {notice && <output>{notice}</output>}
      {error && <p role="alert" className="error-text">{error}</p>}
    </section>
  );
}
