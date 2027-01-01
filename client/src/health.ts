import { sampleExercise, type ExerciseDetails, type WorkoutLinks } from './exercise.ts';
import { sampleSleep, type SleepDetails } from './sleep.ts';
import { mileMeters } from './workoutFormat.ts';

export const permissions = {
  activity: { name: 'Activity', detail: 'Steps, calories, zones and workout summaries' },
  sleep: { name: 'Sleep', detail: 'Nightly stages, sleep schedule and naps' },
  metrics: { name: 'Heart metrics', detail: 'Heart rate, oxygen, breathing, temperature, body, glucose and local estimates' },
  location: { name: 'Workout routes', detail: 'Read GPS tracks for workout details and optional map previews. Requires Activity.' },
  nutrition: { name: 'Food & water', detail: 'Daily energy, macronutrients and hydration' },
  mindfulness: { name: 'Mindfulness', detail: 'Session minutes and mindful days (Google Health API beta)' },
  ecg: { name: 'ECG', detail: 'Number of ECG recordings, without waveforms or results' },
  rhythm: { name: 'Irregular rhythm', detail: 'Notification counts, without clinical details' },
  android: { name: 'From Android', detail: 'Values you enter, not synced through Google' },
  withings: { name: 'Withings', detail: 'Scale and cuff measurements from your Withings connection' },
} as const;

export type Grant = keyof typeof permissions;
export const grants = (Object.keys(permissions) as Grant[]).filter(key => key !== 'android' && key !== 'withings');
export const standardGrants: Grant[] = ['activity', 'sleep', 'metrics'];
export const optionalGrants = grants.filter(grant => !standardGrants.includes(grant));

type Unit = 'count' | 'distance' | 'min' | 'time' | 'bpm' | 'ms' | '%' | 'kcal' | 'g' | 'kg' | 'm' | 'cm' |
  'mL' | 'breaths/min' | '°C' | 'delta' | 'mg/dL' | 'BMI' | 'ml/kg/min' | 'hours' | 'rpm' | 'mmHg' |
  'm/s' | 'years' | 'kcal/day' | 'score' | 'index' | 'value';
function metric(label: string, grant: Grant, unit: Unit, chart: 'line' | 'bar' = 'bar') {
  return { label, grant, unit, chart };
}

export const androidMetrics = {
  readiness: metric('Readiness', 'android', 'count', 'line'),
  sleepScore: metric('Sleep score', 'android', 'count', 'line'),
  cardioLoad: metric('Cardio load', 'android', 'count'),
  workoutLoad: metric('Workout cardio load', 'android', 'count'),
  weeklyLoadMin: metric('Weekly target minimum', 'android', 'count', 'line'),
  weeklyLoadMax: metric('Weekly target maximum', 'android', 'count', 'line'),
  sleepNeedMinutes: metric('Sleep need', 'android', 'time'),
  sleepDebtMinutes: metric('Sleep debt', 'android', 'time'),
  bodyResponses: metric('Body responses', 'android', 'count'),
  cyclingCadence: metric('Cycling cadence', 'android', 'rpm'),
  systolic: metric('Systolic pressure', 'android', 'mmHg', 'line'),
  diastolic: metric('Diastolic pressure', 'android', 'mmHg', 'line'),
  waistCm: metric('Waist circumference', 'android', 'cm', 'line'),
  boneMassKg: metric('Bone mass', 'android', 'kg', 'line'),
  bodyWaterKg: metric('Body water mass', 'android', 'kg', 'line'),
  heartAge: metric('Heart age', 'android', 'years', 'line'),
  cardioEfficiency: metric('Cardio efficiency', 'android', 'score', 'line'),
  cardioResponsiveness: metric('Cardio responsiveness', 'android', 'score', 'line'),
};
export type AndroidKey = keyof typeof androidMetrics;
export type AndroidReadings = { date: string; values: Partial<Record<AndroidKey, number>> };

