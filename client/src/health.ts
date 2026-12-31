export const permissions = {
  activity: { name: 'Activity', detail: 'Steps, distance and active zone minutes' },
  sleep: { name: 'Sleep', detail: 'Time asleep each night' },
  metrics: { name: 'Heart metrics', detail: 'Resting heart rate and heart rate variability' },
} as const;

export type Grant = keyof typeof permissions;
export const grants = Object.keys(permissions) as Grant[];

export const metrics = {
  steps: { label: 'Steps', grant: 'activity', chart: 'bar' },
  distanceMeters: { label: 'Distance', grant: 'activity', chart: 'bar' },
  activeZoneMinutes: { label: 'Active zone minutes', grant: 'activity', chart: 'bar' },
  sleepMinutes: { label: 'Sleep', grant: 'sleep', chart: 'bar' },
  restingBpm: { label: 'Resting heart rate', grant: 'metrics', chart: 'line' },
  hrvMs: { label: 'Heart rate variability', grant: 'metrics', chart: 'line' },
} as const;

export type Metric = keyof typeof metrics;
export const metricKeys = Object.keys(metrics) as Metric[];
export type Day = { date: string } & Record<Metric, number | null>;
export type Range = 7 | 30 | 90;

export interface HealthData {
  grants: Grant[];
  today: string;
  timeZone: string;
  days: Day[];
}

export interface SyncAttempt {
  at: string;
  trigger: 'manual' | 'scheduled';
  outcome: 'success' | 'partial' | 'failed';
  durationMs: number;
  issues: { operation: string; status: number | null; reason: string }[];
}

export interface Dashboard extends HealthData {
  signedIn: boolean;
  userName: string;
  version: string;
  configured: boolean;
  redirectUri?: string;
  connected: boolean;
  reconnectRequired: boolean;
  lastSyncedAt: string | null;
  syncError: string | null;
  syncAction?: 'enable-api' | 'link-account' | 'reconnect' | null;
  partialSync?: boolean;
  syncHistory?: SyncAttempt[];
}

export function connectionState(dashboard: Dashboard) {
  const { signedIn, configured, connected, reconnectRequired, grants: shared, syncError, syncAction } = dashboard;
  const linked = signedIn && (connected || reconnectRequired || shared.length > 0);
  const canSync = linked && configured && !reconnectRequired && shared.length > 0;
  const errorAction = syncError ? syncAction ?? (reconnectRequired ? 'reconnect' : null) : null;

  let reconnectHint = null;
  if (linked && configured && errorAction !== 'reconnect') {
    const missing = grants.filter(grant => !shared.includes(grant));
    if (!canSync) reconnectHint = 'Reconnect Google Health to resume syncing.';
    else if (missing.length) {
      reconnectHint = `Not shared: ${missing.map(grant => permissions[grant].name).join(', ')}. Reconnect to change permissions.`;
    }
  }
  return { linked, canSync, errorAction, reconnectHint };
}

// These are calendar dates in the dashboard's zone, not instants in the browser's zone.
export function datesEndingOn(today: string, range: Range) {
  const end = Date.parse(`${today}T00:00:00Z`);
  return Array.from({ length: range }, (_, i) =>
    new Date(end - (range - i - 1) * 86_400_000).toISOString().slice(0, 10),
  );
}

export function seriesFor(data: HealthData, range: Range, metric: Metric) {
  const dates = datesEndingOn(data.today, range);
  const shared = data.grants.includes(metrics[metric].grant);
  const byDate = new Map(data.days.map(day => [day.date, day[metric]]));
  const values = dates.map(date => shared ? byDate.get(date) ?? null : null);
  const recorded = values.filter(value => value !== null);
  const average = recorded.length
    ? recorded.reduce((sum, value) => sum + value, 0) / recorded.length
    : null;
  return { dates, values, count: recorded.length, average };
}

export function segments(values: (number | null)[]) {
  const lines: { index: number; value: number }[][] = [];
  let line: (typeof lines)[number] = [];
  values.forEach((value, index) => {
    if (value === null) {
      line = [];
    } else {
      if (!line.length) lines.push(line);
      line.push({ index, value });
    }
  });
  return lines;
}

const integer = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
const decimal = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });

export function reading(metric: Metric, value: number | null): string {
  if (value === null) return 'No reading';
  switch (metric) {
    case 'steps': return integer.format(value);
    case 'distanceMeters':
      return value > 0 && value < 1000 ? `${integer.format(value)} m` : `${decimal.format(value / 1000)} km`;
    case 'activeZoneMinutes': return `${integer.format(value)} min`;
    case 'sleepMinutes': {
      const minutes = Math.round(value);
      return `${Math.floor(minutes / 60)}h ${minutes % 60}m`;
    }
    case 'restingBpm': return `${integer.format(value)} bpm`;
    case 'hrvMs': return `${integer.format(value)} ms`;
  }
}

export function dateLabel(date: string, options: Intl.DateTimeFormatOptions = { month: 'short', day: 'numeric' }) {
  return new Intl.DateTimeFormat('en-US', { ...options, timeZone: 'UTC' }).format(new Date(date));
}

export function syncLabel(dashboard: Dashboard): string {
  const { lastSyncedAt, timeZone, partialSync } = dashboard;
  if (!lastSyncedAt) return partialSync ? 'Partial sync · No full sync yet' : 'Not synced yet';
  const date = new Date(lastSyncedAt);
  const prefix = partialSync ? 'Partial sync · Last full sync ' : 'Last synced ';
  return prefix + date.toLocaleString('en-US', {
    timeZone, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
  });
}

export function sampleData(today: string, timeZone: string): HealthData {
  const days = datesEndingOn(today, 90).map((date, i): Day => {
    const steps = Math.round(8060 + 2900 * Math.sin(i * 2.8) + 2360 * Math.cos(i * .28));
    const noWatch = i === 33 || i === 75;
    return {
      date,
      steps: noWatch ? null : steps,
      distanceMeters: noWatch ? null : Math.round(steps * .74),
      activeZoneMinutes: noWatch ? null : Math.round(steps / 210 + 16 * Math.cos(i)),
      sleepMinutes: noWatch || i === 56 ? null : Math.round(438 + 58 * Math.cos(i * 1.7)),
      restingBpm: noWatch ? null : Math.round(61 + 4 * Math.sin(i * 1.9)),
      hrvMs: noWatch || i === 86 ? null : Math.round(48 + 8 * Math.cos(i * 2.4)),
    };
  });
  return { today, timeZone, days, grants };
}
