import type { WorkoutSelection } from './routes.ts';

export interface WorkoutSplit {
  activeSeconds?: number | null;
  elapsedSeconds?: number | null;
  distanceMeters?: number | null;
  paceSecondsPerKm?: number | null;
  averageBpm?: number | null;
}

export interface WorkoutRoute {
  segments: [number, number][][];
}

export interface WorkoutSample {
  seconds: number;
  distanceMeters?: number | null;
  elevationMeters?: number | null;
  bpm?: number | null;
  speedMps?: number | null;
  cadence?: number | null;
  powerWatts?: number | null;
  temperatureCelsius?: number | null;
  latitude?: number | null;
  longitude?: number | null;
}

export interface WorkoutLinks {
  strava: string | null;
  endurain: string | null;
  separate?: boolean;
}

export interface WorkoutTelemetry extends WorkoutRoute {
  samples: WorkoutSample[];
  maxBpm?: number | null;
  warning?: string | null;
}

export interface EndurainActivity {
  links: WorkoutLinks;
  samples: WorkoutSample[];
  name: string | null;
  location: string | null;
  averageBpm: number | null;
  maxBpm: number | null;
  elevationGainMeters: number | null;
  elevationLossMeters: number | null;
  averageSpeedMps: number | null;
  maxSpeedMps: number | null;
  averageCadence: number | null;
  maxCadence: number | null;
  averagePowerWatts: number | null;
  maxPowerWatts: number | null;
  zones?: { number: number; range: string | null; seconds: number }[];
}

function endurainUrl(value: string) {
  const url = URL.canParse(value) && !value.includes('\\') ? new URL(value) : null;
  if (!url || url.username || url.password || !(url.protocol === 'https:' ||
    url.protocol === 'http:' && ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname)) ||
    !/^(?:\/[a-zA-Z0-9_-]+)*\/?$/.test(url.pathname)) {
    throw new Error('Use the HTTPS address of your Endurain server, without credentials.');
  }
  return url;
}

export function endurainBaseUrl(input?: string | null) {
  if (!input?.trim()) return null;
  const url = endurainUrl(input.trim());
  if (url.search || url.hash || /\/activit(?:y\/[^/]+|ies)\/?$/.test(url.pathname)) {
    throw new Error('Enter the base URL of Endurain, not an activity or search page.');
  }
  return url.origin + url.pathname.replace(/\/$/, '');
}