export const scaleMetrics = {
  fatMassKg: metric('Fat mass', 'withings', 'kg', 'line'),
  fatFreeMassKg: metric('Fat-free mass', 'withings', 'kg', 'line'),
  muscleMassKg: metric('Muscle mass', 'withings', 'kg', 'line'),
  musclePercent: metric('Muscle percentage', 'withings', '%', 'line'),
  bonePercent: metric('Bone percentage', 'withings', '%', 'line'),
  bodyWaterPercent: metric('Body water percentage', 'withings', '%', 'line'),
  intracellularWaterKg: metric('Intracellular water', 'withings', 'kg', 'line'),
  extracellularWaterKg: metric('Extracellular water', 'withings', 'kg', 'line'),
  visceralFatIndex: metric('Visceral fat index', 'withings', 'index', 'line'),
  basalMetabolicRate: metric('Basal metabolic rate', 'withings', 'kcal/day', 'line'),
  metabolicAge: metric('Metabolic age', 'withings', 'years', 'line'),
  withingsPulse: metric('Scale or cuff pulse', 'withings', 'bpm', 'line'),
  pulseWaveVelocity: metric('Pulse wave velocity', 'withings', 'm/s', 'line'),
  vascularAge: metric('Vascular age', 'withings', 'years', 'line'),
  nerveResponseScore: metric('Nerve response score', 'withings', 'score', 'line'),
  nerveHealthScore: metric('Nerve health score', 'withings', 'score', 'line'),
  leftFootNerveHealth: metric('Nerve health · left foot', 'withings', 'score', 'line'),
  rightFootNerveHealth: metric('Nerve health · right foot', 'withings', 'score', 'line'),
  skinConductance: metric('Electrochemical skin conductance', 'withings', 'value', 'line'),
  withingsGlucose: metric('Withings blood glucose', 'withings', 'mg/dL', 'line'),
  withingsOxygen: metric('Withings SpO₂', 'withings', '%', 'line'),
  withingsVo2Max: metric('Withings VO₂ max', 'withings', 'ml/kg/min', 'line'),
  withingsTemperature: metric('Withings temperature', 'withings', '°C', 'line'),
  withingsBodyTemperature: metric('Withings body temperature', 'withings', '°C', 'line'),
  withingsSkinTemperature: metric('Withings skin temperature', 'withings', '°C', 'line'),
};
export type ScaleMetric = keyof typeof scaleMetrics | 'heightCm' | 'bodyFatPercent';
export type ScaleMass = 'fatFreeMassKg' | 'fatMassKg' | 'muscleMassKg';

export const metrics = {
  steps: metric('Steps', 'activity', 'count'),
  distanceMeters: metric('Distance', 'activity', 'distance'),
  activeZoneMinutes: metric('Active zone minutes', 'activity', 'min'),
  activeMinutes: metric('Moderate + vigorous activity', 'activity', 'min'),
  activeHours: metric('Active hours', 'activity', 'hours'),
  totalCalories: metric('Energy burned', 'activity', 'kcal'),
  activeCalories: metric('Active energy', 'activity', 'kcal'),
  floors: metric('Floors climbed', 'activity', 'count'),
  elevationMeters: metric('Elevation gain', 'activity', 'm'),
  sedentaryMinutes: metric('Inactive time', 'activity', 'time'),
  vo2Max: metric('Cardio fitness · VO₂ max', 'activity', 'ml/kg/min', 'line'),
  lightZoneMinutes: metric('Light heart zone', 'activity', 'min'),
  moderateMinutes: metric('Moderate heart zone', 'activity', 'min'),
  vigorousMinutes: metric('Vigorous heart zone', 'activity', 'min'),
  peakMinutes: metric('Peak heart zone', 'activity', 'min'),
  workoutCount: metric('Workout count', 'activity', 'count'),
  workoutMinutes: metric('Workout duration', 'activity', 'time'),
  workoutDistanceMeters: metric('Workout distance', 'activity', 'distance'),
  workoutCalories: metric('Workout energy', 'activity', 'kcal'),
  runningDistanceMeters: metric('Running distance', 'activity', 'distance'),
  runningMinutes: metric('Running time', 'activity', 'time'),
  mainSleepMinutes: metric('Main sleep', 'sleep', 'time'),
  sleepMinutes: metric('Sleep including naps', 'sleep', 'time'),
  timeInBedMinutes: metric('Time in bed', 'sleep', 'time'),
  timeToSleepMinutes: metric('Time to fall asleep', 'sleep', 'min'),
  sleepEfficiency: metric('Sleep efficiency', 'sleep', '%', 'line'),
  awakeMinutes: metric('Awake time', 'sleep', 'time'),
  remMinutes: metric('REM sleep', 'sleep', 'time'),
  lightMinutes: metric('Light sleep', 'sleep', 'time'),
  deepMinutes: metric('Deep sleep', 'sleep', 'time'),
  sleepShortfall: metric('Below sleep goal', 'sleep', 'time'),
  restingBpm: metric('Resting heart rate', 'metrics', 'bpm', 'line'),
  hrvMs: metric('Heart rate variability', 'metrics', 'ms', 'line'),
  averageBpm: metric('Average heart rate', 'metrics', 'bpm', 'line'),
  minBpm: metric('Lowest heart rate', 'metrics', 'bpm', 'line'),
  maxBpm: metric('Highest heart rate', 'metrics', 'bpm', 'line'),
  oxygenPercent: metric('Oxygen saturation', 'metrics', '%', 'line'),
  respiratoryRate: metric('Breathing rate', 'metrics', 'breaths/min', 'line'),
  skinTemperatureDelta: metric('Skin temperature change', 'metrics', 'delta', 'line'),
  temperatureCelsius: metric('Core temperature', 'metrics', '°C', 'line'),
  weightKg: metric('Weight', 'metrics', 'kg', 'line'),
  heightCm: metric('Height', 'metrics', 'cm', 'line'),
  bodyFatPercent: metric('Body fat', 'metrics', '%', 'line'),
  leanMassKg: metric('Lean mass', 'metrics', 'kg', 'line'),
  bmi: metric('Body mass index', 'metrics', 'BMI', 'line'),
  glucoseMgDl: metric('Blood glucose', 'metrics', 'mg/dL', 'line'),
  foodCalories: metric('Energy consumed', 'nutrition', 'kcal'),
  carbsGrams: metric('Carbohydrates', 'nutrition', 'g'),
  proteinGrams: metric('Protein', 'nutrition', 'g'),
  fatGrams: metric('Fat', 'nutrition', 'g'),
  fiberGrams: metric('Fiber', 'nutrition', 'g'),
  waterMl: metric('Water', 'nutrition', 'mL'),
  mindfulMinutes: metric('Mindful minutes', 'mindfulness', 'min'),
  ecgCount: metric('ECG recordings', 'ecg', 'count'),
  irregularRhythmCount: metric('Irregular rhythm notifications', 'rhythm', 'count'),
  estimatedReadiness: metric('Readiness estimate', 'metrics', 'count', 'line'),
  sleepIndex: metric('Local sleep index', 'sleep', 'count', 'line'),
  weekSleepGap: metric('7-night sleep gap', 'sleep', 'time'),
  estimatedCardioLoad: metric('Estimated cardio load', 'activity', 'count'),
  estimatedWorkoutLoad: metric('Estimated workout load', 'activity', 'count'),
  weeklyCardio: metric('Weekly cardio', 'activity', '%', 'line'),
  weeklyLoadReference: metric('Weekly load baseline', 'activity', 'count', 'line'),
  loadRatio: metric('Training load vs baseline', 'activity', '%', 'line'),
  ...androidMetrics,
  ...scaleMetrics,
};

