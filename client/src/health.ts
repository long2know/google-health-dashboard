import { sampleExercise, type ExerciseDetails, type WorkoutLinks } from './exercise.ts';
import { sampleSleep, type SleepDetails } from './sleep.ts';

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
} as const;

export type Grant = keyof typeof permissions;
export const grants = (Object.keys(permissions) as Grant[]).filter(key => key !== 'android');
export const standardGrants: Grant[] = ['activity', 'sleep', 'metrics'];
export const optionalGrants = grants.filter(grant => !standardGrants.includes(grant));

type Unit = 'count' | 'distance' | 'min' | 'time' | 'bpm' | 'ms' | '%' | 'kcal' | 'g' | 'kg' | 'm' | 'cm' |
  'mL' | 'breaths/min' | '°C' | 'delta' | 'mg/dL' | 'BMI' | 'ml/kg/min' | 'hours' | 'rpm' | 'mmHg';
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
};
export type AndroidKey = keyof typeof androidMetrics;
export type AndroidReadings = { date: string; values: Partial<Record<AndroidKey, number>> };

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
};

export type Metric = keyof typeof metrics;
export const metricKeys = Object.keys(metrics) as Metric[];
export type Day = SleepDetails & ExerciseDetails & Partial<Record<Metric, number | null>> & {
  date: string;
  withings?: WithingsReading[] | null;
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
  systolic: number | null;
  diastolic: number | null;
  boneMassKg: number | null;
  bodyWaterKg: number | null;
}

export function isWithingsMetric(metric: Metric) {
  return metric === 'systolic' || metric === 'diastolic' || metric === 'bodyWaterKg' || metric === 'boneMassKg';
}

export function readingSource(metric: Metric, day?: Day) {
  if (metrics[metric].grant !== 'android') return '';
  return isWithingsMetric(metric) && day?.[metric] != null && day.manual?.[metric] == null
    ? ' · Withings' : ' · Manual';
}

export interface WithingsStatus {
  configured: boolean;
  connected: boolean;
  redirectUri: string;
  reconnectRequired: boolean;
  lastSyncedAt: string | null;
  error: string | null;
  from?: string | null;
}

export interface HistoryProgress {
  checked: number;
  total: number;
  workoutDays: number;
  completeStreams: number;
  streams: number;
}

export interface HealthData {
  grants: Grant[];
  today: string;
  timeZone: string;
  days: Day[];
  historyDays?: number;
  exerciseFrom?: string | null;
  exerciseThrough?: string | null;
  withings?: WithingsStatus;
  layout?: Layout | null;
  endurainUrl?: string | null;
  workoutLinks?: Record<string, WorkoutLinks>;
  androidDays?: AndroidReadings[];
}

export interface SyncAttempt {
  at: string;
  trigger: 'manual' | 'scheduled';
  outcome: 'success' | 'partial' | 'failed';
  durationMs: number;
  windowDays?: number | null;
  historyDaysRead?: number | null;
  retries?: number;
  completedStreams?: number | null;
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
  syncRunning?: boolean;
  historyProgress?: HistoryProgress | null;
  syncHistory?: SyncAttempt[];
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

export function seriesFor(data: HealthData, range: Range, metric: Metric) {
  const dates = datesEndingOn(data.today, range);
  const shared = metrics[metric].grant === 'android' || data.grants.includes(metrics[metric].grant);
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

export function reading(metric: Metric, value: number | null | undefined): string {
  if (value == null || !Number.isFinite(value)) return 'No reading';
  const unit = metrics[metric].unit;
  switch (unit) {
    case 'count': return integer.format(value);
    case 'distance':
      return value > 0 && value < 1000 ? `${integer.format(value)} m` : `${decimal.format(value / 1000)} km`;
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
  if (dashboard.syncRunning) return lastSyncedAt ? 'Syncing · Showing saved readings' : 'Syncing your Google Health data…';
  if (!lastSyncedAt) return partialSync ? 'Partial sync · No full sync yet' : 'Not synced yet';
  const date = new Date(lastSyncedAt);
  const prefix = partialSync ? 'Partial sync · Last full sync ' : 'Last synced ';
  const progress = dashboard.historyProgress;
  const remaining = progress && progress.checked < progress.total && !partialSync
    ? ` · History ${Math.floor(100 * progress.checked / progress.total)}%` : '';
  return prefix + date.toLocaleString('en-US', {
    timeZone, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
  }) + remaining;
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
  return { today, timeZone, days, grants, androidDays };
}
