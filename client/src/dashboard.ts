import {
  bodyTrendWindows, datesEndingOn, metricKeys, metrics, supplementalMetric, type Day, type Grant, type HealthData,
  type Layout, type Metric, type Section, type WorkoutView,
} from './health.ts';
import { activeHours } from './activity.ts';
import { exerciseWeek, workoutsThrough } from './exercise.ts';
import { withEstimates } from './estimates.ts';
import { dailyWithings } from './withings.ts';
import { mileMeters } from './workoutFormat.ts';

export const sections = { today: 'Today', fitness: 'Fitness', sleep: 'Sleep', health: 'Health' } as const;

export const defaultPanels: Record<Section, Metric[]> = {
  today: ['steps', 'estimatedReadiness', 'mainSleepMinutes', 'distanceMeters', 'activeZoneMinutes', 'restingBpm'],
  fitness: ['weeklyCardio', 'totalCalories', 'restingBpm', 'hrvMs', 'steps', 'activeZoneMinutes', 'distanceMeters', 'floors', 'vo2Max'],
  sleep: ['mainSleepMinutes', 'timeInBedMinutes', 'sleepEfficiency', 'remMinutes', 'lightMinutes', 'deepMinutes'],
  health: ['averageBpm', 'weeklyCardio', 'restingBpm', 'hrvMs', 'oxygenPercent', 'activeZoneMinutes',
    'vo2Max', 'weightKg', 'totalCalories', 'foodCalories', 'respiratoryRate', 'skinTemperatureDelta'],
};

export const goals: { metric: Metric; value: number; unit: string }[] = [
  { metric: 'steps', value: 10000, unit: 'steps' },
  { metric: 'activeZoneMinutes', value: 22, unit: 'minutes' },
  { metric: 'distanceMeters', value: 5000, unit: 'meters' },
  { metric: 'floors', value: 10, unit: 'floors' },
  { metric: 'activeMinutes', value: 30, unit: 'minutes' },
  { metric: 'activeCalories', value: 350, unit: 'kcal' },
  { metric: 'mainSleepMinutes', value: 480, unit: 'minutes' },
  { metric: 'workoutMinutes', value: 30, unit: 'minutes' },
  { metric: 'waterMl', value: 2000, unit: 'mL' },
];

export function goalInput(layout: Layout) {
  const goal = goals.find(g => g.metric === layout.primary) ?? goals[0]!;
  const distance = goal.metric === 'distanceMeters';
  const scale = distance ? (layout.workoutMiles ? mileMeters : 1000) : 1;
  const value = layout.target / scale;
  const min = 1 / scale;
  const max = 1_000_000 / scale;
  return {
    unit: distance ? (layout.workoutMiles ? 'mi' : 'km') : goal.unit,
    value: distance && value >= min && value <= max ? Number(value.toFixed(3)) : value,
    min, max, step: distance ? 'any' : 1,
    toTarget: (entered: number) => entered * scale,
  };
}

export function initialLayout(grants: Grant[]): Layout {
  const goal = goals.find(g => grants.includes(metrics[g.metric].grant)) ?? goals[0]!;
  return {
    panels: {}, workoutViews: ['today'], primary: goal.metric, target: goal.value, firstHour: 9, lastHour: 18,
    sleepTarget: 480, foodTarget: null, heightCm: null,
  };
}

export function hasWorkoutWidget(section: Section, layout: Layout) {
  const saved = layout.workoutViews;
  return section !== 'fitness' && (Array.isArray(saved) ? saved.includes(section) : section === 'today');
}

export function setWorkoutWidget(layout: Layout, section: WorkoutView, pinned: boolean): Layout {
  const views: WorkoutView[] = ['today', 'sleep', 'health'];
  const workoutViews = views.filter(view => view === section ? pinned : hasWorkoutWidget(view, layout));
  return { ...layout, workoutViews };
}

export function recentWorkouts(days: Day[], date: string) {
  const history = workoutsThrough(days, date);
  return { latest: history.slice(0, 3), week: exerciseWeek(history, datesEndingOn(date, 7)) };
}

export function panelKeys(section: Section, data: HealthData): Metric[] {
  const saved = data.layout?.panels[section]?.filter(k => Object.hasOwn(metrics, k));
  if (saved?.length) return saved;
  if (section !== 'today') return defaultPanels[section];
  const shared = (key: Metric) => hasMetric(key, data.grants, data) && metrics[key].grant !== 'android';
  const candidates = [...new Set([...defaultPanels.today, ...metricKeys])];
  return candidates.filter(shared).slice(0, 6);
}