export type Metric = keyof typeof metrics;
type BodyMetric = 'weightKg' | 'heightCm' | 'leanMassKg' | 'bodyFatPercent';
export const metricKeys = Object.keys(metrics) as Metric[];
export function isWorkoutMetric(metric: Metric) {
  return metric === 'workoutCount' || metric === 'workoutMinutes' || metric === 'workoutDistanceMeters' ||
    metric === 'workoutCalories' || metric === 'runningDistanceMeters' || metric === 'runningMinutes';
}
export type Day = SleepDetails & ExerciseDetails & Partial<Record<Metric, number | null>> & {
  date: string;
  skinTemperatureUnavailable?: boolean;
  withings?: WithingsReading[] | null;
  withingsDaily?: Partial<Record<Metric, number>>;
  googleBody?: Partial<Record<BodyMetric, number | null>>;
  manual?: AndroidReadings['values'];
  loadMaxBpm?: number | null;
  loadObservedMinutes?: number | null;
  loadRatioDate?: string | null;
  weekLoad?: number | null;
  weekGoal?: number | null;
  hourlySteps?: (number | null)[] | null;
  hourlyBpm?: (number | null)[] | null;
  mealCalories?: Record<string, number> | null;
  cardioFitnessLevel?: string | null;
  heartZones?: { heartRateZoneType: string; minBeatsPerMinute: number; maxBeatsPerMinute: number }[] | null;
};
export type Section = 'today' | 'fitness' | 'sleep' | 'health';
export type WorkoutView = Exclude<Section, 'fitness'>;
export interface Layout {
  panels: Partial<Record<Section, Metric[]>>;
  workoutViews?: WorkoutView[] | null;
  endurainBaseUrl?: string | null;
  workoutMiles?: boolean;
  bodyTrendDays?: BodyTrendDays;
  previewRoutes?: boolean;
  workoutStreets?: boolean;
  weeklyCardioTarget?: number | null;
  primary: Metric;
  target: number;
  firstHour: number;
  lastHour: number;
  sleepTarget: number;
  foodTarget: number | null;
  heightCm: number | null;
}
export type Range = 7 | 30 | 90 | 365;