export function activityLinks(stravaInput: string, endurainInput: string, separate = false): WorkoutLinks {
  const strava = stravaInput.trim();
  const endurain = endurainInput.trim();
  const match = strava.match(/^(?:https:\/\/(?:www\.)?strava\.com\/activities\/)?([1-9]\d{0,23})\/?(?:[?#].*)?$/);
  if (strava && !match) throw new Error('Enter a Strava activity ID or the full strava.com/activities/ link.');
  let link: string | null = null;
  if (endurain) {
    const url = endurainUrl(endurain);
    if (!/\/activity\/(?:[1-9]\d{0,18}|[\da-fA-F]{8}-(?:[\da-fA-F]{4}-){3}[\da-fA-F]{12})\/?$/.test(url.pathname)) {
      throw new Error('Paste the full HTTPS activity link from your Endurain server.');
    }
    link = url.origin + url.pathname.replace(/\/$/, '');
  }
  return { strava: match ? `https://www.strava.com/activities/${match[1]}` : null, endurain: link, ...(separate && { separate }) };
}

export const workoutSourceLabels = {
  google: 'Google Health',
  endurain: 'Endurain',
  strava: 'Strava',
  both: 'Google Health + Endurain',
  'google-strava': 'Google Health + Strava',
};
export type WorkoutSource = keyof typeof workoutSourceLabels;
export const workoutSources = Object.keys(workoutSourceLabels) as WorkoutSource[];

export interface Workout extends WorkoutSplit {
  id?: string | null;
  source?: WorkoutSource;
  sourceLinks?: WorkoutLinks | null;
  stravaName?: string | null;
  endurainName?: string | null;
  endurainAverageBpm?: number | null;
  maxBpm?: number | null;
  match?: 'link' | 'strava' | 'automatic' | null;
  hasGps?: boolean | null;
  startTime?: string | null;
  type: string;
  startMinute: number;
  isRun: boolean;
  calories?: number | null;
  steps?: number | null;
  elevationGainMeters?: number | null;
  speedKph?: number | null;
  cadence?: number | null;
  strideMeters?: number | null;
  lightSeconds?: number | null;
  moderateSeconds?: number | null;
  vigorousSeconds?: number | null;
  peakSeconds?: number | null;
  activeZoneMinutes?: number | null;
  runVo2Max?: number | null;
  swimLengths?: number | null;
  groundContactMs?: number | null;
  verticalOscillationCm?: number | null;
  splits?: WorkoutSplit[] | null;
}

export interface ExerciseDetails {
  workouts?: Workout[] | null;
}

export type WorkoutEntry = Workout & { date: string; dayIndex?: number };
type ExerciseDay = ExerciseDetails & { date: string };

export function workoutSource({ id, source }: Pick<Workout, 'id' | 'source'>): WorkoutSource {
  if (id?.startsWith('endurain:')) return 'endurain';
  if (id?.startsWith('strava:')) return 'strava';
  return source ?? 'google';
}

export function isStandaloneImport(source: WorkoutSource) {
  return source === 'endurain' || source === 'strava';
}

export function workoutShortcuts(workout: Workout, saved?: WorkoutLinks, live?: WorkoutLinks): WorkoutLinks {
  const cached = workout.sourceLinks;
  if (workoutSource(workout) === 'strava') return { strava: cached?.strava ?? null, endurain: null };
  if (saved?.separate) return saved;
  return {
    strava: saved?.strava ?? live?.strava ?? cached?.strava ?? null,
    endurain: saved?.endurain ?? live?.endurain ?? cached?.endurain ?? null,
  };
}

function nearbyActivities(days: ExerciseDay[], target: WorkoutEntry, source: 'endurain' | 'strava') {
  const day = Date.parse(target.date);
  const choices = [];
  for (const { date, workouts } of days) {
    if (!workouts?.length) continue;
    // Include the adjacent civil dates so recordings across midnight can be paired.
    const minutes = (Date.parse(date) - day) / 60000;
    if (Math.abs(minutes) > 1440) continue;
    for (const workout of workouts) {
      if (workoutSource(workout) !== source) continue;
      const links = workoutShortcuts(workout);
      const url = links[source];
      if (!url) continue;
      choices.push({ date, workout, ...links, url, difference: Math.abs(minutes + workout.startMinute - target.startMinute) });
    }
  }
  return choices.sort((a, b) => a.difference - b.difference);
}

export const nearbyEndurain = (days: ExerciseDay[], target: WorkoutEntry) => nearbyActivities(days, target, 'endurain');
export const nearbyStrava = (days: ExerciseDay[], target: WorkoutEntry) => nearbyActivities(days, target, 'strava');

export function workoutsThrough(days: ExerciseDay[], date: string): WorkoutEntry[] {
  return days.filter(day => day.date <= date)
    .flatMap(day => (day.workouts ?? []).map((workout, dayIndex) => ({ ...workout, date: day.date, dayIndex })))
    .sort((a, b) => b.date.localeCompare(a.date) || b.startMinute - a.startMinute);
}

// Older summaries without an API ID can still be opened, but never sent to the telemetry or links API.
export function workoutKey({ id, date, startMinute, dayIndex = 0 }: WorkoutEntry) {
  return id || `summary:${date}:${startMinute}:${dayIndex}`;
}

export function workoutById(days: ExerciseDay[], today: string, id?: string): WorkoutEntry | undefined {
  if (!id) return;
  for (const { date, workouts } of days) {
    if (date > today || !workouts) continue;
    for (const [dayIndex, workout] of workouts.entries()) {
      if (workout.id && workout.id !== id) continue;
      const entry = { ...workout, date, dayIndex };
      if (workoutKey(entry) === id) return entry;
    }
  }
}

export function workoutCoverage(days: ExerciseDay[], date: string, earliest?: string) {
  const coveredFrom = earliest && earliest <= date ? earliest : null;
  let start = coveredFrom;
  let total = 0;
  for (const day of days) {
    if (day.date > date || !day.workouts?.length) continue;
    // Saved sessions may predate the known sync window without proving coverage in between.
    if (!start || day.date < start) start = day.date;
    total += day.workouts.length;
  }
  return { start, coveredFrom, total };
}

export function workoutMonths(start: string | null, date: string) {
  const months: string[] = [];
  const cursor = new Date(`${start ?? date}T00:00:00Z`);
  cursor.setUTCDate(1);
  const end = Date.parse(`${date}T00:00:00Z`);
  while (cursor.getTime() <= end) {
    months.push(cursor.toISOString().slice(0, 7));
    cursor.setUTCMonth(cursor.getUTCMonth() + 1);
  }
  return months;
}

export const workoutActivity = (workout: Workout) => workout.isRun ? 'RUNNING' : workout.type;

export function workoutLog(days: ExerciseDay[], date: string, earliest?: string) {
  const history = workoutsThrough(days, date);
  const coverage = workoutCoverage(days, date, earliest);
  const types = [...new Set(history.map(workoutActivity))].sort();
  const periods = [...new Set(history.map(w => w.date.slice(0, 7)))];
  return { history, coverage, months: workoutMonths(coverage.start, date), types, periods };
}

export function workoutView({ history, months, types, periods }: ReturnType<typeof workoutLog>, selection: WorkoutSelection = {}) {
  const { all } = selection;
  const day = selection.day && history.some(w => w.date === selection.day) ? selection.day : undefined;
  const month = day?.slice(0, 7) ?? months.find(m => m === selection.month);
  const activity = all ? types.find(type => type === selection.activity) : undefined;
  const periodMonth = all && selection.period
    ? periods.find(p => p === selection.period || p.slice(0, 4) === selection.period) : undefined;
  const period = periodMonth ? selection.period : undefined;
  const source = all ? workoutSources.find(s => s === selection.source) : undefined;
  // A calendar day temporarily replaces the filtered list, not its filters or page.
  const list = workoutPage(history, { activity, period, source, page: all ? selection.page : undefined });
  const results = day ? workoutPage(history, { period: day, page: selection.dayPage }) : list;
  const view: WorkoutSelection = {
    all, month, day, activity, period, source,
    page: list.page > 1 ? list.page : undefined,
    dayPage: day && results.page > 1 ? results.page : undefined,
  };
  return { view, results, month: month ?? periodMonth ?? months.at(-1)! };
}

export function workoutPage(history: WorkoutEntry[], { activity, period, source, page = 1 }: {
  activity?: string; period?: string; source?: string; page?: number;
}) {
  const size = 20;
  // A civil-date prefix selects a year, month or individual day without changing the dashboard date.
  const matches = activity || period || source ? history.filter(w =>
    (!activity || workoutActivity(w) === activity) && (!period || w.date.startsWith(period)) &&
    (!source || workoutSource(w) === source)) : history;
  const pages = Math.max(1, Math.ceil(matches.length / size));
  const current = Number.isSafeInteger(page) ? Math.max(1, Math.min(page, pages)) : 1;
  const offset = (current - 1) * size;
  return { workouts: matches.slice(offset, offset + size), total: matches.length, page: current, pages, offset };
}

export function calendarMonth(month: string) {
  const first = new Date(`${month}-01T00:00:00Z`);
  const offset = (first.getUTCDay() + 6) % 7;
  first.setUTCMonth(first.getUTCMonth() + 1, 0);
  const dates = Array.from({ length: first.getUTCDate() }, (_, i) => `${month}-${String(i + 1).padStart(2, '0')}`);
  return { offset, dates };
}

export function workoutPace(workout: WorkoutSplit & Pick<Workout, 'speedKph'>) {
  const { paceSecondsPerKm, speedKph, distanceMeters, activeSeconds, elapsedSeconds } = workout;
  if (paceSecondsPerKm && paceSecondsPerKm > 0) return paceSecondsPerKm;
  if (speedKph && speedKph > 0) return 3600 / speedKph;
  const seconds = activeSeconds ?? elapsedSeconds;
  return distanceMeters && distanceMeters > 0 && seconds && seconds > 0 ? seconds * 1000 / distanceMeters : null;
}

export function clockLabel(seconds: number) {
  const rounded = Math.round(seconds);
  return `${Math.floor(rounded / 60)}:${String(rounded % 60).padStart(2, '0')}`;
}

function sum(workouts: Workout[], value: (w: Workout) => number | null | undefined) {
  let total: number | null = null;
  for (const workout of workouts) {
    const n = value(workout);
    if (n != null) total = (total ?? 0) + n;
  }
  return total;
}

function minutes(workouts: Workout[]) {
  const seconds = sum(workouts, w => w.activeSeconds ?? w.elapsedSeconds);
  return seconds == null ? null : seconds / 60;
}

function totals(workouts: Workout[]) {
  const runs = workouts.filter(w => w.isRun);
  return {
    workoutCount: workouts.length || null,
    workoutMinutes: minutes(workouts),
    workoutDistanceMeters: sum(workouts, w => w.distanceMeters),
    workoutCalories: sum(workouts, w => w.calories),
    runningDistanceMeters: sum(runs, w => w.distanceMeters),
    runningMinutes: minutes(runs),
  };
}

export function exerciseWeek(history: WorkoutEntry[], dates: string[]) {
  const week = history.filter(w => dates.includes(w.date));
  const days = dates.map(date => {
    const workouts = week.filter(w => w.date === date);
    return { date, count: workouts.length, minutes: minutes(workouts) };
  });
  const runs = week.filter(w => w.isRun);
  // Weight by distance, pairing readings within each run so a missing time never lowers the average pace.
  let meters = 0;
  let weightedPace = 0;
  for (const run of runs) {
    const pace = workoutPace(run);
    if (run.distanceMeters && pace != null) {
      meters += run.distanceMeters;
      weightedPace += pace * run.distanceMeters;
    }
  }
  return {
    ...totals(week), days, exerciseDays: days.filter(day => day.count > 0).length,
    includesElapsed: week.some(w => w.activeSeconds == null && w.elapsedSeconds != null),
    runCount: runs.length,
    runningPace: meters ? weightedPace / meters : runs.length === 1 ? workoutPace(runs[0]!) : null,
  };
}

export function sampleExercise(date: string, index: number) {
  const weekday = new Date(`${date}T00:00:00Z`).getUTCDay();
  const workouts: Workout[] = [];
  const variation = index % 7;
  if (weekday === 2 || weekday === 6) {
    const trail = weekday === 6;
    const splits = Array.from({ length: (trail ? 6 : 4) + index % 3 }, (_, lap) => ({
      distanceMeters: 1000, activeSeconds: (trail ? 355 : 310) + (index + lap * 13) % 35,
      averageBpm: 133 + lap * 3 + variation,
    }));
    const activeSeconds = splits.reduce((total, lap) => total + lap.activeSeconds, 0);
    workouts.push({
      type: trail ? 'TRAIL_RUN' : 'RUNNING', isRun: true, startMinute: 401 + variation * 5,
      activeSeconds, elapsedSeconds: activeSeconds + 86, distanceMeters: 1000 * splits.length,
      paceSecondsPerKm: activeSeconds / splits.length, calories: splits.length * 61,
      steps: splits.length * 918, elevationGainMeters: (trail ? 122 : 16) + variation,
      cadence: 163 + variation, strideMeters: 1.09, averageBpm: 141 + variation, splits,
      groundContactMs: 240 + variation, verticalOscillationCm: 8.3, runVo2Max: 41,
      lightSeconds: 120, moderateSeconds: 540, vigorousSeconds: activeSeconds - 780, peakSeconds: 120,
    });
  } else if (weekday === 4) {
    workouts.push({
      type: 'BIKING', isRun: false, startMinute: 1025 + variation, activeSeconds: 2700, elapsedSeconds: 2850,
      distanceMeters: 14400, speedKph: 19.2, calories: 351, averageBpm: 127 + variation, elevationGainMeters: 84,
    });
  } else if (weekday === 1 || weekday === 5) {
    if (weekday === 5) workouts.push({
      type: 'STRENGTH_TRAINING', isRun: false, startMinute: 1065, activeSeconds: 1980 + 60 * variation,
      calories: 198 + variation, averageBpm: 118,
    });
    workouts.push({
      type: 'WALKING', isRun: false, startMinute: 492 + variation, activeSeconds: 1320 + variation * 60,
      distanceMeters: 1740 + variation * 75, steps: 2170 + variation * 95, calories: 106, averageBpm: 98,
    });
  }
  return {
    ...totals(workouts),
    workouts: workouts.length ? workouts.map((workout, i) => ({
      ...workout, id: `preview-${date}-${i}`, hasGps: workout.type !== 'STRENGTH_TRAINING',
    })) : null,
  };
}
