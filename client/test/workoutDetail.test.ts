import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createApi } from '../src/api.ts';
import type { Workout, WorkoutLinks } from '../src/exercise.ts';
import { hasEndurainDetail, loadWorkoutDetail } from '../src/workoutDetail.ts';
import { fitRoute, samplePosition } from '../src/routeMap.ts';

test('standalone Strava is summary-only; a Google + Strava match loads only the original Google telemetry', async () => {
  const calls: unknown[] = [];
  const api = createApi('', async (url, options) => {
    calls.push([url, options?.body]);
    return Response.json({ samples: [{ seconds: 0, bpm: 120 }], segments: [] });
  });
  const signal = new AbortController().signal;
  const imported = { type: 'RUNNING', startMinute: 320, isRun: true, id: 'strava:123' };
  assert.equal(hasEndurainDetail(imported, true), false);
  assert.equal(hasEndurainDetail({ ...imported, source: 'strava' }, true), false);
  for (const endurain of [true, false]) {
    assert.deepEqual(await loadWorkoutDetail(api, imported.id, endurain, signal), { samples: [], segments: [] });
  }
  assert.deepEqual(calls, []);
  const merged = { ...imported, id: '42', source: 'google-strava' } as const;
  const detail = await loadWorkoutDetail(api, merged.id, hasEndurainDetail(merged, true), signal);
  assert.deepEqual(calls, [['/api/workouts/telemetry', '{"id":"42"}']]);
  assert.equal(detail.samples[0]?.bpm, 120);
});

test('standalone IDs never fall back to Google for empty, missing or unavailable Endurain streams', async () => {
  const id = 'endurain:753a3454-2ffe-4df8-a0cd-c7b492ad7a83';
  for (const outcome of ['recorded', 'empty', 'missing', 'offline']) {
    const calls: unknown[] = [];
    const api = createApi('', async (url, options) => {
      calls.push([url, options?.body]);
      if (outcome === 'offline') throw new TypeError('Failed to fetch');
      const samples = outcome === 'recorded' ? [{ seconds: 0, bpm: 125 }] : [];
      return Response.json({ activity: outcome === 'missing' ? null : { name: 'Evening run', samples, maxBpm: 148 } });
    });
    const detail = await loadWorkoutDetail(api, id, outcome !== 'offline', new AbortController().signal);
    assert.deepEqual(calls, [['/api/workouts/endurain', JSON.stringify({ id })]]);
    assert.equal(detail.samples.length, outcome === 'recorded' ? 1 : 0);
    assert.doesNotMatch(detail.notice ?? '', /Google/);
    if (outcome === 'recorded' || outcome === 'empty') {
      assert.equal(detail.endurain?.name, 'Evening run');
      assert.equal(detail.maxBpm, 148);
    } else assert.ok(detail.notice);
  }
});

test('only matched and legacy Google rows look up Endurain, respecting Keep separate', async () => {
  const calls: string[] = [];
  const api = createApi('', async url => {
    calls.push(String(url));
    const samples = [{ seconds: 0, bpm: 118 }];
    return Response.json(url === '/api/workouts/endurain' ? { activity: { samples } } : { samples, segments: [] });
  });
  const legacy = { type: 'RUNNING', startMinute: 320, isRun: true };
  const read = (workout: Workout, links?: WorkoutLinks) =>
    loadWorkoutDetail(api, '42', hasEndurainDetail(workout, true, links), new AbortController().signal);
  await read({ ...legacy, source: 'google' });
  await read({ ...legacy, source: 'both', match: 'automatic' });
  await read(legacy);
  await read(legacy, { endurain: null, strava: null, separate: true });
  assert.deepEqual(calls, ['/api/workouts/telemetry', '/api/workouts/endurain', '/api/workouts/endurain', '/api/workouts/telemetry']);
});

test('a matched activity keeps its original links, chart positions and route breaks without a duplicate Google export', async () => {
  const samples = [
    { seconds: 0, latitude: 5, longitude: 179.99 }, { seconds: 1, latitude: 5, longitude: -179.99 },
    { seconds: 2, bpm: 140 }, { seconds: 3, latitude: 5, longitude: -179.988 }, { seconds: 4, latitude: 5, longitude: -179.987 },
  ];
  const links = { endurain: 'https://example.org/activity/42', strava: 'https://www.strava.com/activities/1848' };
  const api = createApi('/health/', async (url, options) => {
    assert.equal(url, '/health/api/workouts/endurain');
    assert.equal(options?.body, '{"id":"78"}');
    return Response.json({ activity: { links, samples } });
  });
  const detail = await loadWorkoutDetail(api, '78', true, new AbortController().signal);
  assert.deepEqual(detail.endurain?.links, links);
  assert.equal(detail.segments.length, 2);
  const map = fitRoute(detail.segments, 500, 300)!;
  assert.equal(samplePosition(map, samples[2]), null);
  const end = samplePosition(map, samples[4])!;
  assert.ok(Math.abs(end.x - map.finish[0]) < .1 && Math.abs(end.y - map.finish[1]) < .1);
});

test('no connection, ambiguous matches and expired Endurain access fall back to Google only for the chosen workout', async () => {
  for (const outcome of ['disabled', 'no-match', 'rejected']) {
    const calls: string[] = [];
    const api = createApi('', async url => {
      calls.push(String(url));
      if (url === '/api/workouts/endurain') return outcome === 'rejected'
        ? Response.json({ error: 'Check your key' }, { status: 502 }) : Response.json({ activity: null });
      return Response.json({ samples: [{ seconds: 0, bpm: 118 }], segments: [] });
    });
    const detail = await loadWorkoutDetail(api, '42', outcome !== 'disabled', new AbortController().signal);
    assert.deepEqual(calls, [...(outcome === 'disabled' ? [] : ['/api/workouts/endurain']), '/api/workouts/telemetry']);
    assert.equal(detail.samples[0]?.bpm, 118);
    assert.equal(!!detail.notice, outcome !== 'disabled');
  }
});

test('closing an Endurain read aborts it without starting a Google fallback', async () => {
  const controller = new AbortController();
  const api = createApi('', async url => {
    assert.equal(url, '/api/workouts/endurain');
    controller.abort();
    return Response.json({ activity: null });
  });

  await assert.rejects(loadWorkoutDetail(api, '123', true, controller.signal), { name: 'AbortError' });
});

test('a match without stream data keeps both original links while showing a Google chart and partial-read warning', async () => {
  const links = { endurain: 'https://example.org/activity/23', strava: 'https://www.strava.com/activities/4822' };
  const api = createApi('', async url => Response.json(String(url).endsWith('/endurain')
    ? { activity: { links, samples: [], maxBpm: 149 } }
    : { samples: [{ seconds: 0, bpm: 119 }], segments: [], warning: 'Route unavailable.' }));
  const detail = await loadWorkoutDetail(api, '42', true, new AbortController().signal);
  assert.deepEqual(detail.endurain?.links, links);
  assert.equal(detail.googleFallback, true);
  assert.equal(detail.maxBpm, 149);
  assert.equal(detail.samples[0]?.bpm, 119);
  assert.match(detail.notice!, /Route unavailable/);
});
