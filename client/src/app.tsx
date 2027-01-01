import { useEffect, useState, type ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import {
  Avatar, Button, FluentProvider, Menu, MenuItem, MenuList, MenuPopover,
  MenuTrigger, Spinner,
} from '@fluentui/react-components';
import {
  ArrowSync20Regular, CheckmarkCircle20Regular, ChevronDown16Regular, Dismiss20Regular,
  Eye20Regular, History20Regular, Info20Regular, LinkDismiss20Regular, ShieldCheckmark20Regular,
  Person20Regular, SignOut20Regular, Warning20Regular,
} from '@fluentui/react-icons';
import { consumeConnection, createApi, errorText, initialDashboard } from './api.ts';
import { AppearanceSwitch, useAppearance } from './Appearance.tsx';
import { ConnectionPanel, Setup, type Panel } from './Connection.tsx';
import { connectionState, historyPercent, sampleData, syncLabel, type AndroidReadings, type Dashboard, type HealthData, type Layout } from './health.ts';
import { Overview } from './Overview.tsx';
import { initialLayout } from './dashboard.ts';
import { Profile } from './Profile.tsx';
import { WorkoutCard } from './WorkoutCard.tsx';
import type { WorkoutEntry, WorkoutLinks } from './exercise.ts';
import './app.css';
import './dashboard.css';

const root = document.getElementById('root')!;
const api = createApi(root.dataset.basePath ?? '');
const connection = consumeConnection(new URL(window.location.href), url => {
  window.history.replaceState(window.history.state, '', url);
});
const initial = initialDashboard(api, connection);
const waitingForServer = 'Waiting for the dashboard to reconnect and report the sync result.';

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

function syncErrorAction(action: Dashboard['syncAction'], reconnect: ReactNode) {
  switch (action) {
    case 'enable-api':
      return <Button as="a" href="https://console.cloud.google.com/apis/library/health.googleapis.com"
        target="_blank" rel="noopener noreferrer">Enable API</Button>;
    case 'link-account':
      return <Button as="a" href="https://fitbit.google.com/auth/signup"
        target="_blank" rel="noopener noreferrer">Link account</Button>;
    case 'reconnect':
      return reconnect;
  }
}

type Action = 'sync' | 'withings' | 'endurain' | 'disconnect' | 'logout' | 'history';

function App() {
  const appearance = useAppearance();
  const [dashboard, setDashboard] = useState<Dashboard | null>(null);
  const [sample, setSample] = useState<HealthData | null>(null);
  const [dialog, setDialog] = useState<{ panel: Panel; open: boolean }>({ panel: 'privacy', open: false });
  const [busy, setBusy] = useState<Action | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const [deleted, setDeleted] = useState(false);
  const [profile, setProfile] = useState(connection === 'withings-connected');
  const [profileVersion, setProfileVersion] = useState(0);
  const [statusUpdate, setStatusUpdate] = useState<Awaited<ReturnType<typeof api.syncStatus>>>();
  const progress = statusUpdate?.historyProgress ?? null;
  const watchHistory = dialog.open && dialog.panel === 'history' && !!dashboard?.signedIn;
  const latestRun = dashboard?.syncRuns?.[0]?.id;

  useEffect(() => {
    initial.then(result => {
      setDashboard(result.dashboard);
      setError(result.error ?? null);
    }).catch(cause => setError(errorText(cause)));
  }, []);

  useEffect(() => {
    if (!dashboard?.syncRunning && !watchHistory) return;
    const controller = new AbortController();
    let timer: number;
    let failures = 0;
    async function check() {
      try {
        const status = await api.syncStatus(controller.signal);
        if (controller.signal.aborted) return;
        if (status.syncRunning) setStatusUpdate(status);
        if (!!dashboard?.syncRunning !== status.syncRunning || latestRun !== status.syncRuns?.[0]?.id ||
            !!dashboard?.googleRunning !== !!status.googleRunning ||
            !!dashboard?.withingsRunning !== !!status.withingsRunning ||
            !!dashboard?.endurainRunning !== !!status.endurainRunning) {
          const next = await api.dashboard();
          if (!controller.signal.aborted) {
            setDashboard(next);
            setError(error => error === waitingForServer ? null : error);
          }
          if (!next.syncRunning && !watchHistory) return;
        }
        failures = 0;
      } catch {
        if (controller.signal.aborted) return;
        if (++failures === 3) setError(waitingForServer);
      }
      if (!controller.signal.aborted) timer = window.setTimeout(check, failures ? 6000 : dashboard?.syncRunning ? 2500 : 10000);
    }
    timer = window.setTimeout(check, dashboard?.syncRunning ? 1000 : 10000);
    return () => { controller.abort(); window.clearTimeout(timer); setStatusUpdate(undefined); };
  }, [dashboard?.syncRunning, dashboard?.googleRunning, dashboard?.withingsRunning, dashboard?.endurainRunning,
    dashboard?.userName, watchHistory, latestRun]);

  function openPanel(panel: Panel) {
    setDialog({ panel, open: true });
  }

  function closePanel() {
    setDialog(current => ({ ...current, open: false }));
    setDeleteError(null);
  }

  async function saveLayout(layout: Layout) {
    if (sample) {
      setSample({ ...sample, layout });
    } else {
      await api.saveLayout(layout);
      setDashboard(current => current && { ...current, layout });
    }
  }

  async function saveAndroid(entry: AndroidReadings) {
    function update<T extends HealthData>(data: T): T {
      const androidDays = (data.androidDays ?? []).filter(row => row.date !== entry.date);
      if (Object.keys(entry.values).length) androidDays.push(entry);
      return { ...data, androidDays };
    }
    if (sample) setSample(update(sample));
    else {
      await api.saveAndroid(entry);
      setDashboard(current => current && update(current));
    }
  }

  async function saveLinks(id: string, links: WorkoutLinks) {
    function update<T extends HealthData>(data: T): T {
      const workoutLinks = { ...data.workoutLinks };
      if (links.strava || links.endurain || links.separate) workoutLinks[id] = links;
      else delete workoutLinks[id];
      return { ...data, workoutLinks };
    }
    if (sample) setSample(current => current && update(current));
    else {
      await api.saveWorkoutLinks(id, links);
      const latest = await api.dashboard();
      setDashboard(current => current && current.userName === dashboard?.userName ? latest : current);
    }
  }

  function renderWorkout(workout: WorkoutEntry, compact: boolean) {
    const data = sample ?? dashboard!;
    return (
      <WorkoutCard key={profileVersion} workout={workout} compact={compact} data={data} api={sample ? undefined : api}
        saveLinks={saveLinks} reconnect={() => openPanel('reconnect')} />
    );
  }

  async function run(action: Action, options?: Parameters<typeof api.sync>[0]) {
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
      if (action === 'history') {
        const latest = await api.dashboard();
        setDashboard(latest);
        if (latest.signedIn) openPanel('history');
        return;
      }
      if (action === 'withings' || action === 'endurain') {
        setDashboard(action === 'withings' ? await api.syncWithings(options) : await api.syncEndurain(options));
        return;
      }
      setDashboard(action === 'sync' ? await api.sync(options) : await api.disconnect());
      if (action === 'disconnect') {
        closePanel();
        setDeleted(true);
      }
    } catch (cause) {
      if (action === 'disconnect') {
        setDeleteError(errorText(cause));
      } else {
        setError(errorText(cause));
        if (action === 'sync' || action === 'withings' || action === 'endurain') {
          // A failed sync can also change the server's reconnect status.
          await api.dashboard().then(setDashboard).catch(() => {});
        }
      }
    } finally {
      setBusy(null);
    }
  }

  const access = dashboard && connectionState(dashboard);
  const reconnect = access?.linked && dashboard?.configured && (
    <Button onClick={() => openPanel('reconnect')} disabled={!!busy}>Reconnect</Button>
  );
  const status = (
    <div className="sync-controls">
      <output>{dashboard && syncLabel(dashboard)}
        {dashboard?.googleRunning && progress && progress.checked < progress.total &&
          ` · History ${historyPercent(progress)}%`}</output>
      <Button disabled={!!busy} icon={<History20Regular />} onClick={() => run('history')} aria-label="Sync history" title="Sync history">
        <span className="sync-caption">Sync history</span>
      </Button>
      {access?.canSync && (
        <Button appearance="primary" disabled={!!busy || dashboard?.syncRunning} onClick={() => run('sync')} title="Sync now"
          aria-label={busy === 'sync' || dashboard?.syncRunning ? 'Syncing…' : 'Sync now'}
          icon={busy === 'sync' || dashboard?.syncRunning ? <Spinner size="tiny" /> : <ArrowSync20Regular />}>
          <span className="sync-caption">{busy === 'sync' || dashboard?.syncRunning ? 'Syncing…' : 'Sync now'}</span>
        </Button>
      )}
    </div>
  );

  return (
    <FluentProvider theme={appearance.theme} className="page">
      <header>
        <div className="wrap header-inner">
          <div className="brand">
            <svg viewBox="0 0 40 40" aria-hidden="true" width="40" height="40">
              <rect width="40" height="40" rx="13" fill="#086658" />
              <path d="M7 21h7l4-10 5 18 4-10h6" stroke="white" strokeLinecap="round"
                strokeLinejoin="round" strokeWidth="3.3" fill="none" />
              <circle cx="32" cy="19" r="3" fill="#ffcb73" />
            </svg>
            <span>Health <span>dashboard</span></span>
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
                    {access?.linked && (
                      <MenuItem icon={<Person20Regular />} onClick={() => setProfile(true)}>Profile</MenuItem>
                    )}
                    {access?.linked && dashboard.configured && (
                      <MenuItem icon={<ArrowSync20Regular />} onClick={() => openPanel('reconnect')}>Reconnect Google Health</MenuItem>
                    )}
                    {access?.linked && (
                      <MenuItem icon={<LinkDismiss20Regular />} onClick={() => openPanel('disconnect')}>Disconnect and delete data</MenuItem>
                    )}
                    <MenuItem icon={<SignOut20Regular />} onClick={() => run('logout')}>Sign out</MenuItem>
                  </MenuList>
                </MenuPopover>
              </Menu>
            )}
          </div>
          <AppearanceSwitch {...appearance} />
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
            <Overview key="preview" data={sample} saveLayout={saveLayout} saveAndroid={saveAndroid} renderWorkout={renderWorkout} />
          </>
        ) : (
          <>
            {error && error !== dashboard.syncError && (
              <Notice tone="error" action={
                <Button appearance="subtle" aria-label="Dismiss error" icon={<Dismiss20Regular />} onClick={() => setError(null)} />
              }>{error}</Notice>
            )}
            {deleted && <Notice tone="success">Disconnected. Your local tokens and chart data have been deleted.</Notice>}
            {dashboard.syncError && !dashboard.googleRunning && (
              <Notice tone="error" action={syncErrorAction(access?.errorAction, reconnect)}>{dashboard.syncError}</Notice>
            )}
            {dashboard.withings?.error && !dashboard.withingsRunning && (
              <Notice tone="error" action={<Button onClick={() => setProfile(true)}>Profile</Button>}>{dashboard.withings.error}</Notice>
            )}
            {dashboard.endurain?.error && !dashboard.endurainRunning && (
              <Notice tone="error" action={<Button onClick={() => setProfile(true)}>Profile</Button>}>{dashboard.endurain.error}</Notice>
            )}
            {access?.linked ? (
              <>
                {!dashboard.configured ? (
                  <Notice tone="info" action={<Button onClick={() => openPanel('setup')}>Setup guide</Button>}>
                    Google Health isn’t configured. Syncing is unavailable.
                  </Notice>
                ) : access.reconnectHint && (
                  <Notice tone="info" action={reconnect}>{access.reconnectHint}</Notice>
                )}
                <Overview key={dashboard.userName} data={dashboard} api={api} controls={status} saveLayout={saveLayout} saveAndroid={saveAndroid}
                  renderWorkout={renderWorkout} openHistory={() => run('history')}
                  connect={() => openPanel('reconnect')} openProfile={() => setProfile(true)} />
              </>
            ) : (
              <Setup api={api} dashboard={dashboard} openSetup={() => openPanel('setup')}
                preview={() => {
                  const sample = sampleData(dashboard.today, dashboard.timeZone);
                  setSample({ ...sample, layout: { ...initialLayout(sample.grants), previewRoutes: true, workoutMiles: true } });
                }} />
            )}
          </>
        )}
      </main>
      <footer className="wrap">
        <span>For personal tracking, not medical advice.</span>
        {dashboard && <span>Version {dashboard.version}</span>}
      </footer>
      {profile && dashboard?.signedIn && (
        <Profile key={dashboard.userName} dashboard={dashboard} api={api} close={() => setProfile(false)}
          updateDashboard={setDashboard}
          changed={latest => {
            setProfileVersion(version => version + 1);
            setDashboard(current => current && current.userName === dashboard.userName ? latest : current);
          }} />
      )}
      {dashboard && (
        <ConnectionPanel {...dialog} dashboard={dashboard} api={api} close={closePanel}
          progress={progress} sync={options => run('sync', options)} busy={!!busy} syncError={error}
          withingsProgress={statusUpdate?.withings ?? undefined} endurainProgress={statusUpdate?.endurain}
          syncSource={(source, range) => run(source, range)}
          runs={statusUpdate?.syncRuns ?? dashboard.syncRuns ?? []}
          stop={job => api.stopSync(job).then(next => {
            setStatusUpdate(undefined);
            setDashboard(next);
          }).catch(cause => setError(errorText(cause)))}
          disconnect={() => run('disconnect')} deleting={busy === 'disconnect'} deleteError={deleteError} />
      )}
    </FluentProvider>
  );
}

createRoot(root).render(<App />);
