import type { AndroidReadings, Dashboard, EndurainProgress, HistoryProgress, Layout, SyncRun, WithingsStatus, WorkoutProvider } from './health.ts';
import type { EndurainActivity, WorkoutLinks, WorkoutRoute, WorkoutTelemetry } from './exercise.ts';
import type { BoardChange, Leaderboard } from './leaderboard.ts';

export type ImportRange = { historyFrom?: string; historyDays?: number; restartHistory?: boolean; resumeHistory?: boolean };

export function createApi(basePath: string, send: typeof fetch = fetch) {
  const base = basePath.replace(/\/+$/, '');

  async function request(path: string, method: 'GET' | 'POST', payload?: object, signal?: AbortSignal) {
    const response = await send(`${base}/api/${path}`, {
      method,
      cache: 'no-store',
      signal,
      ...(method === 'POST' && {
        headers: { 'Content-Type': payload instanceof Blob ? 'application/octet-stream' : 'application/json',
          'X-Dashboard-Request': '1', ...(path === 'sync' && { Prefer: 'respond-async' }) },
        body: payload instanceof Blob ? payload : JSON.stringify(payload ?? {}),
      }),
    });
    if (!response.ok) {
      const body = await response.json().catch(() => null);
      throw new Error(body?.error || `Request failed (${response.status}). Please try again.`);
    }
    return response;
  }

  async function load(path: string, method: 'GET' | 'POST', payload?: object, signal?: AbortSignal): Promise<Dashboard> {
    const response = await request(path, method, payload, signal);
    return response.json();
  }

  return {
    connectAction: `${base}/api/google/connect`,
    callbackPath: `${base}/oauth/google/callback`,
    dashboard: (signal?: AbortSignal) => load('dashboard', 'GET', undefined, signal),
    async stepLeaderboard(signal?: AbortSignal): Promise<Leaderboard> {
      return (await request('leaderboard', 'GET', undefined, signal)).json();
    },
    async updateLeaderboard(change: BoardChange): Promise<Leaderboard> {
      return (await request('leaderboard', 'POST', change)).json();
    },
    saveLayout: (layout: Layout) => request('layout', 'POST', layout),
    saveAndroid: (readings: AndroidReadings) => request('android-readings', 'POST', readings),
    saveWorkoutLinks: (id: string, links: WorkoutLinks) => request('workouts/links', 'POST', { id, links }),
    selectProviders: (primary: string, workouts: WorkoutProvider) => request('providers', 'POST', { primary, workouts }),
    importStrava: (file: File) => request('strava/import', 'POST', file),
    clearStrava: () => request('strava/clear', 'POST'),
    async issueStravaKey(): Promise<string> {
      return (await (await request('strava/key', 'POST')).json()).token;
    },
    revokeStravaKey: () => request('strava/revoke', 'POST'),
    connectEndurain: (baseUrl: string, apiKey: string) => request('endurain/connect', 'POST', { baseUrl, apiKey }),
    disconnectEndurain: () => request('endurain/disconnect', 'POST'),
    syncEndurain: (range?: ImportRange) => load('endurain/sync', 'POST', range),
    async connectWithings(): Promise<string> {
      const response = await request('withings/connect', 'POST');
      return (await response.json()).url;
    },
    disconnectWithings: () => load('withings/disconnect', 'POST'),
    syncWithings: (range?: ImportRange) => load('withings/sync', 'POST', range),
    async endurainActivity(id: string, signal: AbortSignal): Promise<EndurainActivity | null> {
      const response = await request('workouts/endurain', 'POST', { id }, signal);
      return (await response.json()).activity;
    },
    async workoutTelemetry(id: string, signal: AbortSignal): Promise<WorkoutTelemetry> {
      return (await request('workouts/telemetry', 'POST', { id }, signal)).json();
    },
    async workoutRoute(id: string, signal?: AbortSignal): Promise<WorkoutRoute> {
      return (await request('workouts/route', 'POST', { id }, signal)).json();
    },
    saveSyncSettings: (lookbackDays: number | null) => request('sync/settings', 'POST', { lookbackDays }),
    sync: (options?: ImportRange & { recheckWorkouts?: boolean }) => load('sync', 'POST', options),
    stopSync: ({ source, id }: SyncRun) => load('sync/stop', 'POST', { source, id }),
    async syncStatus(signal: AbortSignal, brief = false): Promise<{
      today?: string; signedIn?: boolean; latestRunId?: string | null; syncLookbackDays?: number | null; providerRevision?: string | null;
      syncRunning: boolean; googleRunning?: boolean; withingsRunning?: boolean; endurainRunning?: boolean;
      withings?: WithingsStatus | null; endurain?: EndurainProgress | null; historyProgress?: HistoryProgress | null;
      syncRuns?: SyncRun[];
    }> {
      const response = await request(brief ? 'sync/status?brief=true' : 'sync/status', 'GET', undefined, signal);
      return response.json();
    },
    disconnect: () => load('google/disconnect', 'POST'),
    logout: () => request('logout', 'POST'),
  };
}

export type Api = ReturnType<typeof createApi>;

export function consumeConnection(url: URL, replace: (url: URL) => void) {
  const result = url.searchParams.get('connection');
  if (result !== null) {
    url.searchParams.delete('connection');
    replace(url);
  }
  return result;
}

const connectionErrors: Record<string, string> = {
  denied: 'Google access was declined. You can try again when you’re ready.',
  failed: 'We couldn’t complete the Google connection. Please try again.',
  expired: 'The Google sign-in request expired. Please start again.',
  'no-scopes': 'No health permissions were granted. Choose at least one category when you connect.',
  forbidden: 'This Google account isn’t allowed to sign in. Try another account or contact the dashboard owner.',
  'withings-denied': 'Withings access wasn’t granted. Your previous connection is unchanged.',
  'withings-failed': 'Couldn’t link Withings. Check the registered callback URL and try again in Profile.',
};

export function errorText(error: unknown) {
  return error instanceof Error && !(error instanceof TypeError)
    ? error.message
    : 'Unable to reach the dashboard. Check your connection and try again.';
}

export async function initialDashboard(api: Api, connection: string | null) {
  let error = connection && Object.hasOwn(connectionErrors, connection) ? connectionErrors[connection] : null;
  if (connection === 'connected') {
    try {
      return { dashboard: await api.sync(), error: null };
    } catch (cause) {
      error = errorText(cause);
    }
  }
  return { dashboard: await api.dashboard(), error };
}
