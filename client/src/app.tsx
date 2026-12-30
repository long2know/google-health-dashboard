import { useEffect, useState, type ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import {
  Avatar, Button, FluentProvider, Menu, MenuItem, MenuList, MenuPopover,
  MenuTrigger, Spinner, createLightTheme,
} from '@fluentui/react-components';
import {
  ArrowSync20Regular, CheckmarkCircle20Regular, ChevronDown16Regular, Dismiss20Regular,
  Eye20Regular, Info20Regular, LinkDismiss20Regular, ShieldCheckmark20Regular,
  SignOut20Regular, Warning20Regular,
} from '@fluentui/react-icons';
import { consumeConnection, createApi, errorText, initialDashboard } from './api.ts';
import { ConnectionPanel, Setup, type Panel } from './Connection.tsx';
import { grants, permissions, sampleData, syncLabel, type Dashboard, type HealthData } from './health.ts';
import { Overview } from './Overview.tsx';
import './app.css';

const root = document.getElementById('root')!;
const api = createApi(root.dataset.basePath ?? '');
const connection = consumeConnection(new URL(window.location.href), url => {
  window.history.replaceState(window.history.state, '', url);
});
const initial = initialDashboard(api, connection);

const theme = {
  ...createLightTheme({
    10: '#021713', 20: '#08251f', 30: '#0a322b', 40: '#0c4037',
    50: '#0c4d43', 60: '#0a5b4e', 70: '#086658', 80: '#087565',
    90: '#158675', 100: '#279785', 110: '#45a998', 120: '#67baaa',
    130: '#8bcbbd', 140: '#addcd0', 150: '#ccebe2', 160: '#e4f6ef',
  }),
  fontFamilyBase: 'Manrope, "Segoe UI", system-ui, sans-serif',
  colorNeutralForeground1: '#162e2b',
  borderRadiusMedium: '10px',
  borderRadiusLarge: '14px',
  borderRadiusXLarge: '22px',
};

const noticeIcons = {
  info: Info20Regular, error: Warning20Regular, sample: Eye20Regular, success: CheckmarkCircle20Regular,
};

function Notice({ tone, children, action }: {
  tone: keyof typeof noticeIcons;
  children: ReactNode;
  action?: ReactNode;
}) {
  const Icon = noticeIcons[tone];
  return (
    <div className={`notice ${tone}`} role={tone === 'error' ? 'alert' : 'status'}>
      <Icon /><div>{children}</div>{action}
    </div>
  );
}

type Action = 'sync' | 'disconnect' | 'logout';

function App() {
  const [dashboard, setDashboard] = useState<Dashboard | null>(null);
  const [sample, setSample] = useState<HealthData | null>(null);
  const [dialog, setDialog] = useState<{ panel: Panel; open: boolean }>({ panel: 'privacy', open: false });
  const [busy, setBusy] = useState<Action | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const [deleted, setDeleted] = useState(false);

  useEffect(() => {
    initial.then(result => {
      setDashboard(result.dashboard);
      setError(result.error ?? null);
    }).catch(cause => setError(errorText(cause)));
  }, []);

  function openPanel(panel: Panel) {
    setDialog({ panel, open: true });
  }

  function closePanel() {
    setDialog(current => ({ ...current, open: false }));
    setDeleteError(null);
  }

  async function run(action: Action) {
    if (busy) return;
    setBusy(action);
    setError(null);
    setDeleteError(null);
    try {
      if (action === 'logout') {
        await api.logout();
        window.location.reload();
        return;
      }
      setDashboard(await api[action]());
      if (action === 'disconnect') {
        closePanel();
        setDeleted(true);
      }
    } catch (cause) {
      if (action === 'disconnect') {
        setDeleteError(errorText(cause));
      } else {
        setError(errorText(cause));
        if (action === 'sync') {
          // A failed sync can also change the server's reconnect status.
          await api.dashboard().then(setDashboard).catch(() => {});
        }
      }
    } finally {
      setBusy(null);
    }
  }

  const linked = dashboard?.signedIn && (dashboard.connected || dashboard.reconnectRequired);
  const missing = grants.filter(grant => !dashboard?.grants.includes(grant));
  const needsAccess = dashboard?.reconnectRequired || missing.length === grants.length;
  const canSync = dashboard?.configured && !needsAccess;
  const status = (
    <div className="sync-controls">
      <output>{dashboard && syncLabel(dashboard)}</output>
      {canSync && (
        <Button appearance="primary" disabled={!!busy} onClick={() => run('sync')}
          icon={busy === 'sync' ? <Spinner size="tiny" /> : <ArrowSync20Regular />}>
          {busy === 'sync' ? 'Syncing…' : 'Sync now'}
        </Button>
      )}
    </div>
  );

  return (
    <div className="page">
      <header>
        <div className="wrap header-inner">
          <div className="brand">
            <svg viewBox="0 0 40 40" aria-hidden="true" width="40" height="40">
              <rect width="40" height="40" rx="13" fill="#086658" />
              <path d="M7 21h7l4-10 5 18 4-10h6" stroke="white" strokeLinecap="round"
                strokeLinejoin="round" strokeWidth="3.3" fill="none" />
              <circle cx="32" cy="19" r="3" fill="#ffcb73" />
            </svg>
            Health dashboard
          </div>
          <div className="header-actions">
            <Button className="privacy-button" appearance="subtle" icon={<ShieldCheckmark20Regular />}
              onClick={() => openPanel('privacy')} aria-label="Data & privacy">
              <span>Data &amp; privacy</span>
            </Button>
            {dashboard?.signedIn && (
              <Menu>
                <MenuTrigger disableButtonEnhancement>
                  <Button className="account" appearance="subtle" disabled={!!busy} aria-label={`Account: ${dashboard.userName}`}>
                    <Avatar name={dashboard.userName} size={32} color="teal" />
                    <span className="user-name">{dashboard.userName}</span>
                    <ChevronDown16Regular />
                  </Button>
                </MenuTrigger>
                <MenuPopover>
                  <MenuList>
                    {linked && dashboard.configured && (
                      <MenuItem icon={<ArrowSync20Regular />} onClick={() => openPanel('reconnect')}>Reconnect Google Health</MenuItem>
                    )}
                    {linked && (
                      <MenuItem icon={<LinkDismiss20Regular />} onClick={() => openPanel('disconnect')}>Disconnect and delete data</MenuItem>
                    )}
                    <MenuItem icon={<SignOut20Regular />} onClick={() => run('logout')}>Sign out</MenuItem>
                  </MenuList>
                </MenuPopover>
              </Menu>
            )}
          </div>
        </div>
      </header>
      <main className="wrap">
        {!dashboard ? (
          <div className="loading">
            {error ? (
              <>
                <h1>Couldn’t load the dashboard</h1>
                <p role="alert">{error}</p>
                <Button appearance="primary" onClick={() => window.location.reload()}>Try again</Button>
              </>
            ) : <Spinner label={connection === 'connected' ? 'Syncing Google Health…' : 'Loading your dashboard…'} />}
          </div>
        ) : sample ? (
          <>
            <Notice tone="sample" action={<Button onClick={() => setSample(null)}>Exit preview</Button>}>
              <strong>Sample preview</strong> Fictional readings only. Nothing is synced or saved.
            </Notice>
            <Overview data={sample} />
          </>
        ) : (
          <>
            {error && (
              <Notice tone="error" action={
                <Button appearance="subtle" aria-label="Dismiss error" icon={<Dismiss20Regular />} onClick={() => setError(null)} />
              }>{error}</Notice>
            )}
            {deleted && <Notice tone="success">Disconnected. Your local tokens and chart data have been deleted.</Notice>}
            {dashboard.syncError && dashboard.syncError !== error && <Notice tone="error">{dashboard.syncError}</Notice>}
            {linked ? (
              <>
                {!dashboard.configured ? (
                  <Notice tone="info" action={<Button onClick={() => openPanel('setup')}>Setup guide</Button>}>
                    Google Health isn’t configured. Syncing is unavailable.
                  </Notice>
                ) : (needsAccess || missing.length > 0) && (
                  <Notice tone="info" action={<Button onClick={() => openPanel('reconnect')} disabled={!!busy}>Reconnect</Button>}>
                    {needsAccess ? 'Reconnect Google Health to resume syncing.'
                      : `Not shared: ${missing.map(grant => permissions[grant].name).join(', ')}. Reconnect to change permissions.`}
                  </Notice>
                )}
                <Overview data={dashboard} controls={status} />
              </>
            ) : (
              <Setup api={api} dashboard={dashboard} openSetup={() => openPanel('setup')}
                preview={() => setSample(sampleData(dashboard.today, dashboard.timeZone))} />
            )}
          </>
        )}
      </main>
      <footer className="wrap">
        <span>For personal tracking, not medical advice.</span>
        {dashboard && <span>Version {dashboard.version}</span>}
      </footer>
      {dashboard && (
        <ConnectionPanel {...dialog} dashboard={dashboard} api={api} close={closePanel}
          disconnect={() => run('disconnect')} deleting={busy === 'disconnect'} deleteError={deleteError} />
      )}
    </div>
  );
}

createRoot(root).render(<FluentProvider theme={theme}><App /></FluentProvider>);