export interface WithingsReading {
  at: string;
  weightKg?: number | null;
  systolic: number | null;
  diastolic: number | null;
  boneMassKg: number | null;
  bodyWaterKg: number | null;
  details?: {
    values: Partial<Record<ScaleMetric, number>>;
    segments: { position: number | null; metric: ScaleMass; kg: number }[];
    model: string | null;
    attribution?: number | null;
  } | null;
}

export function isWithingsMetric(metric: Metric) {
  return metric === 'systolic' || metric === 'diastolic' || metric === 'bodyWaterKg' || metric === 'boneMassKg';
}

export function isBodyMetric(metric: Metric): metric is BodyMetric {
  return metric === 'weightKg' || metric === 'bodyFatPercent' || metric === 'heightCm' || metric === 'leanMassKg';
}

export function readingSource(metric: Metric, day?: Day) {
  if (isWithingsMetric(metric) && day?.manual?.[metric] != null) return ' · Manual';
  if (metrics[metric].grant === 'withings' || day?.withingsDaily?.[metric] != null) return ' · Withings';
  if (day?.[metric] != null && isBodyMetric(metric)) return ' · Google Health';
  return metrics[metric].grant === 'android' && !isWithingsMetric(metric) ? ' · Manual' : '';
}

export interface WithingsStatus {
  configured: boolean;
  connected: boolean;
  coreOnly?: boolean;
  redirectUri: string;
  reconnectRequired: boolean;
  lastSyncedAt: string | null;
  error: string | null;
  from?: string | null;
  through?: string | null;
  historyDays?: number;
  followsGoogle?: boolean;
  checkedDays?: number;
}

export interface EndurainStatus {
  lastSyncedAt: string | null;
  error: string | null;
  from: string | null;
  through: string | null;
  imported: number;
  matched: number;
  pending: boolean;
  historyDays: number;
  followsGoogle: boolean;
  checkedDays?: number;
}

export type EndurainProgress = Omit<EndurainStatus, 'imported' | 'matched'>;

export type WorkoutProvider = 'none' | 'endurain' | 'strava';
export interface StravaStatus {
  imported: number;
  matched: number;
  lastImportedAt: string | null;
  lastImportCount: number;
  inboxUrl: string;
  receiving: boolean;
}

export interface HistoryProgress {
  checked: number;
  total: number;
  workoutDays: number;
  completeStreams: number;
  streams: number;
  metrics?: { type: string; checkedDays: number }[];
  current?: { from: string; through: string; streams: string[] } | null;
}

export type SyncSource = 'google' | 'withings' | 'endurain';

export interface SyncRun {
  id: string;
  source: SyncSource;
  action: 'scheduled' | 'sync' | 'resume' | 'restart' | 'workouts' | 'import';
  from: string;
  through: string;
  startedAt: string;
  finishedAt?: string | null;
  checked?: number | null;
  total?: number | null;
  outcome: 'running' | 'stopping' | 'stopped' | 'interrupted' | 'complete' | 'paused' | 'failed';
  reason?: string | null;
}

export function importStatus(running: boolean | undefined, error: boolean, checked: number, total: number,
  started = false, run?: SyncRun) {
  if (run?.outcome === 'stopping') return 'Stopping';
  if (running) return 'Running';
  if (run?.outcome === 'stopped') return 'Stopped';
  if (run?.outcome === 'interrupted') return 'Interrupted';
  if (error || run?.outcome === 'failed') return 'Needs attention';
  if (total > 0 && checked >= total) return 'Complete';
  return checked || started ? 'Paused' : 'Not started';
}

export function historyPercent(progress: HistoryProgress) {
  if (!progress.total) return 0;
  if (progress.checked >= progress.total) return 100;
  return Math.min(99.9, Math.round(1000 * progress.checked / progress.total) / 10);
}

export interface HealthData {
  grants: Grant[];
  today: string;
  timeZone: string;
  days: Day[];
  historyDays?: number;
  calendarDays?: number;
  exerciseFrom?: string | null;
  exerciseThrough?: string | null;
  withings?: WithingsStatus;
  endurain?: EndurainStatus | null;
  strava?: StravaStatus | null;
  layout?: Layout | null;
  endurainUrl?: string | null;
  workoutLinks?: Record<string, WorkoutLinks>;
  androidDays?: AndroidReadings[];
}

