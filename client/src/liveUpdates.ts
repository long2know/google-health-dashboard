import type { Api } from './api.ts';
import type { Dashboard } from './health.ts';

type Status = Awaited<ReturnType<Api['syncStatus']>>;

export function dashboardChanged(dashboard: Dashboard, status: Status) {
  const latest = status.latestRunId ?? status.syncRuns?.[0]?.id;
  return status.signedIn === false || (status.today !== undefined && status.today !== dashboard.today) ||
    (status.syncLookbackDays !== undefined && status.syncLookbackDays !== dashboard.syncLookbackDays) ||
    (status.providerRevision !== undefined && status.providerRevision !== dashboard.providerRevision) ||
    latest !== dashboard.syncRuns?.[0]?.id || status.syncRunning !== !!dashboard.syncRunning ||
    !!status.googleRunning !== !!dashboard.googleRunning || !!status.withingsRunning !== !!dashboard.withingsRunning ||
    !!status.endurainRunning !== !!dashboard.endurainRunning;
}

const key = 'health-dashboard.live-updates';

export function readLiveUpdates() {
  try { return window.localStorage.getItem(key) !== 'off'; }
  catch { return true; }
}

export function saveLiveUpdates(enabled: boolean) {
  try {
    if (enabled) window.localStorage.removeItem(key);
    else window.localStorage.setItem(key, 'off');
  } catch { /* Keep the in-memory preference if storage is disabled. */ }
}
