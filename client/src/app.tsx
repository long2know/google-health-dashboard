import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import {
  Avatar, Button, FluentProvider, Menu, MenuItem, MenuItemLink, MenuList, MenuPopover,
  MenuTrigger, Spinner, Switch,
} from '@fluentui/react-components';
import {
  ArrowClockwise20Regular, ArrowSync20Regular, CheckmarkCircle20Regular, ChevronDown16Regular, Dismiss20Regular,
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
import { WorkoutCard, WorkoutDialog } from './WorkoutCard.tsx';
import { NavigationContext, restoreConnection, useBrowserNavigation } from './navigation.tsx';
import { dashboardChanged, readLiveUpdates, saveLiveUpdates } from './liveUpdates.ts';
import type { WorkoutEntry, WorkoutLinks } from './exercise.ts';
import './app.css';
import './dashboard.css';

const root = document.getElementById('root')!;
const base = root.dataset.basePath ?? '';
const api = createApi(base);
const connection = consumeConnection(new URL(window.location.href), url => {
  window.history.replaceState(window.history.state, '', url);
});
restoreConnection(base, connection);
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

type Action = 'sync' | 'withings' | 'endurain' | 'disconnect' | 'logout' | 'refresh';

function App() {
  const appearance = useAppearance();
  const [dashboard, setDashboard] = useState<Dashboard | null>(null);
  const navigation = useBrowserNavigation(base, !!dashboard);
  const { route, navigate, link } = navigation;
  const [sampleEdits, setSample] = useState<HealthData | null>(null);
  const sample = useMemo(() => {
    if (!route.preview || !dashboard) return null;
    if (sampleEdits) return sampleEdits;
    const data = sampleData(dashboard.today, dashboard.timeZone);
    return { ...data, layout: { ...initialLayout(data.grants), previewRoutes: true, workoutMiles: true } };
  }, [route.preview, dashboard, sampleEdits]);
  const [busy, setBusy] = useState<Action | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const [deleted, setDeleted] = useState(false);
  const [live, setLive] = useState(readLiveUpdates);
  const [statusUpdate, setStatusUpdate] = useState<Awaited<ReturnType<typeof api.syncStatus>>>();
  const progress = statusUpdate?.historyProgress ?? null;
  const access = dashboard && !sample ? connectionState(dashboard) : null;
  const profileLink = link({ profile: true }, { scroll: 'top' });
  const panel = route.panel;
  const dialog = panel === 'privacy' || panel === 'setup' ||
    (access?.linked && (panel === 'history' || panel === 'reconnect' || panel === 'disconnect')) ? panel : undefined;
  const watchHistory = dialog === 'history';

  useEffect(() => {
    initial.then(result => {
      setDashboard(result.dashboard);
      setError(result.error ?? null);
    }).catch(cause => setError(errorText(cause)));
  }, []);

  useEffect(() => {
    if (!dashboard || !access?.linked || busy || (!live && !dashboard.syncRunning && !watchHistory)) return;
    const current = dashboard;
    const brief = !current.syncRunning && !watchHistory;
    const interval = current.syncRunning ? 2500 : watchHistory ? 10000 : 15000;
    let controller: AbortController | undefined;
    let timer: number | undefined;
    let failures = 0;
    function pause() {
      window.clearTimeout(timer);
      controller?.abort();
      controller = undefined;
    }
    function wake() {
      if (document.hidden) pause();
      else if (!controller) {
        window.clearTimeout(timer);
        timer = window.setTimeout(check, 0);
      }
    }
    async function check() {
      if (document.hidden || controller) return;
      controller = new AbortController();
      const { signal } = controller;
      try {
        const status = await api.syncStatus(signal, brief);
        if (signal.aborted) return;
        if (!brief && status.syncRunning) setStatusUpdate(status);
        if (dashboardChanged(current, status)) {
          const next = await api.dashboard(signal);
          if (signal.aborted) return;
          setDashboard(previous => previous === current ? next : previous);
        }
        setError(error => error === waitingForServer ? null : error);
        failures = 0;
      } catch {
        if (signal.aborted) return;
        if (++failures === 3 && !brief) setError(waitingForServer);
      }
      controller = undefined;
      timer = window.setTimeout(check, failures ? Math.min(60000, Math.max(6000, interval) * failures) : interval);
    }
    if (!document.hidden) timer = window.setTimeout(check, current.syncRunning ? 1000 : watchHistory ? 0 : interval);
    document.addEventListener('visibilitychange', wake);
    window.addEventListener('online', wake);
    window.addEventListener('focus', wake);
    return () => {
      pause();
      document.removeEventListener('visibilitychange', wake);
      window.removeEventListener('online', wake);
      window.removeEventListener('focus', wake);
      setStatusUpdate(undefined);
    };
  }, [dashboard, watchHistory, access?.linked, busy, live]);

  function openPanel(panel: Panel) {
    setDeleteError(null);
    navigate({ panel }, { modal: true });
  }

  function closePanel() {
    navigation.close({ panel: undefined });
    setDeleteError(null);
  }

  async function saveSyncSettings(lookbackDays: number | null) {
    await api.saveSyncSettings(lookbackDays);
    setDashboard(current => current && current.userName === dashboard?.userName
      ? { ...current, syncLookbackDays: lookbackDays } : current);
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
    if (sample) setSample(current => update(current ?? sample));
    else {
      await api.saveWorkoutLinks(id, links);
      const latest = await api.dashboard();
      setDashboard(current => current && current.userName === dashboard?.userName ? latest : current);
    }
  }

  function renderWorkout(workout: WorkoutEntry, compact: boolean) {
    const data = sample ?? dashboard!;
    return (
      <WorkoutCard workout={workout} compact={compact} data={data} api={sample ? undefined : api}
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
      if (action === 'refresh') {
        setDashboard(await api.dashboard());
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

  const reconnect = access?.linked && dashboard?.configured && (
    <Button onClick={() => openPanel('reconnect')} disabled={!!busy}>Reconnect</Button>
  );
  const status = (
    <div className="sync-controls">
      <output>{dashboard && syncLabel(dashboard)}
        {dashboard?.googleRunning && progress && progress.checked < progress.total &&
          ` · History ${historyPercent(progress)}%`}</output>
      <Switch className="live-updates" label="Live updates" checked={live} onChange={(_, { checked }) => {
        setLive(checked);
        saveLiveUpdates(checked);
      }} />
      <Button disabled={!!busy} icon={busy === 'refresh' ? <Spinner size="tiny" /> : <ArrowClockwise20Regular />}
        onClick={() => run('refresh')} title="Refresh saved readings from the server" aria-label="Refresh" aria-busy={busy === 'refresh'}>
        <span className="sync-caption">Refresh</span>
      </Button>
      <Button as="a" {...link({ panel: 'history' }, { modal: true })} disabled={!!busy} icon={<History20Regular />}
        aria-label="Sync history" title="Sync history">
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

  const page = (
    <FluentProvider theme={appearance.theme} className="page">
      <header>
        <div className="wrap header-inner">
          <a {...link({ section: 'today', date: undefined }, { scroll: 'top' })} className="brand">
            <svg viewBox="0 0 40 40" aria-hidden="true" width="40" height="40">
              <rect width="40" height="40" rx="13" fill="#086658" />
              <path d="M7 21h7l4-10 5 18 4-10h6" stroke="white" strokeLinecap="round"
                strokeLinejoin="round" strokeWidth="3.3" fill="none" />
              <circle cx="32" cy="19" r="3" fill="#ffcb73" />
            </svg>
            <span>Health <span>dashboard</span></span>
          </a>
          <div className="header-actions">
            <Button as="a" {...link({ panel: 'privacy' }, { modal: true })} className="privacy-button" appearance="subtle"
              icon={<ShieldCheckmark20Regular />} aria-label="Data & privacy">
              <span>Data &amp; privacy</span>
            </Button>
            {dashboard?.signedIn && !sample && (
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
                      <MenuItemLink icon={<Person20Regular />} {...profileLink}
                        aria-current={route.profile ? 'page' : undefined}>Profile</MenuItemLink>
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
            <Notice tone="sample" action={<Button onClick={() => {
              setSample(null);
              navigate({ section: 'today', date: undefined, preview: undefined }, { scroll: 'top' });
            }}>Exit preview</Button>}>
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
              <Notice tone="error" action={syncErrorAction(access?.errorAction, route.profile ? null : reconnect)}>{dashboard.syncError}</Notice>
            )}
            {!route.profile && dashboard.withings?.error && !dashboard.withingsRunning && (
              <Notice tone="error" action={<Button as="a" {...profileLink}>Profile</Button>}>{dashboard.withings.error}</Notice>
            )}
            {!route.profile && dashboard.endurain?.error && !dashboard.endurainRunning && (
              <Notice tone="error" action={<Button as="a" {...profileLink}>Profile</Button>}>{dashboard.endurain.error}</Notice>
            )}
            {access?.linked ? (
              <>
                {!dashboard.configured ? (
                  <Notice tone="info" action={<Button onClick={() => openPanel('setup')}>Setup guide</Button>}>
                    Google Health isn’t configured. Syncing is unavailable.
                  </Notice>
                ) : !route.profile && access.reconnectHint && (
                  <Notice tone="info" action={reconnect}>{access.reconnectHint}</Notice>
                )}
                {route.profile ? (
                  <Profile key={dashboard.userName} dashboard={dashboard} api={api} controls={status} busy={!!busy}
                    signOut={() => run('logout')}
                    changed={latest => setDashboard(current => current && current.userName === dashboard.userName ? latest : current)} />
                ) : (
                  <Overview key={dashboard.userName} data={dashboard} api={api} controls={status} saveLayout={saveLayout} saveAndroid={saveAndroid}
                    renderWorkout={renderWorkout} connect={() => openPanel('reconnect')}
                    openProfile={() => navigate({ profile: true }, { scroll: 'top' })} />
                )}
              </>
            ) : (
              <Setup api={api} dashboard={dashboard} openSetup={() => openPanel('setup')}
                preview={() => navigate({ section: 'today', date: undefined, preview: true }, { scroll: 'top' })} />
            )}
          </>
        )}
      </main>
      <footer className="wrap">
        <span>For personal tracking, not medical advice.</span>
        {dashboard && <span>Version {dashboard.version}</span>}
      </footer>
      {dashboard && !route.profile && (sample || access?.linked) && route.workout && (
        <WorkoutDialog key={route.workout} data={sample ?? dashboard} api={sample ? undefined : api}
          saveLinks={saveLinks} reconnect={() => openPanel('reconnect')} />
      )}
      {dashboard && dialog && (
        <ConnectionPanel open panel={dialog} dashboard={dashboard} api={api} close={closePanel}
          progress={progress} sync={options => run('sync', options)} busy={!!busy} syncError={error}
          saveSyncSettings={saveSyncSettings}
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
  return <NavigationContext.Provider value={navigation}>{page}</NavigationContext.Provider>;
}

createRoot(root).render(<App />);