export function supplementalMetric(metric: Metric, sources?: Pick<HealthData, 'endurainUrl' | 'strava' | 'withings'>) {
  return ((!!sources?.endurainUrl || !!sources?.strava) && isWorkoutMetric(metric)) ||
    (!!sources?.withings?.connected && (metrics[metric].grant === 'withings' ||
      isBodyMetric(metric) || metric === 'bmi'));
}

export interface SyncAttempt {
  runId?: string | null;
  at: string;
  trigger: 'manual' | 'scheduled';
  outcome: 'success' | 'partial' | 'failed';
  durationMs: number;
  windowDays?: number | null;
  historyDaysRead?: number | null;
  newChecks?: number | null;
  retries?: number;
  completedStreams?: number | null;
  issues: { operation: string; status: number | null; reason: string; from?: string | null; through?: string | null }[];
}

export interface Dashboard extends HealthData {
  signedIn: boolean;
  userName: string;
  primaryProvider: string;
  primaryProviders: { id: string; name: string; available: boolean }[];
  workoutProvider: WorkoutProvider;
  hasSavedEndurain: boolean;
  providerRevision: string | null;
  version: string;
  configured: boolean;
  redirectUri?: string;
  connected: boolean;
  reconnectRequired: boolean;
  lastSyncedAt: string | null;
  syncError: string | null;
  syncLookbackDays: number | null;
  defaultSyncLookbackDays: number;
  syncAction?: 'enable-api' | 'link-account' | 'reconnect' | null;
  partialSync?: boolean;
  syncRunning?: boolean;
  googleRunning?: boolean;
  withingsRunning?: boolean;
  endurainRunning?: boolean;
  historyProgress?: HistoryProgress | null;
  syncHistory?: SyncAttempt[];
  syncRuns?: SyncRun[];
}

export function syncLookbackInput(dashboard: Dashboard, draft?: string) {
  const value = draft ?? String(dashboard.syncLookbackDays ?? dashboard.defaultSyncLookbackDays);
  const days = Number(value);
  if (!/^\d+$/.test(value) || days > 30) return { value };
  const range = days === 0 ? 'today only' : days === 1 ? 'today and yesterday' : `today and the previous ${days} calendar days`;
  return { value, days, range };
}

export function connectionState(dashboard: Dashboard) {
  const { signedIn, configured, connected, reconnectRequired, grants: shared, syncError, syncAction } = dashboard;
  const linked = signedIn && (connected || reconnectRequired || shared.length > 0);
  const canSync = linked && configured && !reconnectRequired && shared.length > 0;
  const errorAction = syncError ? syncAction ?? (reconnectRequired ? 'reconnect' : null) : null;

  let reconnectHint = null;
  if (linked && configured && errorAction !== 'reconnect') {
    const missing = standardGrants.filter(grant => !shared.includes(grant));
    if (!canSync) reconnectHint = 'Reconnect Google Health to resume syncing.';
    else if (missing.length) {
      reconnectHint = `Not shared: ${missing.map(grant => permissions[grant].name).join(', ')}. Reconnect to change permissions.`;
    }
  }
  return { linked, canSync, errorAction, reconnectHint };
}

// These are calendar dates in the dashboard's zone, not instants in the browser's zone.
export function datesEndingOn(today: string, range: number) {
  const end = Date.parse(`${today}T00:00:00Z`);
  return Array.from({ length: range }, (_, i) =>
    new Date(end - (range - i - 1) * 86_400_000).toISOString().slice(0, 10),
  );
}

export type TrendSource = 'daily' | 'google' | 'withings' | 'manual';

export function comparisonSource(data: HealthData, metric: Metric) {
  if (!data.withings?.connected) return;
  if (isWithingsMetric(metric)) return 'manual';
  if (isBodyMetric(metric) && data.grants.includes('metrics')) return 'google';
}

export const bodyTrendWindows = [0, 7, 14, 30] as const;
export type BodyTrendDays = typeof bodyTrendWindows[number];

export function hasBodyTrend(metric: Metric) {
  return metrics[metric].unit === 'kg' || metric === 'bmi' || metric === 'visceralFatIndex' || metric === 'waistCm' ||
    metric === 'bodyFatPercent' || metric === 'musclePercent' || metric === 'bonePercent' || metric === 'bodyWaterPercent';
}

