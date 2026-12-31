import assert from 'node:assert/strict';
import { test } from 'node:test';
import { loadBand, withEstimates } from '../src/estimates.ts';
import { datesEndingOn, type Day, type Grant } from '../src/health.ts';

const grants: Grant[] = ['sleep', 'metrics', 'activity'];
const history = (): Day[] => datesEndingOn('2026-03-09', 90).map(date => ({
  date, hrvMs: 40, restingBpm: 60, mainSleepMinutes: 420, sleepEfficiency: 90,
  estimatedCardioLoad: 10, estimatedWorkoutLoad: 5, loadObservedMinutes: 1200,
}));

test('recovery compares with prior history, inverts resting HR and keeps manual scores independent', () => {
  const days = history();
  Object.assign(days[7]!, { hrvMs: 48, restingBpm: 55, readiness: 40, sleepScore: 91, cardioLoad: 123 });
  const rows = withEstimates(days, grants, 480);
  assert.equal(rows[6]!.estimatedReadiness, null);
  assert.equal(rows[7]!.estimatedReadiness, 83);
  assert.equal(rows[7]!.readiness, 40);
  assert.equal(rows[7]!.estimatedCardioLoad, 10);
  assert.equal(rows[7]!.cardioLoad, 123);
  assert.equal(rows[7]!.sleepIndex, 79);
  assert.equal(rows[7]!.sleepScore, 91);
  assert.equal(rows[7]!.weekSleepGap, 420);
  assert.equal(rows.at(-1)!.estimatedReadiness, 50);
  assert.equal(withEstimates(days.slice(0, 8), grants, 480).at(-1)!.estimatedReadiness, 83);
});

test('sparse readings, incomplete sleep, and unshared inputs are not treated as zeros', () => {
  const days = history();
  days.at(-2)!.mainSleepMinutes = null;
  days.at(-1)!.hrvMs = null;
  const row = withEstimates(days, grants, 480).at(-1)!;
  assert.equal(row.estimatedReadiness, null);
  assert.equal(row.weekSleepGap, null);
  const privateDay = withEstimates(history(), ['activity'], 480).at(-1)!;
  assert.equal(privateDay.estimatedReadiness, null);
  assert.equal(privateDay.sleepIndex, null);
  assert.equal(privateDay.estimatedCardioLoad, null);
  assert.equal(privateDay.weeklyLoadReference, null);
  assert.equal(privateDay.loadRatio, null);
});

test('weekly comparison excludes the current week and waits for sufficient wear coverage', () => {
  const days = history();
  days.at(-1)!.estimatedCardioLoad = 80;
  const latest = () => withEstimates(days, grants, 480).at(-1)!;
  assert.equal(latest().weeklyLoadReference, 70);
  assert.equal(latest().loadRatio, 200);
  days.at(-1)!.loadObservedMinutes = 719;
  assert.equal(latest().loadRatioDate, '2026-03-08');
  assert.equal(latest().loadRatio, 100);
  days.at(-2)!.estimatedCardioLoad = null;
  assert.equal(latest().loadRatio, null);
  for (const day of days.slice(-11, -2)) day.loadObservedMinutes = 0;
  assert.equal(latest().weeklyLoadReference, null);
  assert.deepEqual([0, 29.99, 30, 60, 90, 109, 110, 150, 400].map(loadBand), [0, 0, 1, 2, 3, 3, 4, 5, 5]);
});
