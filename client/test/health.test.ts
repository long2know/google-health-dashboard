import assert from 'node:assert/strict';
import { test } from 'node:test';
import { datesEndingOn, reading, segments, seriesFor, type Day, type HealthData } from '../src/health.ts';

const day = (date: string, steps: number | null): Day => ({
  date, steps, distanceMeters: null, activeZoneMinutes: null,
  sleepMinutes: 450, restingBpm: null, hrvMs: null,
});

const data: HealthData = {
  timeZone: 'America/Los_Angeles',
  today: '2024-03-02',
  grants: ['activity'],
  days: [day('2024-03-01', 0), day('2024-03-02', null), day('2024-02-27', 4321), day('2024-02-12', 10000)],
};

test('calendar windows include leap days and cross DST without skipping dates', () => {
  assert.deepEqual(datesEndingOn(data.today, 7), [
    '2024-02-25', '2024-02-26', '2024-02-27', '2024-02-28', '2024-02-29', '2024-03-01', '2024-03-02',
  ]);
  assert.equal(datesEndingOn('2024-03-15', 30)[0], '2024-02-15');
  assert.equal(datesEndingOn('2024-11-04', 90)[0], '2024-08-07');
});

test('absent days and null readings are gaps, but zero counts towards the average', () => {
  const result = seriesFor(data, 7, 'steps');
  assert.deepEqual(result.values, [null, null, 4321, null, null, 0, null]);
  assert.equal(result.count, 2);
  assert.equal(result.average, 2160.5);
  assert.deepEqual(segments(result.values), [[{ index: 2, value: 4321 }], [{ index: 5, value: 0 }]]);
});

test('unshared categories never expose readings, even if a stale day has data', () => {
  const result = seriesFor(data, 30, 'sleepMinutes');
  assert.ok(result.values.every(value => value === null));
  assert.equal(result.average, null);
  assert.equal(seriesFor({ ...data, grants: ['sleep'] }, 30, 'sleepMinutes').average, 450);
});

test('rounded sleep averages carry into hours and short distances retain meters', () => {
  assert.equal(reading('sleepMinutes', 479.9), '8h 0m');
  assert.equal(reading('distanceMeters', 112), '112 m');
  assert.equal(reading('distanceMeters', 2149), '2.15 km');
});
