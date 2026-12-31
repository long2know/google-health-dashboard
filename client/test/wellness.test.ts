import assert from 'node:assert/strict';
import { test } from 'node:test';
import { recoverySignals, wellnessSummary } from '../src/wellness.ts';

const date = '2024-03-15';

test('each baseline uses recorded days in the preceding 30 calendar days, including leap day but not the selection', () => {
  const days = [
    { date, restingBpm: 64, hrvMs: 40, skinTemperatureDelta: -.25 },
    { date: '2024-03-16', restingBpm: 90 },
    { date: '2024-02-13', restingBpm: 80 },
    { date: '2024-02-14', restingBpm: 50, skinTemperatureDelta: 0 },
    { date: '2024-02-29', restingBpm: 70, skinTemperatureDelta: .5 },
    { date: '2024-03-14', restingBpm: null, oxygenPercent: 98 },
  ];
  const { vitals } = wellnessSummary(days, date, ['metrics'], null);
  assert.deepEqual(vitals?.find(v => v.metric === 'restingBpm'),
    { metric: 'restingBpm', value: 64, count: 2, average: 60, change: 4 });
  assert.deepEqual(vitals?.find(v => v.metric === 'skinTemperatureDelta'),
    { metric: 'skinTemperatureDelta', value: -.25, count: 2, average: .25, change: -.5 });
  assert.deepEqual(vitals?.find(v => v.metric === 'oxygenPercent'),
    { metric: 'oxygenPercent', value: null, count: 1, average: 98, change: null });
  assert.deepEqual(vitals?.find(v => v.metric === 'hrvMs'),
    { metric: 'hrvMs', value: 40, count: 0, average: null, change: null });
});

test('recovery compares the same sleep measure and omits unshared signals even with cached readings', () => {
  const days = [
    { date, mainSleepMinutes: 380, sleepMinutes: 410, hrvMs: 46 },
    { date: '2024-03-14', mainSleepMinutes: 410, sleepMinutes: 480, hrvMs: 51 },
    { date: '2024-03-13', sleepMinutes: 420 },
  ];
  assert.deepEqual(recoverySignals(days, date, ['sleep']),
    [{ metric: 'mainSleepMinutes', value: 380, average: 410, count: 1, change: -30 }]);
  assert.deepEqual(recoverySignals([{ date: '2024-03-13', sleepMinutes: 420 }], date, ['sleep']),
    [{ metric: 'sleepMinutes', value: null, average: 420, count: 1, change: null }]);
  const heart = recoverySignals(days, date, ['metrics']);
  assert.deepEqual(heart.map(signal => signal.metric), ['restingBpm', 'hrvMs']);
  assert.equal(heart.find(signal => signal.metric === 'hrvMs')?.change, -5);
  assert.deepEqual(recoverySignals(days, date, []), []);
});

test('body trends use the first and latest measurements in the trailing 30 days, not empty endpoints', () => {
  const { body } = wellnessSummary([
    { date: '2024-03-16', weightKg: 85 },
    { date: '2024-03-11', weightKg: 72, leanMassKg: 52 },
    { date: '2024-02-14', weightKg: 78 },
    { date: '2024-02-15', weightKg: 74 },
  ], date, ['metrics'], null);
  assert.deepEqual(body?.find(row => row.metric === 'weightKg'),
    { metric: 'weightKg', latest: { date: '2024-03-11', value: 72 }, since: '2024-02-15', change: -2 });
  assert.equal(body?.find(row => row.metric === 'leanMassKg')?.change, null);
  assert.equal(body?.find(row => row.metric === 'bmi')?.latest, null);
});

test('a food target is separate from energy burned and macro shares use 4/4/9, not logged calories or fiber', () => {
  const day = { date, foodCalories: 1400, totalCalories: 1800, activeCalories: 400,
    carbsGrams: 90, proteinGrams: 45, fatGrams: 40, fiberGrams: 18, waterMl: 0 };
  const { food } = wellnessSummary([day], date, ['nutrition', 'activity'], 1600);
  assert.equal(food?.remaining, 200);
  assert.deepEqual(food?.energy, { burned: 1800, net: -400 });
  assert.deepEqual(food?.macros.map(m => m.percent), [40, 20, 40]);
  assert.equal(food?.water, 0);
  const nutritionOnly = wellnessSummary([day], date, ['nutrition'], 1300);
  assert.equal(nutritionOnly.food?.remaining, -100);
  assert.equal(nutritionOnly.food?.energy, null);
});

test('incomplete logs do not imply calories consumed, a default food target or a macro split', () => {
  const { food } = wellnessSummary([{ date, waterMl: 500, carbsGrams: 90, proteinGrams: 45 }], date, ['nutrition'], 1800);
  assert.equal(food?.remaining, null);
  assert.ok(food?.macros.every(m => m.percent === null));
  const zero = wellnessSummary([{ date, foodCalories: 0, carbsGrams: 0, fatGrams: 0, proteinGrams: 0 }], date, ['nutrition'], null);
  assert.equal(zero.food?.remaining, null);
  assert.ok(zero.food?.macros.every(m => m.percent === null));
});

test('mindful days count each positive date once, while heart records sum events and keep missing counts blank', () => {
  const prior = { date: '2024-02-29', mindfulMinutes: 12.5, ecgCount: 3 };
  const days = [
    prior, prior, { date, mindfulMinutes: 0, ecgCount: 1 },
    { date: '2024-02-14', mindfulMinutes: 15, irregularRhythmCount: 1 },
    { date: '2024-03-16', mindfulMinutes: 10, ecgCount: 2 },
  ];
  const { mindfulness, records } = wellnessSummary(days, date, ['mindfulness', 'ecg', 'rhythm'], null);
  assert.equal(mindfulness?.total, 12.5);
  assert.equal(mindfulness?.days, 1);
  assert.deepEqual(records.map(record => [record.value, record.total]), [[1, 4], [null, null]]);
});

test('unshared health categories never return stale daily or aggregate values', () => {
  const day = { date, restingBpm: 60, bmi: 23, foodCalories: 200, mindfulMinutes: 10, ecgCount: 2, irregularRhythmCount: 1 };
  const data = wellnessSummary([day], date, ['rhythm'], 1500);
  assert.equal(data.vitals, null);
  assert.equal(data.body, null);
  assert.equal(data.food, null);
  assert.equal(data.mindfulness, null);
  assert.deepEqual(data.records.map(record => record.metric), ['irregularRhythmCount']);
});
