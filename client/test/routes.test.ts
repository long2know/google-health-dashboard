import assert from 'node:assert/strict';
import { test } from 'node:test';
import { nextRoute, parseRoute, routeCorrections, routePath, type DashboardRoute } from '../src/routes.ts';
import type { HealthData } from '../src/health.ts';

const mount = '/health-dashboard';
const url = (path: string) => new URL(path, 'https://dashboard.example.test');

test('section links are real paths at the site root or a nested mount and retain the chosen day', () => {
  for (const base of ['', mount, '/apps/health']) {
    const initial = parseRoute(url(`${base}/`), base);
    assert.equal(initial.section, 'today');
    const metric = nextRoute(initial, { date: '2024-02-29', metric: 'steps', range: 30, panel: 'customize' });
    for (const section of ['today', 'fitness', 'sleep', 'health'] as const) {
      const href = routePath(nextRoute(metric, { section }), base);
      assert.equal(href, `${base}/${section}?date=2024-02-29`);
      assert.equal(parseRoute(url(`${base}/${section}/`), base).section, section);
    }
  }
});

test('workout detail deep links preserve the filtered results and day page behind the dialog', () => {
  const results: DashboardRoute = {
    section: 'fitness', date: '2026-11-15',
    workouts: { all: true, month: '2026-07', day: '2026-07-06', dayPage: 2, activity: 'RUNNING', period: '2026', source: 'both', page: 4 },
  };
  const id = 'endurain:efcda807-232e-499b-80df-5c63898718dd';
  const detail = routePath(nextRoute(results, { workout: id }), mount);
  assert.ok(detail.startsWith(`${mount}/fitness/workouts?`));
  const restored = parseRoute(url(detail), mount);
  assert.equal(restored.workout, id);
  assert.deepEqual(restored.workouts, results.workouts);
  assert.equal(routePath(nextRoute(restored, { workout: undefined }), mount), routePath(results, mount));
  assert.equal(nextRoute(restored, { panel: 'reconnect' }).workout, undefined);
  assert.deepEqual(nextRoute(results, { date: '2026-10-01' }).workouts, { all: true });
});

test('Strava detail URLs round trip the provider filter and original ID at a nested mount', () => {
  for (const [source, workout] of [['strava', 'strava:2026443605080188808'], ['google-strava', '42']] as const) {
    const results: DashboardRoute = { section: 'fitness', workouts: { all: true, source, page: 2 } };
    const href = routePath(nextRoute(results, { workout }), mount);
    const restored = parseRoute(url(href), mount);
    assert.equal(restored.workout, workout);
    assert.equal(restored.workouts?.source, source);
    assert.equal(routePath(nextRoute(restored, { workout: undefined }), mount), routePath(results, mount));
  }
  assert.equal(parseRoute(url('/fitness?workout=strava%3Aunknown'), '').workout, undefined);
});

test('metric, source, range, search and panels round trip without leaking unrelated parameters', () => {
  const metric: DashboardRoute = { section: 'health', metric: 'weightKg', range: 90, source: 'withings',
    date: '2026-07-01', scan: '2026-06-28T13:01:45+02:00' };
  for (const route of [
    metric, nextRoute(metric, { library: true, query: 'weight & BMI' }),
    nextRoute(metric, { panel: 'history', imports: true, issues: true }),
    nextRoute(metric, { panel: 'profile' }), nextRoute(metric, { panel: 'customize' }),
    nextRoute(metric, { section: 'today', panel: 'log', preview: true, ring: 'steps', highlights: 'load' }),
  ]) {
    const href = routePath(route, mount);
    assert.equal(routePath(parseRoute(url(`${href}&connection=connected&code=unused`), mount), mount), href);
  }
  assert.equal(nextRoute(nextRoute(metric, { library: true, query: 'steps' }), { library: false }).query, undefined);
});

test('bad links cannot select impossible dates, unsupported controls or inherited metric names', () => {
  const invalid = parseRoute(url(`${mount}/sleep?date=2023-02-29&metric=__proto__&range=123&panel=log&workout=../bad&board=lastWeek`), mount);
  assert.equal(routePath(invalid, mount), `${mount}/sleep`);
  const bad = parseRoute(url(`${mount}/fitness/workouts?day=bad&page=-1&month=2025-00&period=2026-13&workoutSource=other`), mount);
  assert.equal(routePath(bad, mount), `${mount}/fitness/workouts`);
  assert.equal(parseRoute(url(`${mount}-other/fitness`), mount).section, 'today');
  assert.equal(parseRoute(url('/health?metric=constructor'), '').metric, undefined);
});

test('stale selections are removed only after loading the account behind a deep link', () => {
  const data: HealthData = { today: '2026-12-31', historyDays: 90, timeZone: 'UTC', days: [], grants: ['metrics'] };
  const route = parseRoute(url('/health?date=2020-02-01&metric=weightKg&source=withings&range=365'), '');
  const corrected = nextRoute(route, routeCorrections(route, data)!);
  assert.equal(routePath(corrected, ''), '/health?metric=weightKg');
  assert.equal(routeCorrections(corrected, data), undefined);
  const unsupported = parseRoute(url('/fitness/workouts?date=2026-12-16&metric=steps&page=3'), '');
  assert.equal(routePath(nextRoute(unsupported, routeCorrections(unsupported, data)!), ''), '/fitness?date=2026-12-16');
});
