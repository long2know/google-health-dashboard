import type { Day, Grant } from './health.ts';

const mean = (samples: number[]) => samples.reduce((total, n) => total + n, 0) / samples.length;

function valid(n: number | null | undefined): n is number {
  return n != null && Number.isFinite(n) && n > 0;
}

function mainSleep(row: Day) {
  return !row.sleepSession?.nap && !row.sleepSession?.processing && valid(row.mainSleepMinutes)
    ? row.mainSleepMinutes : null;
}

function nights(rows: Day[]) {
  return rows.flatMap(row => mainSleep(row) ?? []);
}

// Use midranks so a stable baseline always evaluates to 50, even for rounded measurements.
function percentile(sample: number[], value: number) {
  return 100 * sample.reduce((rank, n) => rank + (n === value ? .5 : n < value ? 1 : 0), 0) / sample.length;
}

function readiness(today: Day, recent: number[], past: Day[]) {
  if (!valid(today.hrvMs) || !valid(today.restingBpm) || recent.length < 4) return null;
  const baseline = past.filter(day => valid(day.hrvMs) && valid(day.restingBpm) && mainSleep(day) != null);
  if (baseline.length < 7) return null;
  return Math.round(mean([
    percentile(baseline.map(day => day.hrvMs!), today.hrvMs),
    100 - percentile(baseline.map(day => day.restingBpm!), today.restingBpm),
    percentile(nights(baseline), mean(recent)),
  ]));
}

function loadReference(days: Day[], end: number) {
  if (end < 28) return null;
  const loads = days.slice(end - 28, end).flatMap(day =>
    (day.loadObservedMinutes ?? 0) >= 720 && day.estimatedCardioLoad != null ? [day.estimatedCardioLoad] : []);
  return loads.length >= 21 ? mean(loads) * 7 : null;
}

// These are the app's display boundaries, not its private workload-ratio algorithm.
export const loadBands = [0, 30, 60, 90, 110, 150];

export function loadBand(percent: number) {
  return loadBands.reduce((band, start, i) => percent >= start ? i : band, 0);
}

// Input is the dashboard's contiguous ascending calendar. No future or manually entered readings participate.
export function withEstimates(days: Day[], grants: Grant[], sleepTarget: number, cardioTarget?: number | null): Day[] {
  const sleep = grants.includes('sleep');
  const heart = grants.includes('metrics');
  const load = heart && grants.includes('activity');
  return days.map((day, i) => {
    const week = days.slice(Math.max(0, i - 6), i + 1);
    const recent = nights(week);
    const main = sleep && mainSleep(day);
    const efficiency = day.sleepEfficiency;
    const weekday = (new Date(`${day.date}T00:00:00Z`).getUTCDay() + 6) % 7;
    const reference = load ? loadReference(days, i - weekday) : null;
    const weekGoal = load ? cardioTarget ?? (reference != null && reference >= 1 ? Math.floor(reference) : null) : null;
    const totals = load ? days.slice(Math.max(0, i - weekday), i + 1).flatMap(d => d.estimatedCardioLoad ?? []) : [];
    const weekLoad = totals.length ? Math.floor(totals.reduce((sum, n) => sum + n, 0)) : null;
    // Before today's first full 12 hours of wear, use the last completed week of readings.
    const last = i === days.length - 1 && (day.loadObservedMinutes ?? 0) < 720 ? i - 1 : i;
    const preceding = load ? loadReference(days, last - 6) : null;
    const observed = days.slice(Math.max(0, last - 6), last + 1).flatMap(d =>
      (d.loadObservedMinutes ?? 0) >= 720 && d.estimatedCardioLoad != null
      ? [d.estimatedCardioLoad] : []);
    return {
      ...day,
      estimatedReadiness: main && heart ? readiness(day, recent, days.slice(Math.max(0, i - 28), i)) : null,
      sleepIndex: main && valid(efficiency) ? Math.round(Math.min(1, main / sleepTarget) * Math.min(100, efficiency)) : null,
      weekSleepGap: sleep && recent.length === 7 ? Math.max(0, 7 * (sleepTarget - mean(recent))) : null,
      estimatedCardioLoad: load ? day.estimatedCardioLoad : null,
      estimatedWorkoutLoad: load ? day.estimatedWorkoutLoad : null,
      weeklyLoadReference: reference,
      weekGoal, weekLoad,
      weeklyCardio: weekGoal && weekLoad != null && day.estimatedCardioLoad != null ? Math.round(100 * weekLoad / weekGoal) : null,
      loadRatio: preceding && observed.length === 7 ? 100 * mean(observed) * 7 / preceding : null,
      loadRatioDate: preceding && observed.length === 7 ? days[last]!.date : null,
    };
  });
}