export function seriesFor(data: HealthData, range: Range, metric: Metric, source: TrendSource = 'daily') {
  const window = hasBodyTrend(metric) ? data.layout?.bodyTrendDays ?? 7 : 0;
  const dates = datesEndingOn(data.today, range + Math.max(0, window - 1));
  const shared = metrics[metric].grant === 'android' || data.grants.includes(metrics[metric].grant) ||
    supplementalMetric(metric, data);
  function value(day: Day) {
    if (source === 'withings') return data.withings?.connected ? day.withingsDaily?.[metric] : null;
    if (source === 'google') return data.grants.includes('metrics') && isBodyMetric(metric) ? day.googleBody?.[metric] : null;
    if (source === 'manual') return isWithingsMetric(metric) ? day.manual?.[metric] : null;
    return day[metric];
  }
  const byDate = new Map(data.days.map(day => [day.date, value(day)]));
  const history = dates.map(date => shared ? byDate.get(date) ?? null : null);
  const values = history.slice(-range);
  const recorded = values.filter(value => value !== null);
  const average = recorded.length
    ? recorded.reduce((sum, value) => sum + value, 0) / recorded.length
    : null;
  const trend = window ? bodyTrend(history, window) : null;
  return { dates: dates.slice(-range), values, count: recorded.length, average, trend };
}

function bodyTrend(history: (number | null)[], window: Exclude<BodyTrendDays, 0>) {
  // Include the days just before the chart, but never predict a value on an unmeasured day.
  const values = history.slice(window - 1).map((reading, i) => {
    if (reading === null) return null;
    const samples = history.slice(i, i + window).filter(value => value !== null);
    return samples.length < 2 ? null : samples.reduce((sum, sample) => sum + sample, 0) / samples.length;
  });
  const lines = segments(values, Math.min(window - 1, 7));
  const latest = lines.at(-1);
  const first = latest?.[0];
  const last = latest?.at(-1);
  const elapsed = first && last ? last.index - first.index : 0;
  const weeklyChange = first && last && elapsed >= 7 ? 7 * (last.value - first.value) / elapsed : null;
  return { window, values, lines, weeklyChange, elapsed };
}

export function segments(values: (number | null)[], maxSpacing = 1) {
  const lines: { index: number; value: number }[][] = [];
  let line: (typeof lines)[number] = [];
  values.forEach((value, index) => {
    if (value === null) return;
    if (!line.length || index - line.at(-1)!.index > maxSpacing) {
      line = [];
      lines.push(line);
    }
    line.push({ index, value });
  });
  return lines;
}

export const kgPerPound = 0.45359237;

function displayScale(unit: Unit, miles: boolean): [divisor: number, suffix: string] {
  switch (unit) {
    case 'distance': return miles ? [mileMeters, ' mi'] : [1000, ' km'];
    case 'm': return miles ? [.3048, ' ft'] : [1, ' m'];
    case 'kg': return miles ? [kgPerPound, ' lb'] : [1, ' kg'];
    case 'time': return [60, 'h'];
    default: return [1, ''];
  }
}

export function trendAxis(metric: Metric, values: number[], miles = false) {
  const { unit, chart } = metrics[metric];
  const [divisor, suffix] = displayScale(unit, miles);
  const peak = Math.max(...values) / divisor;
  const low = chart === 'line' ? Math.min(...values) / divisor : 0;
  const rawStep = Math.max((peak - low) / 4, divisor > 1 || unit === 'delta' ? .01 : chart === 'line' ? .1 : 1);
  const magnitude = 10 ** Math.floor(Math.log10(rawStep));
  const step = ([1, 1.5, 2, 2.5, 3, 4, 5, 6, 8].find(n => n * magnitude >= rawStep) ?? 10) * magnitude;
  const start = Math.floor(low / step) * step - (low !== 0 ? step : 0);
  const min = low < 0 ? start : Math.max(0, start);
  const count = Math.max(4, Math.ceil((peak - min) / step));
  const top = min + step * count;
  const ticks = Array.from({ length: count + 1 }, (_, i) => {
    const value = top - i * step;
    const label = value >= 1000 ? `${+(value / 1000).toFixed(2)}k` : +value.toFixed(3);
    return `${label}${suffix}`;
  });
  return { ticks, min: min * divisor, max: top * divisor };
}

const integer = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
const decimal = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });
const signed = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2, signDisplay: 'exceptZero' });

export function weeklyRate(metric: Metric, change: number, miles: boolean) {
  const unit = metrics[metric].unit;
  const [scale, suffix] = displayScale(unit, miles);
  const label = unit === '%' ? ' pts' : unit === 'cm' ? ' cm' : suffix;
  return `${signed.format(change / scale)}${label}/week`;
}

