import { offsetDate } from './dashboard.ts';
import { datesEndingOn, metrics, type Day, type Grant, type Metric } from './health.ts';

const vitals = ['restingBpm', 'hrvMs', 'respiratoryRate', 'oxygenPercent', 'skinTemperatureDelta'] as const;
const body = ['weightKg', 'bmi', 'leanMassKg', 'bodyFatPercent', 'glucoseMgDl', 'temperatureCelsius',
  'fatMassKg', 'muscleMassKg', 'musclePercent', 'bodyWaterPercent'] as const;
const events = ['ecgCount', 'irregularRhythmCount'] as const;
const macros = [['carbsGrams', 4], ['proteinGrams', 4], ['fatGrams', 9]] as const;

function calendar(days: Day[], date: string) {
  const byDate = new Map(days.map(day => [day.date, day]));
  const current = byDate.get(date) ?? { date };
  const prior = datesEndingOn(offsetDate(date, -1), 30).map(d => byDate.get(d) ?? { date: d });
  return { current, prior, month: [...prior.slice(1), current] };
}

function finite(value?: number | null) {
  return value != null && Number.isFinite(value) ? value : null;
}

function readings(days: Day[], metric: Metric) {
  return days.flatMap(day => {
    const value = finite(day[metric]);
    return value == null ? [] : [{ date: day.date, value }];
  });
}

type Signal = typeof vitals[number] | 'sleepMinutes' | 'mainSleepMinutes';

function comparison(metric: Signal, current: Day, prior: Day[]) {
  const samples = readings(prior, metric);
  const count = samples.length;
  const average = count ? samples.reduce((sum, sample) => sum + sample.value, 0) / count : null;
  const value = finite(current[metric]);
  const change = value != null && average != null ? value - average : null;
  return { metric, value, average, count, change };
}

export function recoverySignals(days: Day[], date: string, grants: Grant[]) {
  const { current, prior } = calendar(days, date);
  // Never mix main sleep and totals including naps in one baseline.
  const mainSleep = current.mainSleepMinutes != null ||
    (current.sleepMinutes == null && prior.some(day => day.mainSleepMinutes != null));
  const signals: Signal[] = [mainSleep ? 'mainSleepMinutes' : 'sleepMinutes', 'restingBpm', 'hrvMs'];
  return signals.filter(key => grants.includes(metrics[key].grant)).map(key => comparison(key, current, prior));
}

function trend(metric: typeof body[number], month: Day[]) {
  const samples = readings(month, metric);
  const latest = samples.at(-1) ?? null;
  const first = samples.length > 1 ? samples[0] : null;
  return { metric, latest, since: first?.date ?? null, change: first && latest ? latest.value - first.value : null };
}

function summary(metric: typeof events[number] | 'mindfulMinutes', current: Day, month: Day[]) {
  const samples = readings(month, metric);
  return {
    metric, value: finite(current[metric]),
    total: samples.length ? samples.reduce((sum, sample) => sum + sample.value, 0) : null,
    days: samples.length ? samples.filter(sample => sample.value > 0).length : null,
  };
}

function nutrition(day: Day, foodTarget: number | null, activity: boolean) {
  const consumed = finite(day.foodCalories);
  const target = foodTarget != null && foodTarget > 0 ? finite(foodTarget) : null;
  const remaining = target != null && consumed != null ? target - consumed : null;
  const burned = activity ? finite(day.totalCalories) : null;
  const net = consumed != null && burned != null ? consumed - burned : null;
  const amounts = macros.map(([metric, factor]) => {
    const grams = finite(day[metric]);
    return { metric, grams, kcal: grams != null && grams >= 0 ? grams * factor : null };
  });
  const macroKcal = amounts.reduce((sum, { kcal }) => sum + (kcal ?? 0), 0);
  const complete = macroKcal > 0 && amounts.every(item => item.kcal != null);
  return {
    consumed, target, remaining, water: finite(day.waterMl), fiber: finite(day.fiberGrams),
    meals: Object.entries(day.mealCalories ?? {}),
    energy: activity ? { burned, net } : null,
    macros: amounts.map(({ metric, grams, kcal }) => ({
      metric, grams, percent: complete && kcal != null ? 100 * kcal / macroKcal : null,
    })),
  };
}

export function wellnessSummary(days: Day[], date: string, grants: Grant[], foodTarget: number | null) {
  const { current, prior, month } = calendar(days, date);
  const bodyKeys = body.filter(key => (grants.includes('metrics') && metrics[key].grant === 'metrics') ||
    month.some(day => day[key] != null && day.withingsDaily?.[key === 'bmi' ? 'weightKg' : key] != null));
  return {
    vitals: grants.includes('metrics') ? vitals.map(key => comparison(key, current, prior)) : null,
    body: bodyKeys.length ? bodyKeys.map(key => trend(key, month)) : null,
    food: grants.includes('nutrition') ? nutrition(current, foodTarget, grants.includes('activity')) : null,
    mindfulness: grants.includes('mindfulness') ? summary('mindfulMinutes', current, month) : null,
    records: events.filter(key => grants.includes(metrics[key].grant)).map(key => summary(key, current, month)),
  };
}
