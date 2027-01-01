import assert from 'node:assert/strict';
import { test } from 'node:test';
import { consumeConnection, createApi, initialDashboard } from '../src/api.ts';

test('all endpoints respect the mount; only dashboard posts use the dashboard header', async () => {
  const calls: [string, RequestInit | undefined][] = [];
  const api = createApi('/health-dashboard/', async (url, options) => {
    calls.push([String(url), options]);
    return String(url).endsWith('/logout')
      ? new Response(null, { status: 204 })
      : Response.json({ signedIn: false, syncError: 'Remove access in Google.' });
  });
  assert.equal(api.connectAction, '/health-dashboard/api/google/connect');
  assert.equal(api.callbackPath, '/health-dashboard/oauth/google/callback');
  await api.dashboard();
  await api.sync();
  assert.equal((await api.disconnect()).syncError, 'Remove access in Google.');
  await api.logout();
  assert.deepEqual(calls.map(([url, init]) => [url, init?.method]), [
    ['/health-dashboard/api/dashboard', 'GET'],
    ['/health-dashboard/api/sync', 'POST'],
    ['/health-dashboard/api/google/disconnect', 'POST'],
    ['/health-dashboard/api/logout', 'POST'],
  ]);
  assert.equal(calls[0]![1]?.body, undefined);
  for (const [, options] of calls.slice(1)) {
    assert.equal(options?.body, '{}');
    const headers = new Headers(options?.headers);
    assert.equal(headers.get('X-Dashboard-Request'), '1');
    assert.equal(headers.get('Content-Type'), 'application/json');
  }
});

test('a Strava file goes to the signed-in import route, never the write-only automation receiver', async () => {
  const file = new File(['1,2'], 'activities.csv');
  const calls: string[] = [];
  const api = createApi('/private/health/', async (url, init) => {
    calls.push(String(url));
    const headers = new Headers(init?.headers);
    assert.equal(headers.get('X-Dashboard-Request'), '1');
    if (calls.length === 1) {
      assert.deepEqual(JSON.parse(String(init?.body)), { primary: 'google', workouts: 'strava' });
    } else {
      assert.equal(init?.body, file);
      assert.equal(headers.get('Content-Type'), 'application/octet-stream');
      assert.equal(headers.has('Authorization'), false);
    }
    return new Response(null, { status: 204 });
  });
  await api.selectProviders('google', 'strava');
  await api.importStrava(file);
  assert.deepEqual(calls, ['/private/health/api/providers', '/private/health/api/strava/import']);
});

test('OAuth success syncs once; reloading the cleaned URL only reads the dashboard', async () => {
  const requests: string[] = [];
  const api = createApi('', async url => {
    requests.push(String(url));
    return Response.json({ connected: true });
  });
  let current = 'https://example.test/?view=home&connection=connected#chart';
  const load = () => initialDashboard(api, consumeConnection(new URL(current), url => { current = url.href; }));
  assert.equal((await load()).dashboard.connected, true);
  assert.equal(current, 'https://example.test/?view=home#chart');
  await load();
  assert.deepEqual(requests, ['/api/sync', '/api/dashboard']);
});

test('a returning browser reads the existing import without submitting another sync', async () => {
  const api = createApi('', async (url, options) => {
    assert.equal(`${options?.method} ${url}`, 'GET /api/dashboard');
    return Response.json({ connected: true, googleRunning: true });
  });
  const result = await initialDashboard(api, 'signed-in');
  assert.equal(result.error, null);
  assert.equal(result.dashboard.googleRunning, true);
});

test('background sync requests use a short status read without submitting more syncs', async () => {
  const methods: string[] = [];
  const api = createApi('/mounted', async (url, init) => {
    methods.push(`${init?.method} ${url}`);
    if (init?.method === 'POST') {
      assert.equal(new Headers(init.headers).get('Prefer'), 'respond-async');
      return Response.json({ signedIn: true, syncRunning: true }, { status: 202 });
    }
    return Response.json({ syncRunning: false });
  });
  assert.equal((await api.sync()).syncRunning, true);
  assert.equal((await api.syncStatus(new AbortController().signal)).syncRunning, false);
  assert.deepEqual(methods, ['POST /mounted/api/sync', 'GET /mounted/api/sync/status']);
});

test('saving and resetting the lookback use only the mounted settings endpoint and accept an empty response', async () => {
  const changes: unknown[] = [];
  const api = createApi('/mounted/', async (url, init) => {
    assert.equal(url, '/mounted/api/sync/settings');
    assert.equal(init?.method, 'POST');
    const headers = new Headers(init.headers);
    assert.equal(headers.get('Content-Type'), 'application/json');
    assert.equal(headers.get('X-Dashboard-Request'), '1');
    assert.equal(headers.has('Prefer'), false);
    changes.push(JSON.parse(String(init.body)));
    return new Response(null, { status: 204 });
  });
  await api.saveSyncSettings(7);
  await api.saveSyncSettings(0);
  await api.saveSyncSettings(null);
  assert.deepEqual(changes, [{ lookbackDays: 7 }, { lookbackDays: 0 }, { lookbackDays: null }]);
});