export function reading(metric: Metric, value: number | null | undefined, miles = false): string {
  if (value == null || !Number.isFinite(value)) return 'No reading';
  const unit = metrics[metric].unit;
  switch (unit) {
    case 'count': return integer.format(value);
    case 'score': case 'index': case 'value': return decimal.format(value);
    case 'distance': case 'm': case 'kg': {
      if (unit === 'distance' && !miles && value > 0 && value < 1000) return `${integer.format(value)} m`;
      const [divisor, suffix] = displayScale(unit, miles);
      return `${decimal.format(value / divisor)}${suffix}`;
    }
    case 'min': case 'ms': case 'kcal': case 'bpm': case 'mL': return `${integer.format(value)} ${unit}`;
    case 'time': {
      const minutes = Math.round(value);
      return `${Math.floor(minutes / 60)}h ${minutes % 60}m`;
    }
    case 'hours': return `${decimal.format(value)} h`;
    case '%': return `${decimal.format(value)}%`;
    case 'delta': return `${value > 0 ? '+' : ''}${decimal.format(value)} °C`;
    case 'BMI': return value.toFixed(1);
    default: return `${decimal.format(value)} ${unit}`;
  }
}

export function dateLabel(date: string, options: Intl.DateTimeFormatOptions = { month: 'short', day: 'numeric' }) {
  return new Intl.DateTimeFormat('en-US', { ...options, timeZone: 'UTC' }).format(new Date(date));
}

export function syncLabel(dashboard: Dashboard): string {
  const { lastSyncedAt, timeZone, partialSync } = dashboard;
  if (dashboard.syncRunning && dashboard.googleRunning === false) {
    const providers = [dashboard.withingsRunning && 'Withings', dashboard.endurainRunning && 'Endurain'].filter(Boolean);
    return providers.length ? `Syncing ${providers.join(' and ')}…` : 'Finishing sync…';
  }
  if (dashboard.syncRunning) return lastSyncedAt ? 'Syncing · Showing saved readings' : 'Syncing your Google Health data…';
  const progress = dashboard.historyProgress;
  const run = dashboard.syncRuns?.find(item => item.source === 'google');
  if (run?.outcome === 'stopped') return 'Google sync stopped · Resume in Sync history';
  if (run?.outcome === 'interrupted') return 'Google sync interrupted · See Sync history';
  if (progress && progress.checked < progress.total) {
    const state = importStatus(false, !!dashboard.syncError || !!partialSync || dashboard.reconnectRequired,
      progress.checked, progress.total, true, run);
    return `History ${state.toLowerCase()} · ${historyPercent(progress)}%`;
  }
  if (run?.outcome === 'failed') return 'Google sync needs attention · See Sync history';
  if (!lastSyncedAt) return partialSync ? 'Partial sync · No full sync yet' : 'Not synced yet';
  const date = new Date(lastSyncedAt);
  const prefix = partialSync ? 'Partial sync · Last full sync ' : 'Last synced ';
  const completed = progress && !partialSync && !dashboard.syncError ? ' · History complete' : '';
  return prefix + date.toLocaleString('en-US', {
    timeZone, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
  }) + completed;
}

