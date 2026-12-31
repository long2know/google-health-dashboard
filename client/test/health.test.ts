import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  connectionState, datesEndingOn, reading, segments, seriesFor, syncLabel, trendAxis,
  type Dashboard, type Day, type HealthData,
} from '../src/health.ts';
import { mileMeters } from '../src/workoutFormat.ts';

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

const dashboard: Dashboard = {
  ...data, signedIn: true, userName: 'Test', version: '1', configured: true,
  connected: false, reconnectRequired: false, lastSyncedAt: null, syncError: null,
};

test('pending grants keep the account manageable and sync retryable until reconnect is required', () => {
  const pending = connectionState({ ...dashboard, syncError: 'Link your account.', syncAction: 'link-account' });
  assert.ok(pending.linked && pending.canSync);
  assert.equal(pending.errorAction, 'link-account');
  assert.equal(connectionState({ ...dashboard, grants: [] }).linked, false);

  const expired = connectionState({ ...dashboard, reconnectRequired: true, syncError: 'Access expired.' });
  assert.ok(expired.linked && !expired.canSync);
  assert.equal(expired.errorAction, 'reconnect');
  assert.equal(expired.reconnectHint, null);
});

test('a reconnect action replaces the missing-grants notice without blocking a permitted retry', () => {
  const denied = connectionState({ ...dashboard, syncError: 'Steps access denied.', syncAction: 'reconnect' });
  assert.ok(denied.canSync);
  assert.equal(denied.errorAction, 'reconnect');
  assert.equal(denied.reconnectHint, null);
  assert.match(connectionState(dashboard).reconnectHint!, /Not shared: Sleep, Heart metrics/);
});

test('partial sync identifies the last full sync, including when none has succeeded', () => {
  const previous = { ...dashboard, lastSyncedAt: '2024-03-02T01:00:00Z' };
  assert.equal(syncLabel({ ...dashboard, partialSync: true }), 'Partial sync · No full sync yet');
  assert.match(syncLabel({ ...previous, partialSync: true }), /^Partial sync · Last full sync Mar 1,/);
  assert.match(syncLabel(previous), /^Last synced Mar 1,/);
  assert.equal(syncLabel({ ...dashboard, syncRunning: true, googleRunning: false, withingsRunning: true }), 'Syncing Withings…');
  assert.equal(syncLabel({ ...dashboard, syncRunning: true, googleRunning: false, endurainRunning: true }), 'Syncing Endurain…');
});

test('calendar windows include leap days and cross DST without skipping dates', () => {
  assert.deepEqual(datesEndingOn(data.today, 7), [
    '2024-02-25', '2024-02-26', '2024-02-27', '2024-02-28', '2024-02-29', '2024-03-01', '2024-03-02',
  ]);
  assert.equal(datesEndingOn('2024-03-15', 30)[0], '2024-02-15');
  assert.equal(datesEndingOn('2024-11-04', 90)[0], '2024-08-07');
});

test('365-day trends include leap day, ignore older history and keep zero distinct from gaps', () => {
  const result = seriesFor({
    ...data, historyDays: 730,
    days: [day('2023-03-03', 900), day('2023-03-04', 0), day('2024-02-29', 250), day('2024-03-02', 50)],
  }, 365, 'steps');
  assert.equal(result.dates[0], '2023-03-04');
  assert.equal(result.dates.at(-3), '2024-02-29');
  assert.deepEqual(result.values.slice(-3), [250, null, 50]);
  assert.equal(result.count, 3);
  assert.equal(result.average, 100);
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

test('imperial distance applies to daily, workout and running totals and elevation, not height', () => {
  for (const metric of ['distanceMeters', 'workoutDistanceMeters', 'runningDistanceMeters'] as const) {
    assert.equal(reading(metric, 5000), '5 km');
    assert.equal(reading(metric, 5000, true), '3.11 mi');
    assert.equal(reading(metric, 112, true), '0.07 mi');
  }
  assert.equal(reading('elevationMeters', 30.48), '30.48 m');
  assert.equal(reading('elevationMeters', 30.48, true), '100 ft');
  assert.equal(reading('heightCm', 173, true), '173 cm');
});

test('mass readings and axes use pounds without changing other units or missing values', () => {
  for (const key of ['weightKg', 'leanMassKg', 'boneMassKg', 'bodyWaterKg'] as const) {
    assert.equal(reading(key, 70, true), '154.32 lb');
    assert.equal(reading(key, 70), '70 kg');
    assert.equal(reading(key, null, true), 'No reading');
    assert.ok(trendAxis(key, [70, 70.2], true).ticks.every(label => label.endsWith(' lb')));
    assert.ok(trendAxis(key, [70, 70.2]).ticks.every(label => label.endsWith(' kg')));
  }
  assert.equal(reading('vo2Max', 46, true), '46 ml/kg/min');
  assert.equal(reading('waterMl', 500, true), '500 mL');
});

test('distance trends keep readings and bounds in meters while formatting the average, gaps and ticks', () => {
  const { values, average } = seriesFor({ ...data, days: [
    { date: '2024-02-29', runningDistanceMeters: 0 },
    { date: '2024-03-02', runningDistanceMeters: mileMeters },
  ] }, 7, 'runningDistanceMeters');
  assert.deepEqual(values.slice(-3), [0, null, mileMeters]);
  assert.equal(reading('runningDistanceMeters', values.at(-3), true), '0 mi');
  assert.equal(reading('runningDistanceMeters', values.at(-2), true), 'No reading');
  assert.equal(reading('runningDistanceMeters', average, true), '0.5 mi');

  const recorded = values.filter(value => value !== null);
  const miles = trendAxis('runningDistanceMeters', recorded, true);
  assert.deepEqual(miles.ticks, ['1 mi', '0.75 mi', '0.5 mi', '0.25 mi', '0 mi']);
  assert.equal(miles.max, mileMeters);
  assert.equal(trendAxis('runningDistanceMeters', recorded).ticks[0], '2 km');
  const feet = trendAxis('elevationMeters', [30.48], true);
  assert.deepEqual(feet.ticks, ['100 ft', '75 ft', '50 ft', '25 ft', '0 ft']);
  assert.equal(feet.max, 30.48);
});
