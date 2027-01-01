import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createApi } from '../src/api.ts';
import { dashboardChanged } from '../src/liveUpdates.ts';
import type { Dashboard, SyncRun } from '../src/health.ts';

const latest: SyncRun = {
  id: 'one', source: 'google', action: 'scheduled', outcome: 'complete', startedAt: '2027-01-01T05:00:00Z',
  from: '2026-01-01', through: '2027-01-01',
};
const dashboard: Dashboard = {
  connected: true, signedIn: true, userName: 'Sample', timeZone: 'UTC', today: '2027-01-01',
  version: 'test', configured: true, reconnectRequired: false, grants: [], days: [],
  syncError: null, lastSyncedAt: latest.startedAt, syncRuns: [latest], defaultSyncLookbackDays: 7, syncLookbackDays: null,
  primaryProvider: 'google', primaryProviders: [], workoutProvider: 'none', hasSavedEndurain: false, providerRevision: null,
};

test('the idle check notices even a completed run between polls and a change of local date', () => {
  const unchanged = { signedIn: true, today: dashboard.today, latestRunId: latest.id, syncRunning: false };
  assert.equal(dashboardChanged(dashboard, unchanged), false);
  assert.equal(dashboardChanged(dashboard, { ...unchanged, latestRunId: 'two' }), true);
  assert.equal(dashboardChanged(dashboard, { ...unchanged, signedIn: false }), true);
  assert.equal(dashboardChanged(dashboard, { ...unchanged, today: '2027-01-02' }), true);
  assert.equal(dashboardChanged(dashboard, { ...unchanged, syncLookbackDays: 0 }), true);
  assert.equal(dashboardChanged(dashboard, { ...unchanged, providerRevision: 'incoming-import' }), true);
  assert.equal(dashboardChanged(dashboard, { ...unchanged, syncRunning: true }), true);
});

test('a provider finishing triggers a refresh even when another provider is still running', () => {
  const active = { syncRunning: true, withingsRunning: true, googleRunning: true, syncRuns: [latest] };
  const view = { ...dashboard, ...active };
  assert.equal(dashboardChanged(view, active), false);
  assert.equal(dashboardChanged(view, { ...active, googleRunning: false }), true);
});

test('a live check and manual dashboard refresh use cancellable GETs, never a provider sync', async () => {
  const controller = new AbortController();
  const requests: string[] = [];
  const api = createApi('/health-dashboard', async (url, init) => {
    assert.equal(init?.signal, controller.signal);
    requests.push(`${init?.method} ${url}`);
    return Response.json({});
  });
  await api.syncStatus(controller.signal, true);
  await api.dashboard(controller.signal);
  assert.deepEqual(requests, ['GET /health-dashboard/api/sync/status?brief=true', 'GET /health-dashboard/api/dashboard']);
});