test('a rejected lookback change exposes the server error', async () => {
  const api = createApi('', async () => Response.json({ error: 'Sign in again.' }, { status: 401 }));
  await assert.rejects(api.saveSyncSettings(7), /Sign in again/);
});

test('a failed first sync keeps the server’s error and loads cached data', async () => {
  const api = createApi('/', async url => String(url) === '/api/sync'
    ? Response.json({ error: 'Connect again.' }, { status: 403 })
    : Response.json({ reconnectRequired: true }));
  const result = await initialDashboard(api, 'connected');
  assert.equal(result.error, 'Connect again.');
  assert.equal(result.dashboard.reconnectRequired, true);
});

test('history requests and Withings authorization use mounted, dashboard-only POSTs', async () => {
  const requests: [string, unknown][] = [];
  const api = createApi('/mounted', async (url, init) => {
    const headers = new Headers(init?.headers);
    assert.equal(init?.method, 'POST');
    assert.equal(init.cache, 'no-store');
    assert.equal(headers.get('X-Dashboard-Request'), '1');
    requests.push([String(url), JSON.parse(String(init.body))]);
    return Response.json({ url: 'https://account.withings.com/example', withings: { connected: false } });
  });
  await api.sync({ historyDays: 730 });
  await api.sync({ historyFrom: '2019-07-23' });
  await api.sync({ resumeHistory: true });
  await api.sync({ recheckWorkouts: true });
  await api.syncWithings({ historyFrom: '2012-12-01' });
  await api.syncEndurain({ historyDays: 0 });
  assert.equal(await api.connectWithings(), 'https://account.withings.com/example');
  assert.equal((await api.disconnectWithings()).withings?.connected, false);
  assert.deepEqual(requests, [
    ['/mounted/api/sync', { historyDays: 730 }], ['/mounted/api/sync', { historyFrom: '2019-07-23' }],
    ['/mounted/api/sync', { resumeHistory: true }],
    ['/mounted/api/sync', { recheckWorkouts: true }],
    ['/mounted/api/withings/sync', { historyFrom: '2012-12-01' }], ['/mounted/api/endurain/sync', { historyDays: 0 }],
    ['/mounted/api/withings/connect', {}], ['/mounted/api/withings/disconnect', {}],
  ]);
});

test('the Withings callback returns to cached data without launching a Google Health sync', async () => {
  const api = createApi('', async url => {
    assert.equal(url, '/api/dashboard');
    return Response.json({ connected: true });
  });

  assert.equal((await initialDashboard(api, 'withings-connected')).error, null);
  assert.match((await initialDashboard(api, 'withings-failed')).error!, /Withings/);
});

test('leaderboard invitations stay in POST bodies and Endurain can sync on its own', async () => {
  const controller = new AbortController();
  const calls: string[] = [];
  const change = { action: 'join', code: 'ACBDEF0123456789ACBDEF00', name: 'Trail Runner' } as const;
  const api = createApi('/mounted/', async (url, init) => {
    calls.push(`${init?.method} ${url}`);
    assert.equal(init?.cache, 'no-store');
    if (init.method === 'GET') assert.equal(init.signal, controller.signal);
    else {
      assert.equal(new Headers(init.headers).get('X-Dashboard-Request'), '1');
      assert.deepEqual(JSON.parse(String(init.body)), String(url).endsWith('/leaderboard') ? change : {});
    }
    return Response.json({ syncRunning: true });
  });
  await api.stepLeaderboard(controller.signal);
  await api.updateLeaderboard(change);
  assert.equal((await api.syncEndurain()).syncRunning, true);
  assert.deepEqual(calls, ['GET /mounted/api/leaderboard', 'POST /mounted/api/leaderboard', 'POST /mounted/api/endurain/sync']);
});

test('a selected route uses a cancellable no-store POST without putting workout IDs in URLs', async () => {
  const id = '2026443605080188808';
  const controller = new AbortController();
  const api = createApi('/health/', async (url, request) => {
    assert.equal(url, '/health/api/workouts/route');
    assert.equal(request?.method, 'POST');
    assert.equal(request.cache, 'no-store');
    assert.equal(request.signal, controller.signal);
    assert.equal(new Headers(request.headers).get('X-Dashboard-Request'), '1');
    assert.equal(request.body, JSON.stringify({ id }));
    return Response.json({ segments: [[[1, 2], [3, 4]]] });
  });
  assert.deepEqual((await api.workoutRoute(id, controller.signal)).segments, [[[1, 2], [3, 4]]]);
});

test('OAuth failures display a reason without starting a sync', async () => {
  const api = createApi('', async url => {
    assert.equal(url, '/api/dashboard');
    return Response.json({ signedIn: false });
  });
  for (const status of ['failed', 'denied', 'expired', 'no-scopes', 'forbidden']) {
    const result = await initialDashboard(api, status);
    assert.ok(result.error);
    assert.equal(result.dashboard.signedIn, false);
  }
});