export function sampleData(today: string, timeZone: string): HealthData {
  const days = datesEndingOn(today, 90).map((date, i): Day => {
    const steps = Math.round(8060 + 2900 * Math.sin(i * 2.8) + 2360 * Math.cos(i * .28));
    const noWatch = i === 33 || i === 75;
    const rest = Math.round(61 + 4 * Math.sin(i * 1.9));
    const minutes = Math.round(438 + 58 * Math.cos(i * 1.7));
    const hourly = Array.from({ length: 24 }, (_, h) => h < 6 || h >= 23 ? 0 :
      Math.round(40 + 740 * Math.sin((i + h) * 5) ** 2));
    const stepTotal = hourly.reduce((a, b) => a + b, 0);
    const moderate = Math.round(steps / 250);
    const vigorous = i % 16;
    const peak = i % 4;
    return {
      date,
      ...sampleExercise(date, i),
      ...(!noWatch && i !== 56 && sampleSleep(date, minutes, i)),
      steps: noWatch ? null : steps,
      distanceMeters: noWatch ? null : Math.round(steps * .74),
      hourlySteps: noWatch ? null : hourly.map(v => Math.round(v * steps / stepTotal)),
      activeZoneMinutes: noWatch ? null : moderate + (vigorous + peak) * 2,
      estimatedCardioLoad: noWatch ? null : 18 + steps / 500 + vigorous,
      estimatedWorkoutLoad: noWatch ? null : i % 7 === 1 ? 0 : 8 + vigorous,
      loadObservedMinutes: noWatch ? null : 1310 + i, loadMaxBpm: noWatch ? null : 195,
      activeMinutes: noWatch ? null : moderate + vigorous + peak,
      moderateMinutes: noWatch ? null : moderate, vigorousMinutes: noWatch ? null : vigorous,
      peakMinutes: noWatch ? null : peak, lightZoneMinutes: noWatch ? null : 180 + i % 39,
      totalCalories: noWatch ? null : Math.round(1470 + steps / 12),
      activeCalories: noWatch ? null : Math.round(steps / 12),
      floors: noWatch ? null : 5 + i % 12, elevationMeters: noWatch ? null : (5 + i % 12) * 3.1,
      sedentaryMinutes: noWatch ? null : 615 + i % 85,
      vo2Max: noWatch ? null : 39 + Math.round(i / 21), cardioFitnessLevel: 'GOOD',
      restingBpm: noWatch ? null : rest,
      hrvMs: noWatch || i === 86 ? null : Math.round(48 + 8 * Math.cos(i * 2.4)),
      hourlyBpm: noWatch ? null : hourly.map((v, h) => Math.round(rest - 3 + v / 30 + (h === 16 ? 53 : 0))),
      averageBpm: noWatch ? null : rest + 10, minBpm: noWatch ? null : rest - 7, maxBpm: noWatch ? null : 143 + i % 23,
      heartZones: ['LIGHT', 'MODERATE', 'VIGOROUS', 'PEAK'].map((heartRateZoneType, j) => ({
        heartRateZoneType, minBeatsPerMinute: [40, 112, 135, 165][j]!, maxBeatsPerMinute: [111, 134, 164, 195][j]!,
      })),
      oxygenPercent: noWatch ? null : 96 + i % 3, respiratoryRate: noWatch ? null : 14.6 + Math.sin(i),
      skinTemperatureDelta: noWatch ? null : .6 * Math.cos(i), temperatureCelsius: i % 5 === 4 ? 36.7 : null,
      weightKg: i % 3 !== 1 ? 71.8 + .4 * Math.cos(i) - .014 * i : null,
      bodyFatPercent: i % 3 !== 1 ? 22 + Math.sin(i) : null, heightCm: i === 0 ? 173 : null,
      withings: i % 3 === 2 ? [{
        at: `${date}T07:30:00Z`, weightKg: 71.8 + .4 * Math.cos(i) - .014 * i, boneMassKg: 2.9,
        bodyWaterKg: 39.4, systolic: null, diastolic: null, details: {
          model: 'Body Scan', values: { fatMassKg: 15.4 + .4 * Math.sin(i), muscleMassKg: 52.1 + .2 * Math.sin(i),
            withingsPulse: 70 + i % 6, pulseWaveVelocity: 7.2 + .2 * Math.cos(i), nerveResponseScore: 80 - i % 7 },
          segments: [{ position: 3, metric: 'muscleMassKg', kg: 3.12 }, { position: 2, metric: 'muscleMassKg', kg: 3.23 }],
        },
      }, { at: `${date}T08:10:00Z`, systolic: 116 + i % 6, diastolic: 71 + i % 5, bodyWaterKg: null, boneMassKg: null }] : null,
      glucoseMgDl: i % 2 ? 91 + i % 13 : null,
      foodCalories: 1810 + i % 11 * 27, carbsGrams: 218 + i % 20, fatGrams: 62 + i % 9,
      mealCalories: { Breakfast: 405, Lunch: 514, Dinner: 689 + i % 11 * 27, Snacks: 202 },
      proteinGrams: 91 + i % 12, fiberGrams: 23 + i % 8, waterMl: 1500 + (i % 6) * 175,
      mindfulMinutes: i % 4 ? i % 12 + 5 : null, ecgCount: i % 14 === 5 ? 1 : null,
    };
  });
  const androidDays = days.map(({ date }, i) => ({
    date, values: {
      readiness: 64 + Math.round(18 * Math.sin(i)), sleepScore: 81 + Math.round(9 * Math.cos(i)),
      cardioLoad: 28 + i % 18, workoutLoad: 16 + i % 8, weeklyLoadMin: 185, weeklyLoadMax: 275,
      sleepNeedMinutes: 480, sleepDebtMinutes: 34 + i % 20,
    },
  }));
  return { today, timeZone, days, grants, androidDays, withings: {
    configured: true, connected: true, reconnectRequired: false, redirectUri: '', lastSyncedAt: null, error: null,
  } };
}