export function missingGrant(metric: Metric, grants: Grant[]): Grant | null {
  const grant = metrics[metric].grant;
  if (grant === 'android') return null;
  if (!grants.includes(grant)) return grant;
  if (metric === 'estimatedReadiness' && !grants.includes('sleep')) return 'sleep';
  if (['estimatedCardioLoad', 'estimatedWorkoutLoad', 'weeklyLoadReference', 'weeklyCardio', 'loadRatio'].includes(metric)
    && !grants.includes('metrics')) return 'metrics';
  return null;
}

export function hasMetric(metric: Metric, grants: Grant[], sources?: Pick<HealthData, 'endurainUrl' | 'strava' | 'withings'>) {
  return supplementalMetric(metric, sources) || missingGrant(metric, grants) === null;
}

export function offsetDate(date: string, days: number) {
  return new Date(Date.parse(`${date}T00:00:00Z`) + days * 86400000).toISOString().slice(0, 10);
}

export function chartDays(data: HealthData, layout: Layout): Day[] {
  let height = layout.heightCm;
  const googleMetrics = data.grants.includes('metrics');
  const byDate = new Map(data.days.map(day => [day.date, day]));
  const manual = new Map(data.androidDays?.map(entry => [entry.date, entry.values]));
  const days = datesEndingOn(data.today, data.calendarDays ?? data.historyDays ?? 90).map(date => {
    const row = byDate.get(date);
    const entered = manual.get(date);
    const scale = dailyWithings(row?.withings);
    const fat = row?.bodyFatPercent;
    const googleLean = googleMetrics && row?.weightKg && fat != null && fat >= 0 && fat <= 100
      ? row.weightKg * (1 - fat / 100) : null;
    const googleBody = googleMetrics && row ? {
      weightKg: row.weightKg, heightCm: row.heightCm, bodyFatPercent: fat, leanMassKg: googleLean,
    } : undefined;
    const day: Day = { date, ...row, ...(!googleMetrics && { weightKg: null, heightCm: null, bodyFatPercent: null }),
      ...scale, ...entered, manual: entered, withingsDaily: scale, googleBody };
    if (layout.heightCm == null && day.heightCm != null && day.heightCm > 0) height = day.heightCm;
    const kg = day.weightKg;
    return {
      ...day,
      activeHours: day.hourlySteps ? activeHours(day.hourlySteps, layout.firstHour, layout.lastHour).count : null,
      bmi: kg && height && height > 0 ? kg / (height / 100) ** 2 : null,
      leanMassKg: scale?.leanMassKg ?? googleLean,
      sleepShortfall: day.mainSleepMinutes != null ? Math.max(0, layout.sleepTarget - day.mainSleepMinutes) : null,
    };
  });
  return withEstimates(days, data.grants, layout.sleepTarget, layout.weeklyCardioTarget);
}

// Slice after deriving estimates so baselines are intact even at the start of a trend.
export function dashboardWindow(calendar: Day[], anchor: string | null) {
  const index = anchor ? calendar.findIndex(day => day.date === anchor) : -1;
  const end = index < 0 ? calendar.length : index + 1;
  // Warm up even the longest moving average before the first visible point.
  const trendDays = calendar.slice(Math.max(0, end - 365 - (Math.max(...bodyTrendWindows) - 1)), end);
  return { days: trendDays.slice(-90), trendDays };
}

export function matchingMetrics(query: string) {
  const terms = query.trim().toLowerCase().split(/\s+/);
  return metricKeys.filter(key => {
    const meta = metrics[key];
    const aliases = key === 'oxygenPercent' ? 'spo2 blood oxygen' : key === 'respiratoryRate' ? 'respiration' :
      key === 'totalCalories' ? 'calories burned' : key === 'vo2Max' ? 'vo2 max' : key === 'activeZoneMinutes' ? 'azm' :
      key === 'workoutCount' ? 'workouts' : key === 'sleepIndex' ? 'sleep score' :
      key === 'loadRatio' ? 'training status' : key === 'weekSleepGap' ? 'sleep debt' :
      key === 'pulseWaveVelocity' ? 'pwv' : key === 'nerveResponseScore' ? 'nrs eda' : key === 'nerveHealthScore' ? 'nhs' :
      key === 'skinConductance' ? 'esc' : key === 'basalMetabolicRate' ? 'bmr' : '';
    const text = `${key} ${meta.label} ${meta.grant} ${meta.unit} ${aliases}`.toLowerCase();
    return terms.every(term => text.includes(term));
  });
}

