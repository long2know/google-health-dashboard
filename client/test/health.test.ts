import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  connectionState, datesEndingOn, reading, segments, seriesFor, syncLabel,
  type Dashboard, type Day, type HealthData,
} from '../src/health.ts';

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
