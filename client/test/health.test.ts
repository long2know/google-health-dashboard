import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  connectionState, datesEndingOn, historyPercent, importStatus, reading, segments, seriesFor, syncLabel, syncLookbackInput, trendAxis, weeklyRate,
  type Dashboard, type Day, type HealthData,
} from '../src/health.ts';
import { mileMeters } from '../src/workoutFormat.ts';
import { initialLayout } from '../src/dashboard.ts';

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
  syncLookbackDays: null, defaultSyncLookbackDays: 7,
  primaryProvider: 'google', primaryProviders: [], workoutProvider: 'none', hasSavedEndurain: false, providerRevision: null,
};

test('regular syncs include today in addition to the lookback and honor account overrides including zero', () => {
  assert.equal(syncLookbackInput(dashboard).range, 'today and the previous 7 calendar days');
  assert.equal(syncLookbackInput({ ...dashboard, defaultSyncLookbackDays: 1 }).range, 'today and yesterday');
  assert.equal(syncLookbackInput({ ...dashboard, syncLookbackDays: 0 }).range, 'today only');
  assert.equal(syncLookbackInput({ ...dashboard, syncLookbackDays: 14 }, '0').days, 0);
  assert.equal(syncLookbackInput(dashboard, '30').days, 30);
});

test('blank, fractional and out-of-range lookbacks cannot be saved as today or a reset', () => {
  for (const value of ['', ' ', 'abc', '-1', '3.5', '31']) {
    assert.equal(syncLookbackInput(dashboard, value).days, undefined);
  }
});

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

test('small history increments are visible without rounding an outstanding check up to 100%', () => {
  const progress = { checked: 5236, total: 24820, workoutDays: 730, completeStreams: 2, streams: 34 };
  assert.equal(historyPercent(progress), 21.1);
  assert.equal(historyPercent({ ...progress, checked: 24819 }), 99.9);
  assert.equal(historyPercent({ ...progress, checked: 24820 }), 100);
});

test('completed passes and completed history have distinct statuses even when all workouts are checked', () => {
  const historyProgress = { checked: 7970, total: 62050, workoutDays: 1825, completeStreams: 2, streams: 34 };
  const synced = { ...dashboard, lastSyncedAt: '2024-03-02T01:00:00Z', historyProgress };
  assert.equal(syncLabel(synced), 'History paused · 12.8%');
  assert.match(syncLabel({ ...synced, syncError: 'Retry' }), /needs attention/);
  assert.match(syncLabel({ ...synced, historyProgress: { ...historyProgress, checked: 62050, completeStreams: 34 } }), /History complete/);
  assert.equal(importStatus(true, true, 62050, 62050), 'Running');
  assert.equal(importStatus(false, true, 62050, 62050), 'Needs attention');
  assert.equal(importStatus(false, false, 0, 0), 'Not started');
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

test('body trend uses measured calendar days, never future samples or zeros for gaps, and keeps the raw range', () => {
  const body: HealthData = { ...data, grants: ['metrics'], days: [
    { date: '2024-02-19', weightKg: 120 }, { date: '2024-02-20', weightKg: 70 },
    { date: '2024-02-26', weightKg: 74 }, { date: '2024-02-29', weightKg: 72 },
    { date: '2024-03-01', weightKg: 73 }, { date: '2024-03-03', weightKg: 99 },
  ] };
  const week = seriesFor(body, 7, 'weightKg');
  assert.deepEqual(week.values, [null, 74, null, null, 72, 73, null]);
  assert.equal(week.count, 3);
  assert.equal(week.average, 73);
  assert.deepEqual(week.trend?.values, [null, 72, null, null, 73, 73, null]);
  assert.deepEqual(seriesFor(body, 30, 'weightKg').trend?.values.slice(-7), week.trend?.values);
  assert.equal(week.trend?.weeklyChange, null);
  assert.equal(seriesFor({ ...body, grants: [] }, 7, 'weightKg').trend?.lines.length, 0);
  assert.equal(seriesFor({ ...body, layout: { ...initialLayout(body.grants), bodyTrendDays: 0 } }, 7, 'weightKg').trend, null);
  assert.equal(seriesFor(body, 7, 'restingBpm').trend, null);
  assert.equal(seriesFor(data, 7, 'steps').trend, null);
});

test('the rate uses elapsed days on the latest continuous trend, and units only affect display', () => {
  const dates = datesEndingOn(data.today, 30);
  const body: HealthData = { ...data, layout: { ...initialLayout(data.grants), bodyTrendDays: 14 },
    days: [0, 2, 3, 20, 22, 24, 29].map(i => ({ date: dates[i]!, boneMassKg: 4 - i / 100 })),
  };
  const trend = seriesFor(body, 30, 'boneMassKg').trend!;
  assert.deepEqual(trend.lines.map(line => line.map(point => point.index)), [[2, 3], [22, 24, 29]]);
  assert.equal(trend.elapsed, 7);
  assert.equal(weeklyRate('boneMassKg', trend.weeklyChange!, false), '-0.03 kg/week');
  assert.equal(weeklyRate('boneMassKg', 0.45359237, true), '+1 lb/week');
  assert.equal(weeklyRate('bodyFatPercent', -0.15, true), '-0.15 pts/week');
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
