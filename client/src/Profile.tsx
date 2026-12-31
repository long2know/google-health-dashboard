import { useState, type FormEvent } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle, Link } from '@fluentui/react-components';
import { Dismiss20Regular } from '@fluentui/react-icons';
import { errorText, type Api } from './api.ts';
import { endurainBaseUrl } from './exercise.ts';
import type { Dashboard } from './health.ts';
import { WithingsProfile } from './Withings.tsx';

interface Props {
  api: Api;
  dashboard: Dashboard;
  changed: (address: string | null) => void;
  updateDashboard: (dashboard: Dashboard) => void;
  close: () => void;
}

export function Profile({ api, dashboard, changed, updateDashboard, close }: Props) {
  const connected = dashboard.endurainUrl;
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
        changed(address);
        setNotice('Connected. Open a workout to see matching Endurain details.');
      } else {
        await api.disconnectEndurain();
        changed(null);
        setNotice('Disconnected. Your Endurain key was removed from this dashboard.');
      }
    } catch (cause) {
      setError(errorText(cause));
    } finally { setPending(false); }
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
              <p>This dashboard verifies and encrypts your key. It uses a three-day window around the workout date to find matching activities
                on your site and display their GPS tracks, heart rate, other recorded measurements and original Strava links.
                Nothing is uploaded to Endurain or Strava.</p>
              {connected && <p>Disconnecting removes this dashboard’s key, not the original activities or your manual links.</p>}
              {error && <p role="alert" className="error-text">{error}</p>}
              {notice && <output>{notice}</output>}
              <div className="endurain-buttons">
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
