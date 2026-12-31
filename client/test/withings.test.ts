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
  const { weight, boneMass, bodyWater, pressure } = withingsReadings([
    { date, waterMl: 2400, weightKg: 75, boneMassKg: 4, bodyWaterKg: 50, withings: [
      group(at, { weightKg: 70, boneMassKg: 2.85, bodyWaterKg: 39.12 }),
      group(at, { weightKg: null, boneMassKg: 0, bodyWaterKg: null }),
    ] },
  ], date);
  assert.deepEqual(weight.selected.map(row => row.value), ['70 kg']);
  assert.deepEqual(boneMass.selected.map(row => row.value), ['2.85 kg', '0 kg']);
  assert.deepEqual(bodyWater.selected.map(row => row.value), ['39.12 kg']);
  assert.deepEqual(pressure.selected, []);
});

test('imperial readings convert each weigh-in and historical scale measures but not blood pressure', () => {
  const { weight, boneMass, bodyWater, pressure } = withingsReadings([
    { date, withings: [
      group('2024-03-15T08:30:00Z', { weightKg: 70, boneMassKg: 2.85 }),
      group('2024-03-15T09:00:00Z', { systolic: 120, diastolic: 80 }),
      group('2024-03-15T18:00:00Z', { weightKg: 68.5 }),
    ] },
    { date: '2024-03-14', withings: [group('2024-03-14T07:00:00Z', { weightKg: 71.4, bodyWaterKg: 39.12 })] },
  ], date, true);
  assert.deepEqual(weight.selected.map(row => row.value), ['151.02 lb', '154.32 lb']);
  assert.deepEqual(weight.history.map(row => row.value), ['157.41 lb']);
  assert.equal(boneMass.selected[0]?.value, '6.28 lb');
  assert.equal(bodyWater.history[0]?.value, '86.24 lb');
  assert.equal(pressure.selected[0]?.value, '120/80 mmHg');
});

test('reported ratios win and segment values never replace whole-body mass or pair with another reading', () => {
  const at = `${date}T08:30:00Z`;
  const { details, segments } = withingsReadings([{ date, withings: [
    group(at, { weightKg: 80, details: {
      values: { bodyFatPercent: 24.9, fatMassKg: 20, muscleMassKg: 52, basalMetabolicRate: 1655 },
      segments: [{ position: 3, metric: 'muscleMassKg', kg: 3.5 }, { position: 2, metric: 'muscleMassKg', kg: 4 },
        { position: 26, metric: 'fatMassKg', kg: 1 }, { position: null, metric: 'fatMassKg', kg: 1 }],
      model: 'Body Scan', attribution: 0,
    } }),
    group(at, { bodyWaterKg: 40, details: { values: { muscleMassKg: 51 }, segments: [], model: null, attribution: 2 } }),
  ] }], date, true);
  const selected = (key: string) => details.find(row => row.key === key)?.series.selected;
  assert.deepEqual(selected('bodyFatPercent'), [{ at, date, value: '24.9%', source: 'Body Scan' }]);
  assert.deepEqual(selected('musclePercent'), [{ at, date, value: '65%', source: 'Body Scan', calculated: true }]);
  assert.equal(selected('bodyWaterPercent'), undefined);
  assert.equal(selected('basalMetabolicRate')?.[0]?.value, '1,655 kcal/day');
  assert.deepEqual(selected('muscleMassKg')?.map(item => item.value), ['114.64 lb', '112.44 lb']);
  assert.equal(selected('muscleMassKg')?.[1]?.source, 'Entered in Withings');
  assert.deepEqual(segments[0]?.readings.map(row => [row.region, row.value]), [
    ['Left arm', '7.72 lb'], ['Right arm', '8.82 lb'], ['Position 26', '2.2 lb'], ['Unspecified', '2.2 lb'],
  ]);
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
