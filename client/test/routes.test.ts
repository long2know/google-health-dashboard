import assert from 'node:assert/strict';
import { test } from 'node:test';
import { connectionPath, nextRoute, parseRoute, routeCorrections, routePath, routeTitle, type DashboardRoute } from '../src/routes.ts';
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

test('Profile is a standalone page at every mount and upgrades legacy links without dashboard filters', () => {
  for (const base of ['', mount, '/apps/health']) {
    const path = `${base}/profile`;
    const filtered = `${base}/fitness/workouts?date=2026-11-15&metric=steps&range=30&metrics=1&q=steps&page=2&workout=42`;
    const dashboard = parseRoute(url(filtered), base);
    const profile = nextRoute(dashboard, { profile: true });
    assert.equal(routePath(profile, base), path);
    assert.equal(routePath({ ...dashboard, profile: true }, base), path);
    assert.equal(routeTitle(profile), 'Profile · Health Dashboard');
    for (const href of [path, `${path}/?preview=1&board=week&ring=steps&workout=42`,
      `${base}/?panel=profile`, `${filtered}&panel=profile`]) {
      const restored = parseRoute(url(href), base);
      assert.deepEqual(restored, { section: 'today', profile: true });
      assert.deepEqual(restored, profile);
    }
    assert.equal(routePath(dashboard, base), filtered);
    for (const section of ['today', 'fitness', 'sleep', 'health'] as const) {
      assert.equal(routePath(nextRoute(profile, { section }), base), `${base}/${section}`);
    }
  }
  assert.equal(parseRoute(url(`${mount}-other/?panel=profile`), mount).profile, undefined);
});

test('profile dialogs survive reload and close to Profile, keeping history filters only on history', () => {
  const path = `${mount}/profile`;
  const profile = parseRoute(url(path), mount);
  for (const panel of ['history', 'reconnect', 'setup', 'privacy', 'disconnect'] as const) {
    const dialog = nextRoute(profile, { panel });
    const href = routePath(dialog, mount);
    assert.equal(href, `${path}?panel=${panel}`);
    const restored = parseRoute(url(href), mount);
    assert.deepEqual(restored, dialog);
    assert.deepEqual(nextRoute(restored, { panel: undefined }), profile);
  }
  const history = nextRoute(profile, { panel: 'history' });
  const details = nextRoute(history, { imports: true, issues: true });
  assert.equal(routeTitle(details), 'History · Profile · Health Dashboard');
  assert.equal(routePath(details, mount), `${path}?panel=history&imports=1&issues=1`);
  assert.deepEqual(parseRoute(url(routePath(details, mount)), mount), details);
  assert.equal(routePath(nextRoute(details, { panel: 'privacy' }), mount), `${path}?panel=privacy`);
  assert.equal(routePath(nextRoute(details, { section: 'today' }), mount), `${mount}/today`);
  assert.deepEqual(nextRoute(details, { profile: true }), profile);
  for (const panel of ['log', 'board-create', 'customize'] as const) {
    assert.deepEqual(parseRoute(url(`${path}?panel=${panel}&issues=1&imports=1`), mount), profile);
    assert.deepEqual(nextRoute(profile, { panel }), profile);
  }
});

test('connection returns restore Profile and only recognized same-mount dashboard state', () => {
  const { origin } = url('/');
  const profile = `${mount}/profile`;
  const legacy = `${mount}/health?panel=profile&metric=weightKg&code=unused`;
  assert.equal(connectionPath('connected', profile, origin, mount), profile);
  assert.equal(connectionPath('signed-in', legacy, origin, mount), profile);
  assert.equal(connectionPath('withings-failed', legacy, origin, mount), profile);
  assert.equal(connectionPath('withings-connected', null, origin, mount), profile);
  const trend = `${mount}/sleep?metric=mainSleepMinutes`;
  assert.equal(connectionPath('withings-connected', trend, origin, mount), profile);
  assert.equal(connectionPath('connected', `${trend}&code=unused`, origin, mount), trend);
  assert.equal(connectionPath('connected', `https://other.example.test${profile}`, origin, mount), undefined);
  assert.equal(connectionPath('connected', `${mount}-other/profile`, origin, mount), undefined);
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
    nextRoute(metric, { panel: 'customize' }),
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
