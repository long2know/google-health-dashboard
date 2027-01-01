import {
  Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface,
  DialogTitle, Link, Spinner,
} from '@fluentui/react-components';
import {
  ArrowRight20Regular, Dismiss20Regular, Eye20Regular, Food24Regular, HeartPulse24Regular,
  LeafTwo24Regular, Map24Regular, PersonWalking24Regular, Settings20Regular, ShieldCheckmark20Regular, WeatherMoon24Regular,
} from '@fluentui/react-icons';
import type { Api } from './api.ts';
import { connectionState, grants, permissions, optionalGrants, standardGrants, type Dashboard, type Grant } from './health.ts';
import { Landscape } from './Landscape.tsx';
import { HistoryImport, SyncHistory, type HistoryControls } from './SyncHistory.tsx';
import { useNavigation } from './navigation.tsx';

export type Panel = 'privacy' | 'reconnect' | 'setup' | 'disconnect' | 'history';

const titles = {
  privacy: 'Data & privacy',
  reconnect: 'Reconnect Google Health',
  setup: 'Set up Google sign-in',
  disconnect: 'Disconnect and delete data?',
  history: 'Sync history',
};

function GrantStatus({ dashboard, grant }: { dashboard: Dashboard; grant: Grant }) {
  const shared = dashboard.grants.includes(grant);
  const active = shared && dashboard.configured && dashboard.connected && !dashboard.reconnectRequired;
  return <span className="grant-status" data-shared={active}>
    {active ? 'Shared' : shared ? 'Previously shared' : 'Not shared'}
  </span>;
}

