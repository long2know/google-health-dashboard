import { useState, type FormEvent } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle, Link } from '@fluentui/react-components';
import { Dismiss20Regular } from '@fluentui/react-icons';
import { errorText, type Api } from './api.ts';
import { endurainBaseUrl } from './exercise.ts';
import { dateLabel, type Dashboard } from './health.ts';
import { WithingsProfile } from './Withings.tsx';

interface Props {
  api: Api;
  dashboard: Dashboard;
  changed: (latest: Dashboard) => void;
  updateDashboard: (dashboard: Dashboard) => void;
  close: () => void;
}

export function Profile({ api, dashboard, changed, updateDashboard, close }: Props) {
  const connected = dashboard.endurainUrl;
  const history = dashboard.endurain;
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState('');

  async function update(event?: FormEvent<HTMLFormElement>) {
    event?.preventDefault();
    if (pending) return;
    setPending(true);
    setError(null);
    setNotice('');
    try {
      if (event) {
        const form = event.currentTarget;
        const address = endurainBaseUrl((form.elements.namedItem('site') as HTMLInputElement).value);
        if (!address?.startsWith('https://')) throw new Error('Enter the HTTPS address of your Endurain website.');
        const key = form.elements.namedItem('key') as HTMLInputElement;
        await api.connectEndurain(address, key.value.trim());
        key.value = '';
        changed(await api.dashboard());
        setNotice('Connected. Your imported activities appear in Fitness.');
      } else {
        await api.disconnectEndurain();
        changed(await api.dashboard());
        setNotice('Disconnected. The Endurain key and imported activities were removed from this dashboard.');
      }
    } catch (cause) {
      setError(errorText(cause));
    } finally { setPending(false); }
  }

  async function sync() {
    if (pending || dashboard.endurainRunning) return;
    setPending(true);
    setError(null);
    setNotice('');
    try { changed(await api.syncEndurain()); }
    catch (cause) { setError(errorText(cause)); }
    finally { setPending(false); }
  }

  return (
    <Dialog open onOpenChange={(_, state) => { if (!state.open && !pending) close(); }}>
      <DialogSurface className="connection-panel endurain-profile">
        <DialogBody>
          <DialogTitle action={<Button appearance="subtle" aria-label="Close" icon={<Dismiss20Regular />} disabled={pending} onClick={close} />}>
            Profile
          </DialogTitle>
          <DialogContent className="panel-content">
            <strong>{dashboard.userName}</strong>
            <WithingsProfile dashboard={dashboard} api={api} changed={updateDashboard} />
            <form className="endurain-form" onSubmit={update} autoComplete="off">
              <div><h2>Endurain</h2>
                <p>{connected ? `Connected to ${connected}` : 'Not connected'}</p>
                {history && <p>{history.imported.toLocaleString()} imported · {history.matched.toLocaleString()} matched to Google
                  {history.pending && ' · More history pending'}
                  {history.from && history.through && <> · Checked {dateLabel(history.from, { dateStyle: 'medium' })} – {dateLabel(history.through, { dateStyle: 'medium' })}</>}
                  {history.lastSyncedAt && <> · Last synced {new Date(history.lastSyncedAt).toLocaleString('en-US', {
                    timeZone: dashboard.timeZone, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit',
                  })}</>}</p>}
                {history?.error && <p className="error-text" role="alert">{history.error}</p>}
              </div>
              <p>In Endurain open <strong>Settings → Security → Sessions &amp; access → API keys</strong>.
                Create a key with only <strong>activities:read</strong>.{' '}
                <Link href="https://docs.endurain.com/integrate/api-keys/" target="_blank" rel="noopener noreferrer">Key setup</Link>
              </p>
              <label>Endurain website
                <input required name="site" type="url" inputMode="url" spellCheck={false} maxLength={512}
                  placeholder="https://fitness.example.org" defaultValue={connected ?? dashboard.layout?.endurainBaseUrl ?? ''} />
              </label>
              <label>{connected ? 'Replacement API key' : 'API key'}
                <input required name="key" type="password" autoComplete="new-password" spellCheck={false}
                  maxLength={256} placeholder={connected ? 'Enter a new key to change the connection' : 'Paste your Endurain key'} />
              </label>
              <p>This dashboard encrypts your key and imports your Endurain activity summaries independently of Google.
                Workouts appear once when matched. Maps and sensor readings load on demand.
                Nothing is uploaded to Endurain or Strava.</p>
              {connected && <p>Disconnecting or replacing your connection clears imported summaries, not original activities or manual links.</p>}
              {error && <p role="alert" className="error-text">{error}</p>}
              {notice && <output>{notice}</output>}
              <div className="endurain-buttons">
                {connected && <Button type="button" disabled={pending || dashboard.endurainRunning}
                  onClick={sync}>Sync Endurain</Button>}
                {connected && <Button type="button" disabled={pending} onClick={() => update()}>Disconnect Endurain</Button>}
                <Button type="submit" appearance="primary" disabled={pending}>{pending ? 'Working…' : 'Test and save'}</Button>
              </div>
            </form>
          </DialogContent>
          <DialogActions>
            <Button type="button" disabled={pending} onClick={close}>Done</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
