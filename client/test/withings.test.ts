import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { WithingsReading } from '../src/health.ts';
import { withingsReadings } from '../src/withings.ts';

const date = '2024-03-15';
const group = (at: string, values: Partial<WithingsReading>): WithingsReading => ({
  at, systolic: null, diastolic: null, boneMassKg: null, bodyWaterKg: null, ...values,
});

test('selected pressure retains each measured pair, newest first, without mixing separate readings or overrides', () => {
  const morning = '2024-03-15T08:30:00-07:00';
  const evening = '2024-03-15T20:30:00-07:00';
  const { pressure } = withingsReadings([{ date, systolic: 150, diastolic: 90, withings: [
    group(morning, { systolic: 123, diastolic: 79 }),
    group(evening, { systolic: 118, diastolic: 75 }),
    group(morning, { systolic: 125 }), group(morning, { diastolic: 78 }),
  ] }], date);
  assert.deepEqual(pressure.selected, [
    { date, at: evening, value: '118/75 mmHg' },
    { date, at: morning, value: '123/79 mmHg' },
  ]);
  assert.deepEqual(pressure.history, []);
});

test('mass readings keep kilograms and recorded zero distinct from missing values and hydration logs', () => {
  const at = '2024-03-15T09:00:00Z';
  const { boneMass, bodyWater, pressure } = withingsReadings([
    { date, waterMl: 2400, boneMassKg: 4, bodyWaterKg: 50, withings: [
      group(at, { boneMassKg: 2.85, bodyWaterKg: 39.12 }),
      group(at, { boneMassKg: 0, bodyWaterKg: null }),
    ] },
  ], date);
  assert.deepEqual(boneMass.selected.map(row => row.value), ['2.85 kg', '0 kg']);
  assert.deepEqual(bodyWater.selected.map(row => row.value), ['39.12 kg']);
  assert.deepEqual(pressure.selected, []);
});

test('history uses the previous 30 dashboard dates, not future days, missing groups or the UTC timestamp date', () => {
  const earlier = '2024-02-14';
  const later = '2024-02-29';
  const { pressure, bodyWater, boneMass } = withingsReadings([
    { date: earlier, withings: [group('2024-02-14T13:00:00Z', { boneMassKg: 3, bodyWaterKg: 40 })] },
    { date: '2024-02-13', withings: [group('2024-02-14T00:01:00Z', { boneMassKg: 4 })] },
    { date: '2024-03-16', withings: [group('2024-03-16T08:00:00Z', { bodyWaterKg: 42 })] },
    { date: later, withings: [group('2024-03-01T01:00:00Z', { systolic: 120, diastolic: 80, bodyWaterKg: 41 })] },
    { date: '2024-03-12', withings: null }, { date, bodyWaterKg: 45 },
  ], date);
  assert.deepEqual(bodyWater.history.map(row => [row.date, row.value]), [[later, '41 kg'], [earlier, '40 kg']]);
  assert.deepEqual(bodyWater.selected, []);
  assert.deepEqual(pressure.history.map(row => row.value), ['120/80 mmHg']);
  assert.deepEqual(boneMass.history.map(row => row.value), ['3 kg']);
});