function ConnectForm({ api, dashboard, mode = 'setup', busy = false }: {
  api: Api; dashboard: Dashboard; mode?: 'setup' | 'reconnect' | 'profile'; busy?: boolean;
}) {
  const { remember } = useNavigation();
  const action = !dashboard.signedIn ? 'Continue with Google'
    : connectionState(dashboard).linked ? 'Reconnect Google Health' : 'Connect Google Health';
  return (
    <form method="post" action={api.connectAction} onSubmit={event => {
      if (busy) event.preventDefault();
      else remember('google');
    }}>
      <input type="hidden" name="timeZone" value={Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'} />
      {mode !== 'setup' && (
        <fieldset className="optional-grants" disabled={busy}>
          <legend>Additional read permissions</legend>
          {mode === 'profile' && <p>Select the permissions to request or keep, then reconnect to apply them.</p>}
          {optionalGrants.map(grant => (
            <label key={grant} data-category={grant}>
              <input name="category" type="checkbox" value={grant} defaultChecked={dashboard.grants.includes(grant)} />
              <span><strong>{permissions[grant].name}</strong> · {permissions[grant].detail}</span>
              {mode === 'profile' && <GrantStatus dashboard={dashboard} grant={grant} />}
            </label>
          ))}
          <p>Only select categories enabled for this installation.{' '}
            <Link href="https://github.com/long2know/health-dashboard#enable-gps-tracks" target="_blank" rel="noopener noreferrer">
              GPS setup guide
            </Link>
          </p>
          <p>Reducing access can clear cached Google readings here, not the originals. Manage existing access in{' '}
            <Link href="https://myaccount.google.com/connections" target="_blank" rel="noopener noreferrer">
              Google Account connections
            </Link>.
          </p>
        </fieldset>
      )}
      <Button type="submit" disabled={busy} appearance="primary" size="large" icon={<ArrowRight20Regular />} iconPosition="after">
        {action}
      </Button>
    </form>
  );
}

const permissionIcons = {
  activity: PersonWalking24Regular,
  location: Map24Regular,
  sleep: WeatherMoon24Regular,
  metrics: HeartPulse24Regular,
  nutrition: Food24Regular,
  mindfulness: LeafTwo24Regular,
  ecg: HeartPulse24Regular,
  rhythm: HeartPulse24Regular,
  android: HeartPulse24Regular,
  withings: HeartPulse24Regular,
};

function Permissions({ dashboard, categories }: { dashboard?: Dashboard; categories?: Grant[] }) {
  const visible = categories ?? (dashboard ? grants.filter(g => standardGrants.includes(g) || dashboard.grants.includes(g)) : standardGrants);
  return (
    <ul className="permissions">
      {visible.map(grant => {
        const Icon = permissionIcons[grant];
        return (
          <li key={grant} data-category={grant}>
            <span className="tile"><Icon /></span>
            <div>
              <strong>{permissions[grant].name}</strong>
              <p>{permissions[grant].detail}</p>
            </div>
            {dashboard && <GrantStatus dashboard={dashboard} grant={grant} />}
          </li>
        );
      })}
    </ul>
  );
}

export function GoogleProfile({ dashboard, api, busy }: { dashboard: Dashboard; api: Api; busy: boolean }) {
  const { linked, canSync, errorAction } = connectionState(dashboard);
  const status = !dashboard.configured ? 'Not configured' : !linked ? 'Not connected'
    : !canSync ? 'Reconnect required' : errorAction === 'reconnect' ? 'Review permissions'
    : !dashboard.connected ? 'Account not linked' : errorAction === 'enable-api' ? 'API disabled' : 'Connected';
  return (
    <section className="google-profile" aria-label="Google Health">
      <div className="google-heading">
        <h2>Google Health</h2>
        <span className="connection-status" data-shared={canSync && dashboard.connected && !errorAction}
          aria-live="polite">{status}</span>
      </div>
      <p>Google Health access is <strong>read-only</strong>.
        {dashboard.configured && <> These three categories are always requested. Choose what to share
          on Google’s consent screen using the same account.</>}</p>
      <Permissions dashboard={dashboard} categories={dashboard.configured ? standardGrants : grants} />
      {dashboard.configured && <ConnectForm api={api} dashboard={dashboard} mode="profile" busy={busy} />}
    </section>
  );
}

interface SetupProps {
  api: Api;
  dashboard: Dashboard;
  preview: () => void;
  openSetup: () => void;
}

export function Setup({ api, dashboard, preview, openSetup }: SetupProps) {
  return (
    <div className="setup">
      <div className="hero">
        <div className="hero-copy">
          <h1>Your health,<br /><span>in one view.</span></h1>
          <p className="lede">
            Explore your day, fitness, sleep and health with personal goals and trends up to a year.
          </p>
          <div className="disclosure">
            <ShieldCheckmark20Regular />
            <p>
              {dashboard.configured ? (
                <><strong>Read-only access.</strong> The first import starts 90 days back. This server keeps imported history encrypted without an age limit. You can import older history after sign-in.</>
              ) : (
                <><strong>Google sign-in isn’t set up yet.</strong> Explore with fictional readings, or configure read-only Google Health access to see your own data.</>
              )}{' '}
              First, set up the Google Health mobile app with the same personal Google Account you’ll use here.
            </p>
          </div>
          <div className="hero-actions">
            {dashboard.configured && <ConnectForm api={api} dashboard={dashboard} />}
            <Button size="large" icon={<Eye20Regular />} appearance={dashboard.configured ? 'secondary' : 'primary'} onClick={preview}>
              Preview sample data
            </Button>
            {!dashboard.configured && (
              <Button size="large" icon={<Settings20Regular />} onClick={openSetup}>Set up Google sign-in</Button>
            )}
          </div>
        </div>
        <Landscape />
      </div>
      <Permissions />
    </div>
  );
}

function SetupGuide({ redirectUri }: { redirectUri: string }) {
  return (
    <>
      <p>Use the <strong>same Google Cloud project</strong> for all steps. Google sign-in can succeed even if the Health API is off.</p>
      <ol className="setup-guide">
        <li>
          In <Link href="https://console.cloud.google.com/apis/library/health.googleapis.com" target="_blank" rel="noopener noreferrer">Google Health API</Link>,
          click <strong>Enable</strong>. If you see Manage, it’s already enabled.
        </li>
        <li>
          In Google Auth Platform, set up Branding, choose External and add your personal Google Health account
          under Audience → Test users while in Testing. In Data Access, add OpenID, email and the read-only
          Google Health scopes for activity and fitness, sleep, and health metrics and measurements.
        </li>
        <li>
          Under <Link href="https://console.cloud.google.com/auth/clients" target="_blank" rel="noopener noreferrer">Clients</Link>,
          create a Web application. Add this exact URL to <strong>Authorized redirect URIs</strong>, not JavaScript origins:
          <code>{redirectUri}</code>
        </li>
        <li>
          In the Compose <strong>.env</strong> file, set the public URL or mount path, then copy the client ID and secret from Google:
          <code>HEALTH_DASHBOARD_BASE_URL</code>
          <code>HEALTH_DASHBOARD_GOOGLE_CLIENT_ID</code>
          <code>HEALTH_DASHBOARD_GOOGLE_CLIENT_SECRET</code>
        </li>
        <li>
          List allowed email addresses separated by commas, or use * for all eligible accounts.
          <code>HEALTH_DASHBOARD_ALLOWED_EMAILS</code>
        </li>
        <li>
          For a new installation only, run <strong>openssl rand -hex 32</strong> on the server and paste the result into:
          <code>HEALTH_DASHBOARD_ENCRYPTION_KEY</code>
          Keep the same key on upgrades. Existing 32-byte Base64 keys also work.
        </li>
        <li>For optional workout routes, food and hydration, mindfulness, ECG or rhythm widgets, enable the matching read scopes in Data Access. Select them in Reconnect Google Health after sign-in. GPS routes require Activity and <code>https://www.googleapis.com/auth/googlehealth.location.readonly</code></li>
        <li>Recreate the service and open the public address.
          <code>docker compose up -d --force-recreate --wait health-dashboard</code>
        </li>
      </ol>
      <Link href="https://github.com/long2know/health-dashboard#google-sign-in" target="_blank" rel="noopener noreferrer">Full setup and troubleshooting guide</Link>
    </>
  );
}

interface PanelProps extends HistoryControls {
  api: Api;
  dashboard: Dashboard;
  open: boolean;
  panel: Panel;
  close: () => void;
  disconnect: () => void;
  deleting: boolean;
  deleteError: string | null;
}

export function ConnectionPanel({ api, dashboard, open, panel, close, disconnect, deleting, deleteError, ...history }: PanelProps) {
  const { linked } = connectionState(dashboard);
  const confirmDelete = panel === 'disconnect';
  return (
    <Dialog open={open} onOpenChange={(_, { open }) => { if (!open && !deleting) close(); }}>
      <DialogSurface className={`connection-panel ${panel}-panel`}>
        <DialogBody>
          <DialogTitle action={
            <Button appearance="subtle" aria-label="Close" icon={<Dismiss20Regular />} onClick={close} disabled={deleting} />
          }>
            {titles[panel]}
          </DialogTitle>
          <DialogContent className="panel-content">
            {panel === 'history' ? <>
              <HistoryImport dashboard={dashboard} {...history} />
              <SyncHistory dashboard={dashboard} />
            </> : panel === 'setup' ? (
              <SetupGuide redirectUri={dashboard.redirectUri ?? window.location.origin + api.callbackPath} />
            ) : confirmDelete ? (
              <>
                <p>Syncing will stop and you’ll be signed out. This deletes your Google and Withings tokens, Endurain key, Strava imports and delivery access, sync history, dashboard layout, goals, workout links, manual Android values and synced chart data from this server.</p>
                <p>Your original records won’t change. If you only sign out, the server keeps syncing.</p>
                {deleteError && <p className="error-text" role="alert">{deleteError}</p>}
              </>
            ) : (
              <>
                <p>Google identifies your account for sign-in. This dashboard requests <strong>read-only access</strong> to show your personal trends. Choose at least one data category on Google’s consent screen.</p>
                <Permissions dashboard={linked ? dashboard : undefined} />
                <p>This server encrypts your Google tokens, personal layout and goals, readings (including any Android values you enter), workout summaries, sleep stages and the last 20 Google sync attempts. Readings don’t expire. Import dates control what to fetch, not what to delete. Signing out leaves scheduled syncing on. Disconnect to stop syncing and delete the local copy without changing Google Health.</p>
                <p>Connecting Withings in Profile stores encrypted tokens and a separate history of available body composition, heart, nerve, blood pressure, glucose and temperature readings with measurement times and device models. Disconnect Withings to remove its imports without affecting Google readings or manual entries.</p>
                <p>Minute heart rate and steps are used during sync for estimated load. Only day totals and coverage are saved. Local estimates aren’t Google scores.</p>
                <p>Opening workout details or enabling map previews loads available GPS and sensor samples in memory. Locations aren’t saved. If you enable streets, your browser requests tiles from OpenStreetMap, revealing the displayed area, your IP and this site’s origin. Tiles may be cached.</p>
                <p>Manual links, Endurain credentials and imported workout summaries are encrypted on this server. Matching happens locally. This dashboard never signs in to Strava. You can import summaries from a file or enable a write-only webhook. Descriptions, original files and route samples aren’t saved.</p>
                <p>Switching workout sources keeps previous imports hidden. In Profile, select a source to disconnect Endurain or remove Strava imports. Removing Strava imports also revokes the delivery key.</p>
                <p>The step leaderboard is private by default. Only when you create or join a board do other members see your nickname, step totals, recorded day counts and rank. Leave from Today to stop sharing.</p>
                <p>Server logs include failed operations and safe error codes, not account names, tokens or readings. Browser local storage remembers only your appearance and live updates preferences.</p>
                {panel === 'reconnect' && dashboard.configured && <ConnectForm api={api} dashboard={dashboard} mode="reconnect" />}
                <p>This dashboard’s use of Google Health data adheres to the <Link
                  href="https://developers.google.com/health/policies/health-api-developer-user-data-policy"
                  target="_blank" rel="noopener noreferrer"
                >Google Health API Developer User Data Policy</Link>, including the Limited Use requirements.</p>
              </>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={close} disabled={deleting}>{confirmDelete || panel === 'reconnect' ? 'Cancel' : 'Done'}</Button>
            {confirmDelete && (
              <Button className="delete-button" appearance="primary" onClick={disconnect} disabled={deleting}
                icon={deleting ? <Spinner size="tiny" /> : undefined}>
                {deleting ? 'Deleting…' : 'Disconnect and delete'}
              </Button>
            )}
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
