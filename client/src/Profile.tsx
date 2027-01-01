import { useState, type FormEvent, type ReactNode } from 'react';
import { Button, Link } from '@fluentui/react-components';
import { LinkDismiss20Regular, SignOut20Regular } from '@fluentui/react-icons';
import { errorText, type Api } from './api.ts';
import { GoogleProfile } from './Connection.tsx';
import { endurainBaseUrl } from './exercise.ts';
import { dateLabel, type Dashboard, type WorkoutProvider } from './health.ts';
import { useNavigation } from './navigation.tsx';
import { DashboardTabs } from './Overview.tsx';
import { StravaProfile } from './Strava.tsx';
import { WithingsProfile } from './Withings.tsx';
import './profile.css';

interface Props {
  api: Api;
  dashboard: Dashboard;
  changed: (latest: Dashboard) => void;
  controls: ReactNode;
  busy: boolean;
  signOut: () => void;
}

export function Profile({ api, dashboard, changed, controls, busy, signOut }: Props) {
  const { link } = useNavigation();
  const connected = dashboard.endurainUrl;
  const history = dashboard.endurain;
  const [saving, setPending] = useState(false);
  const pending = saving || busy;
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState('');
  const [primaryChoice, setPrimaryChoice] = useState<string>();
  const [selection, setSelection] = useState<WorkoutProvider>();
  const primary = primaryChoice ?? dashboard.primaryProvider;
  const workouts = selection ?? dashboard.workoutProvider;
  const switching = workouts !== dashboard.workoutProvider || primary !== dashboard.primaryProvider;

  async function selectProviders() {
    if (pending || !switching) return;
    setPending(true);
    setNotice('');
    setError(null);
    try {
      await api.selectProviders(primary, workouts);
      changed(await api.dashboard());
      setPrimaryChoice(undefined);
      setSelection(undefined);
    } catch (cause) {
      setError(errorText(cause));
    } finally { setPending(false); }
  }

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
    <>
      <div className="dashboard-bar"><DashboardTabs /></div>
      <div className="overview-head" data-view="profile">
        <div>
          <h1>Profile</h1>
          <p className="profile-identity">{dashboard.userName} · {dashboard.timeZone}</p>
        </div>
        {controls}
      </div>
      <div className="profile-page">
        <div className="profile-card">
          <div className="provider-settings">
            <label>Primary health provider
              <select value={primary} disabled={pending} onChange={e => setPrimaryChoice(e.currentTarget.value)}>
                {dashboard.primaryProviders.map(provider => (
                  <option key={provider.id} value={provider.id} disabled={!provider.available}>
                    {provider.name}{!provider.available && ' (not available)'}
                  </option>
                ))}
              </select>
            </label>
          </div>
          <GoogleProfile api={api} dashboard={dashboard} busy={pending} />
        </div>
        <div className="profile-column">
          <section className="profile-card" aria-labelledby="workout-sources">
            <div className="provider-settings">
              <h2 id="workout-sources">Workout source</h2>
              <label>Additional workouts
                <select disabled={pending || dashboard.endurainRunning} value={workouts}
                  onChange={e => { setSelection(e.currentTarget.value as WorkoutProvider); setNotice(''); setError(null); }}>
                  <option value="none">None</option>
                  <option value="endurain">Endurain{dashboard.hasSavedEndurain && ' (saved)'}</option>
                  <option value="strava">Strava imports</option>
                </select>
              </label>
              <p>Google Health workouts stay visible. Switching the extra source pauses and hides its imports without deleting them.</p>
              {dashboard.endurainRunning && <p>Finish or stop the Endurain sync to switch sources.</p>}
              {switching && <>
                {dashboard.strava?.receiving && <p>Switching away from Strava also revokes your delivery key.</p>}
                <div className="endurain-buttons">
                  <Button appearance="primary" disabled={pending || dashboard.endurainRunning} onClick={selectProviders}>
                    {pending ? 'Saving…' : 'Save sources'}
                  </Button>
                  <Button disabled={pending} onClick={() => { setPrimaryChoice(undefined); setSelection(undefined); setError(null); }}>Cancel</Button>
                </div>
              </>}
              {error && switching && <p role="alert" className="error-text">{error}</p>}
            </div>
            {!switching && dashboard.strava && (
              <StravaProfile api={api} status={dashboard.strava} timeZone={dashboard.timeZone}
                changed={changed} pending={pending} setPending={setPending} />
            )}
            {!switching && dashboard.workoutProvider === 'endurain' && <form className="endurain-form" onSubmit={update} autoComplete="off">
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
            </form>}
          </section>
          <WithingsProfile dashboard={dashboard} api={api} changed={changed} />
          <section className="profile-card" aria-label="Account actions">
            <h2>Account</h2>
            <p>Signing out leaves your connections and scheduled syncs running. Disconnecting removes all your data from this server.</p>
            <div className="profile-actions">
              <Button disabled={pending} icon={<SignOut20Regular />} onClick={signOut}>Sign out</Button>
              <Button as="a" disabled={pending} icon={<LinkDismiss20Regular />} className="delete-button"
                {...link({ panel: 'disconnect' }, { modal: true })}>Disconnect and delete data</Button>
            </div>
          </section>
        </div>
      </div>
    </>
  );
}