export function goalProgress(amount: number | null | undefined, target: number) {
  return amount != null && Number.isFinite(amount) && target > 0 ? Math.round(amount * 100 / target) : null;
}

export function scoreBand(metric: Metric, value: number) {
  if (metric === 'readiness') return value < 30 ? 'Low' : value < 65 ? 'Moderate' : 'High';
  if (metric === 'sleepScore') return value < 60 ? 'Poor' : value < 80 ? 'Fair' : value < 90 ? 'Good' : 'Excellent';
  return null;
}

export const metricNotes: Partial<Record<Metric, string>> = {
  estimatedReadiness: 'Local 0–100 comparison, not Google Readiness. Equal weight for HRV, lower resting HR and recent main sleep versus your prior 28 days. Needs 7 baseline nights with heart data and 4 recent nights.',
  sleepIndex: 'Local 0–100 index: sleep efficiency multiplied by the fraction of your nightly sleep goal reached, capped at 100%. Not Google Sleep Score.',
  weekSleepGap: 'The shortfall against seven nights of your sleep goal, offset by longer nights. Requires all seven nights. Not Google’s adaptive sleep debt.',
  estimatedCardioLoad: 'Local TRIMP estimate from minute heart rate during workouts or movement. Not Google Cardio Load. Depends on wear time and recorded heart zones.',
  estimatedWorkoutLoad: 'The part of estimated cardio load during recorded workouts. Already included in the daily estimate.',
  weeklyCardio: 'Estimated load since Monday as a percentage of your optional weekly goal or four-week baseline. Missing days do not add load. This is not Google’s target.',
  weeklyLoadReference: 'Estimated weekly load based on the previous four calendar weeks, starting Monday. Needs 21 days with at least 12 hours of readings. Not a training prescription.',
  loadRatio: 'Last seven days of estimated load as a percentage of the preceding four-week baseline. Requires 7 days and 21 baseline days with at least 12 hours of readings. Not Google training status.',
  activeZoneMinutes: 'Google’s earned minutes already count vigorous and peak minutes twice. Actual time in zones is shown separately.',
  activeMinutes: 'Moderate and vigorous activity minutes, without zone weighting.',
  activeHours: 'Hours in your activity window with at least 250 steps. Missing hours are not assumed to be inactive.',
  workoutCount: 'The number of workouts recorded each day. For individual sessions, open Fitness or add Recent workouts in Customize.',
  totalCalories: 'Google’s daily energy estimate already includes active and resting energy.',
  activeCalories: 'Activity energy only. This is part of total energy burned.',
  skinTemperatureDelta: 'Nightly skin temperature minus Google’s baseline, not core body temperature.',
  sleepMinutes: 'Total time asleep across sessions ending on this date, including naps.',
  sleepEfficiency: 'Main sleep minutes divided by the sleep period. This local percentage is not Sleep Score.',
  sleepShortfall: 'Minutes short of your personal nightly target. Not Google’s adaptive sleep debt.',
  bmi: 'Weight in kilograms divided by height in meters squared. Set height in Customize if no recent height was synced.',
  leanMassKg: 'Withings fat-free mass, or weight minus fat from the same weigh-in. Otherwise calculated from Google Health daily weight and body fat.',
  bodyFatPercent: 'Withings fat ratio, or fat mass divided by weight from the same weigh-in. Falls back to Google Health.',
  musclePercent: 'Muscle mass divided by weight from the same Withings weigh-in. Not skeletal muscle index.',
  bodyWaterPercent: 'Water mass divided by weight from the same Withings weigh-in. Not fluid intake.',
  bonePercent: 'Bone mass divided by weight from the same Withings weigh-in.',
  nerveHealthScore: 'Individual Withings readings, not a confirmed monthly result.',
  nerveResponseScore: 'Individual Withings readings, not a confirmed monthly result.',
  skinConductance: 'Reported by Withings without a documented display unit. Not a nerve score.',
  visceralFatIndex: 'Withings index, not a mass or percentage.',
  glucoseMgDl: 'Average of available blood glucose readings for the day.',
  weightKg: 'Latest Withings weigh-in for each day, otherwise the Google Health daily average. Days without a measurement stay blank.',
  vo2Max: 'Google’s daily cardio fitness estimate, in milliliters of oxygen per kilogram per minute.',
  mindfulMinutes: 'Duration of reconciled mindfulness sessions, excluding pauses.',
};
