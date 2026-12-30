import {
  Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface,
  DialogTitle, Link, Spinner,
} from '@fluentui/react-components';
import {
  ArrowRight20Regular, Dismiss20Regular, Eye20Regular, HeartPulse24Regular,
  PersonWalking24Regular, Settings20Regular, ShieldCheckmark20Regular, WeatherMoon24Regular,
} from '@fluentui/react-icons';
import type { Api } from './api.ts';
import { grants, permissions, type Dashboard } from './health.ts';
import { Landscape } from './Landscape.tsx';

export type Panel = 'privacy' | 'reconnect' | 'setup' | 'disconnect';

const titles = {
  privacy: 'Data & privacy',
  reconnect: 'Reconnect Google Health',
  setup: 'Set up Google sign-in',
  disconnect: 'Disconnect and delete data?',
};

function ConnectForm({ api, dashboard }: { api: Api; dashboard: Dashboard }) {
  const { signedIn, connected, reconnectRequired } = dashboard;
  const action = !signedIn ? 'Continue with Google'
    : connected || reconnectRequired ? 'Reconnect Google Health' : 'Connect Google Health';
  return (
    <form method="post" action={api.connectAction}>
      <input type="hidden" name="timeZone" value={Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'} />
      <Button type="submit" appearance="primary" size="large" icon={<ArrowRight20Regular />} iconPosition="after">
        {action}
      </Button>
    </form>
  );
}

const permissionIcons = {
  activity: PersonWalking24Regular,
  sleep: WeatherMoon24Regular,
  metrics: HeartPulse24Regular,
};

function Permissions({ dashboard }: { dashboard?: Dashboard }) {
  return (
    <ul className="permissions">
      {grants.map(grant => {
        const Icon = permissionIcons[grant];
        return (
          <li key={grant} data-category={grant}>
            <span className="tile"><Icon /></span>
            <div>
              <strong>{permissions[grant].name}</strong>
              <p>{permissions[grant].detail}</p>
            </div>
            {dashboard && <span>{dashboard.grants.includes(grant) ? 'Shared' : 'Not shared'}</span>}
          </li>
        );
      })}
    </ul>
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
            Follow your activity, sleep and heart trends with 7, 30 and 90-day views of your Google Health data.
          </p>
          <div className="disclosure">
            <ShieldCheckmark20Regular />
            <p>
              {dashboard.configured ? (
                <><strong>Read-only access.</strong> Choose what to share with this dashboard. It syncs and stores up to 90 days of encrypted readings on this server to show your trends.</>
              ) : (
                <><strong>Google sign-in isn’t set up yet.</strong> Explore with fictional readings, or configure read-only Google Health access to see your own data.</>
              )}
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

function SetupGuide({ api }: { api: Api }) {
  return (
    <>
      <p>The dashboard owner can enable sign-in with these server settings. Keep secret values on the server.</p>
      <ol className="setup-guide">
        <li>
          Enable the Google Health API and create a Google OAuth web client. Register this exact redirect URI:
          <code>{window.location.origin}{api.callbackPath}</code>
        </li>
        <li>
          Configure the client credentials and encryption key:
          <code>GOOGLE_HEALTH_DASHBOARD_GOOGLE_CLIENT_ID</code>
          <code>GOOGLE_HEALTH_DASHBOARD_GOOGLE_CLIENT_SECRET</code>
          <code>GOOGLE_HEALTH_DASHBOARD_ENCRYPTION_KEY</code>
        </li>
        <li>
          List the email addresses allowed to sign in, separated by commas. Use * only to allow any Google account.
          <code>GOOGLE_HEALTH_DASHBOARD_ALLOWED_EMAILS</code>
        </li>
        <li>Restart the dashboard and refresh this page.</li>
      </ol>
    </>
  );
}

interface PanelProps {
  api: Api;
  dashboard: Dashboard;
  open: boolean;
  panel: Panel;
  close: () => void;
  disconnect: () => void;
  deleting: boolean;
  deleteError: string | null;
}

export function ConnectionPanel({ api, dashboard, open, panel, close, disconnect, deleting, deleteError }: PanelProps) {
  const linked = dashboard.signedIn && (dashboard.connected || dashboard.reconnectRequired);
  const confirmDelete = panel === 'disconnect';
  return (
    <Dialog open={open} onOpenChange={(_, { open }) => { if (!open && !deleting) close(); }}>
      <DialogSurface className="connection-panel">
        <DialogBody>
          <DialogTitle action={
            <Button appearance="subtle" aria-label="Close" icon={<Dismiss20Regular />} onClick={close} disabled={deleting} />
          }>
            {titles[panel]}
          </DialogTitle>
          <DialogContent className="panel-content">
            {panel === 'setup' ? <SetupGuide api={api} /> : confirmDelete ? (
              <>
                <p>Syncing will stop and you’ll be signed out. This permanently deletes your local Google tokens and up to 90 days of encrypted chart data from this server.</p>
                <p>Your original Google Health data won’t change. If you only sign out, the server keeps syncing.</p>
                {deleteError && <p className="error-text" role="alert">{deleteError}</p>}
              </>
            ) : (
              <>
                <p>Google identifies your account for sign-in. This dashboard requests <strong>read-only access</strong> to show your personal trends. Choose at least one data category on Google’s consent screen.</p>
                <Permissions dashboard={linked ? dashboard : undefined} />
                <p>This server stores your Google tokens and up to 90 days of encrypted chart data. Signing out leaves server syncing on. Disconnect to stop syncing and delete the local copy without changing Google Health.</p>
                <p>This dashboard’s use of Google Health data adheres to the <Link
                  href="https://developers.google.com/health/policies/health-api-developer-user-data-policy"
                  target="_blank" rel="noopener noreferrer"
                >Google Health API Developer User Data Policy</Link>, including the Limited Use requirements.</p>
              </>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={close} disabled={deleting}>{panel === 'privacy' || panel === 'setup' ? 'Done' : 'Cancel'}</Button>
            {confirmDelete && (
              <Button className="delete-button" appearance="primary" onClick={disconnect} disabled={deleting}
                icon={deleting ? <Spinner size="tiny" /> : undefined}>
                {deleting ? 'Deleting…' : 'Disconnect and delete'}
              </Button>
            )}
            {panel === 'reconnect' && dashboard.configured && <ConnectForm api={api} dashboard={dashboard} />}
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
