import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  activityLinks, calendarMonth, clockLabel, endurainBaseUrl, exerciseWeek, nearbyEndurain, nearbyStrava, sampleExercise,
  workoutById, workoutCoverage, workoutKey, workoutLog, workoutMonths, workoutPace, workoutPage, workoutShortcuts,
  workoutsThrough, workoutView, type Workout,
} from '../src/exercise.ts';
import { workoutHighlights } from '../src/workoutFormat.ts';

const run: Workout = { type: 'RUNNING', isRun: true, startMinute: 400 };

test('the row and card use cached workout metrics, preferred pulse, pace units and honest fallbacks', () => {
  const workout = { ...run, distanceMeters: 5000, activeSeconds: 1500, elapsedSeconds: 1600, averageBpm: 127,
    endurainAverageBpm: 128, maxBpm: 172, calories: 647, steps: 5800, elevationGainMeters: 30.48 };
  assert.deepEqual(workoutHighlights(workout, true).map(([, value]) => value),
    ['3.11 mi', '25:00', '8:03 /mi', '128 bpm', '172 bpm', '647 kcal']);
  assert.deepEqual(workoutHighlights(workout, false, 132, 174).map(([, value]) => value),
    ['5.00 km', '25:00', '5:00 /km', '132 bpm', '174 bpm', '647 kcal']);
  assert.equal(workoutHighlights({ ...workout, maxBpm: null }, true)[4][1], '100 ft');
  assert.equal(workoutHighlights({ ...run, steps: 0 }, false)[4][1], '0');
  assert.equal(workoutHighlights(run, true)[2][1], null);
});

test('activity shortcuts preserve long IDs and self-hosted paths but drop sharing parameters', () => {
  const strava = 'https://www.strava.com/activities/2026443605080188808';
  const endurain = 'https://apps.example.org/endurain/activity/e2b8Db71-4e76-44d5-8a42-030169b4e519';
  assert.deepEqual(activityLinks(`${strava}?share=secret`, `${endurain}/#map`), { strava, endurain });
  assert.equal(activityLinks('', 'https://fitness.example.org/activity/25/').endurain, 'https://fitness.example.org/activity/25');
  assert.deepEqual(activityLinks(' 2026443605080188808 ', ' '), { strava, endurain: null });
  assert.deepEqual(activityLinks('', ''), { strava: null, endurain: null });
  assert.throws(() => activityLinks('https://www.strava.com.example.org/activities/1', ''));
  for (const bad of ['javascript:alert(1)', 'https://user:pass@example.org/activity/1', 'https://example.org/settings', endurain.slice(0, -1)]) {
    assert.throws(() => activityLinks('', bad));
  }
});

test('cached shortcuts work offline and fill gaps in live or manually saved links', () => {
  const sourceLinks = activityLinks('123', 'https://fitness.example.org/activity/42');
  const workout: Workout = { ...run, source: 'both', sourceLinks };
  assert.deepEqual(workoutShortcuts(workout), sourceLinks);
  const saved = activityLinks('456', '');
  const live = activityLinks('123', 'https://fitness.example.org/activity/43');
  assert.deepEqual(workoutShortcuts(workout, saved, live), { strava: saved.strava, endurain: live.endurain });
  assert.deepEqual(workoutShortcuts(workout, undefined, { ...live, strava: null }), { ...live, strava: sourceLinks.strava });
  const separate = activityLinks('456', '', true);
  assert.equal(workoutShortcuts(workout, separate, live).endurain, null);
  assert.deepEqual(activityLinks('', '', true), { strava: null, endurain: null, separate: true });
  assert.deepEqual(activityLinks('', '', false), { strava: null, endurain: null });
});

test('the link editor offers only nearby standalone activities, nearest first across midnight', () => {
  const target = { ...run, date: '2025-12-31', startMinute: 1439 };
  const imported = (startMinute: number, id: string): Workout => ({
    ...run, startMinute, source: 'endurain', sourceLinks: activityLinks(id, `https://fitness.example.org/activity/${id}`),
  });
  const choices = nearbyEndurain([
    { date: '2025-12-31', workouts: [target, imported(480, '1'), { ...imported(1438, '2'), source: 'both' }] },
    { date: '2026-01-01', workouts: [imported(1, '3'), { ...imported(2, '4'), sourceLinks: null }] },
    { date: '2026-01-02', workouts: [imported(0, '5')] },
  ], target);
  assert.deepEqual(choices.map(row => row.endurain), ['https://fitness.example.org/activity/3', 'https://fitness.example.org/activity/1']);
  assert.equal(choices[0]?.strava, 'https://www.strava.com/activities/3');
});

test('manual Strava matches offer only unpaired Strava imports and override a Google shortcut, not the original recording', () => {
  const target = { ...run, id: '42', date: '2026-01-01', startMinute: 1 };
  const original = activityLinks('387', '');
  const imported: Workout = { ...run, source: 'strava', id: 'strava:387', startMinute: 1439, sourceLinks: original };
  const matched: Workout = { ...run, source: 'google-strava', id: '43', sourceLinks: activityLinks('388', ''), match: 'automatic' };
  const days = [
    { date: '2025-12-31', workouts: [imported] },
    { date: target.date, workouts: [target, matched, { ...run, id: 'endurain:1', sourceLinks: activityLinks('389', '') }] },
  ];
  const choices = nearbyStrava(days, target);
  assert.deepEqual(choices.map(row => row.url), [original.strava]);
  const saved = activityLinks(choices[0]!.url, '');
  assert.deepEqual(workoutShortcuts(matched, saved), original);
  assert.deepEqual(workoutShortcuts(matched, activityLinks('', '', true)), { strava: null, endurain: null, separate: true });
  assert.deepEqual(workoutShortcuts(imported, activityLinks('399', '', true)), original);
});

test('Endurain day lookup keeps the installation prefix, but not credentials, query state or activity paths', () => {
  assert.equal(endurainBaseUrl(' https://apps.example.org/endurain/ '), 'https://apps.example.org/endurain');
  assert.equal(endurainBaseUrl('https://fitness.example.org/'), 'https://fitness.example.org');
  assert.equal(endurainBaseUrl(' '), null);
  for (const bad of ['https://user:pass@example.org', 'http://example.org', 'https://example.org?key=1',
    'https://example.org/activities', 'https://example.org/activity/1', 'javascript:alert(1)']) {
    assert.throws(() => endurainBaseUrl(bad));
  }
});

test('the calendar includes leap days and history stops at the selected civil date, newest first', () => {
  const february = calendarMonth('2024-02');
  assert.equal(february.offset, 3);
  assert.equal(february.dates.at(-1), '2024-02-29');
  const history = workoutsThrough([
    { date: '2024-02-28', workouts: [run] },
    { date: '2024-03-02', workouts: [run] },
    { date: '2024-03-01' },
    { date: '2024-02-29', workouts: [run, { ...run, startMinute: 800 }] },
  ], '2024-03-01');
  assert.deepEqual(history.map(w => [w.date, w.startMinute]), [
    ['2024-02-29', 800], ['2024-02-29', 400], ['2024-02-28', 400],
  ]);
});

test('history covers partial months and years before the recent window, including gaps without sessions', () => {
  const days = [
    { date: '2020-02-29', workouts: [run, { ...run, startMinute: 900 }] },
    { date: '2025-01-14' },
    { date: '2025-01-15', workouts: [run] },
  ];
  const date = '2025-01-14';
  const coverage = workoutCoverage(days, date, '2019-12-30');
  assert.deepEqual(coverage, { start: '2019-12-30', coveredFrom: '2019-12-30', total: 2 });
  const months = workoutMonths(coverage.start, date);
  assert.deepEqual(months.slice(0, 3), ['2019-12', '2020-01', '2020-02']);
  assert.ok(months.includes('2022-06'));
  assert.deepEqual(months.slice(-2), ['2024-12', '2025-01']);
  assert.deepEqual(workoutCoverage(days, date, '2024-12-16'),
    { start: '2020-02-29', coveredFrom: '2024-12-16', total: 2 });
  assert.deepEqual(workoutCoverage(days, '2020-02-29', '2024-12-16'),
    { start: '2020-02-29', coveredFrom: null, total: 2 });
});

test('activity and date filters apply before paging, with direct access to an older workout day', () => {
  const walk = { type: 'WALKING', isRun: false, startMinute: 750 };
  const trail = { ...run, type: 'TRAIL_RUN' };
  const history = workoutsThrough([
    { date: '2020-02-28', workouts: [trail, walk] },
    { date: '2020-02-29', workouts: [trail, walk] },
    ...calendarMonth('2020-03').dates.map(date => ({ date, workouts: [run, walk] })),
    { date: '2026-04-16', workouts: [run] },
  ], '2026-04-16');
  const filters = { activity: 'RUNNING', period: '2020' };
  const first = workoutPage(history, filters);
  const next = workoutPage(history, { ...filters, page: 2 });
  assert.equal(first.total, 33);
  assert.ok(first.workouts.length < first.total);
  assert.equal(next.offset, first.workouts.length);
  assert.deepEqual([...first.workouts, ...next.workouts], history.filter(w => w.isRun && w.date.startsWith('2020')));
  const february = workoutPage(history, { activity: 'WALKING', period: '2020-02', page: 2 });
  assert.equal(february.page, 1);
  assert.deepEqual(february.workouts.map(w => w.date), ['2020-02-29', '2020-02-28']);
  const day = workoutPage(history, { period: '2020-02-29' });
  assert.deepEqual(day.workouts.map(w => w.type), ['WALKING', 'TRAIL_RUN']);
});

test('source filters combine with activity and date before pagination and count legacy rows as Google', () => {
  const paired: Workout = { ...run, source: 'both' };
  const imported: Workout = { ...run, source: 'endurain' };
  const walk: Workout = { ...paired, isRun: false, type: 'WALKING' };
  const history = workoutsThrough([
    { date: '2025-12-31', workouts: [paired, { ...run, source: 'google' }] },
    ...calendarMonth('2026-01').dates.map(date => ({ date, workouts: [run, imported, paired, walk] })),
  ], '2026-01-31');
  const filters = { source: 'both', activity: 'RUNNING', period: '2026' };
  const first = workoutPage(history, filters);
  const last = workoutPage(history, { ...filters, page: 9 });
  assert.equal(first.total, 31);
  assert.equal(last.page, 2);
  assert.equal(last.offset, first.workouts.length);
  assert.deepEqual([...first.workouts, ...last.workouts],
    history.filter(w => w.source === 'both' && w.isRun && w.date.startsWith('2026')));
  assert.equal(workoutPage(history, { source: 'google' }).total, 32);
  assert.equal(workoutPage(history, { source: 'endurain' }).total, 31);
  assert.equal(workoutPage(history, { source: 'endurain', activity: 'WALKING' }).total, 0);
});

test('Strava and Google + Strava filters preserve distinct workout IDs, names and saved links', () => {
  const date = '2026-01-10';
  const standalone: Workout = {
    ...run, id: 'strava:2026443605080188808', source: 'strava', stravaName: 'Trail loop', sourceLinks: activityLinks('2026443605080188808', ''),
  };
  const merged: Workout = {
    ...run, id: '42', source: 'google-strava', stravaName: 'Canal run', sourceLinks: activityLinks('723', ''), match: 'strava',
  };
  const days = [{ date, workouts: [run, standalone, merged, { ...run, id: 'endurain:2' }] }];
  const log = workoutLog(days, date);
  for (const workout of [standalone, merged]) {
    const { results, view } = workoutView(log, { all: true, source: workout.source, activity: 'RUNNING', period: '2026' });
    assert.equal(view.source, workout.source);
    assert.equal(results.total, 1);
    const key = workoutKey(results.workouts[0]!);
    assert.equal(key, workout.id);
    const selected = workoutById(days, date, key)!;
    assert.equal(selected.stravaName, workout.stravaName);
    assert.deepEqual(workoutShortcuts(selected), workout.sourceLinks);
  }
  assert.equal(workoutPage(log.history, { source: 'google' }).total, 1);
  assert.equal(workoutPage(log.history, { source: 'both' }).total, 0);
  assert.equal(activityLinks('123456789012345678901234', '').strava, 'https://www.strava.com/activities/123456789012345678901234');
  assert.throws(() => activityLinks('1234567890123456789012345', ''));
});

test('an exercise day has its own page and calendar month without losing the filtered log underneath', () => {
  const day = '2025-01-10';
  const paired: Workout = { ...run, source: 'both' };
  const walks = Array.from({ length: 22 }, (_, startMinute) => ({ type: 'WALKING', isRun: false, startMinute }));
  const log = workoutLog([
    ...calendarMonth('2024-02').dates.map(date => ({ date, workouts: [run, paired] })),
    { date: day, workouts: walks },
  ], '2025-01-31');
  assert.equal(workoutView(log, { all: true, period: '2024' }).month, '2024-02');
  const { view, results } = workoutView(log, {
    all: true, period: '2024', activity: 'RUNNING', source: 'both', page: 2, month: '2024-02', day, dayPage: 99,
  });
  assert.equal(view.month, '2025-01');
  assert.equal(view.dayPage, 2);
  assert.deepEqual(results.workouts.map(w => w.startMinute), [1, 0]);
  const back = workoutView(log, { ...view, day: undefined });
  assert.equal(back.view.dayPage, undefined);
  assert.equal(back.results.page, 2);
  assert.equal(back.results.total, 29);
  assert.ok(back.results.workouts.every(w => w.source === 'both' && w.date.startsWith('2024-02')));
});

test('stale log selections fall back within the dashboard date and valid empty filters are respected', () => {
  const log = workoutLog([
    ...calendarMonth('2025-05').dates.map(date => ({ date, workouts: [run] })),
    { date: '2025-07-01', workouts: [{ type: 'BIKING', startMinute: 700, isRun: false }] },
  ], '2025-06-30', '2024-12-01');
  const { view, results, month } = workoutView(log, {
    all: true, month: '2025-07', day: '2025-07-01', dayPage: 2, period: '2025-07', activity: 'BIKING', source: 'unknown', page: 99,
  });
  assert.equal(month, '2025-06');
  assert.equal(view.month, undefined);
  assert.equal(view.day, undefined);
  assert.equal(view.dayPage, undefined);
  assert.equal(view.period, undefined);
  assert.equal(view.activity, undefined);
  assert.equal(view.source, undefined);
  assert.equal(view.page, 2);
  assert.equal(results.total, 31);
  const empty = workoutView(log, { all: true, month: '2025-01', source: 'endurain', page: 2 });
  assert.equal(empty.view.month, '2025-01');
  assert.equal(empty.view.page, undefined);
  assert.equal(empty.results.total, 0);
});

test('workout links resolve exact IDs in this dashboard, including off-page workouts and sample sessions', () => {
  const id = '2026443605080188808';
  const standalone = 'endurain:753a3454-2ffe-4df8-a0cd-c7b492ad7a83';
  const today = '2026-03-06';
  const days = [
    { date: '2020-02-29', workouts: [{ ...run, id }] },
    ...calendarMonth('2026-02').dates.map(date => ({ date, workouts: [run] })),
    { date: '2026-03-05', workouts: [{ ...run, id: standalone }] },
    { date: '2026-03-07', workouts: [{ ...run, id: '99' }] },
  ];
  const page = workoutView(workoutLog(days, today), { all: true }).results;
  assert.ok(!page.workouts.some(w => w.id === id));
  assert.equal(workoutById(days, today, id)?.date, '2020-02-29');
  assert.equal(workoutById(days, today, standalone)?.date, '2026-03-05');
  assert.equal(workoutById(days.slice(1), today, id), undefined);
  assert.equal(workoutById(days, today, '99'), undefined);
  const samples = [{ date: today, ...sampleExercise(today, 12) }];
  const sample = samples[0]!.workouts![1]!;
  assert.equal(workoutById(samples, today, sample.id)?.type, sample.type);
  assert.equal(workoutById(days, today, sample.id), undefined);
});

test('same-minute legacy summaries keep distinct links without inventing telemetry IDs', () => {
  const date = '2024-10-02';
  const days = [{ date, workouts: [run, { ...run, steps: 300 }, { ...run, startMinute: 600 }] }];
  const [latest, first, second] = workoutsThrough(days, date);
  assert.notEqual(workoutKey(first!), workoutKey(second!));
  assert.equal(workoutById(days, date, workoutKey(latest!))?.startMinute, 600);
  const selected = workoutById(days, date, workoutKey(second!));
  assert.equal(selected?.steps, 300);
  assert.equal(selected?.id, undefined);
});

test('empty or incomplete history does not count future sessions or invent a coverage start', () => {
  const date = '2025-05-02';
  const future = { date: '2025-05-03', workouts: [run] };
  const empty = workoutCoverage([future], date);
  assert.deepEqual(empty, { start: null, coveredFrom: null, total: 0 });
  assert.deepEqual(workoutMonths(empty.start, date), ['2025-05']);
  const partial = [{ date: '2025-04-26', workouts: null }, { date }, future];
  assert.deepEqual(workoutCoverage(partial, date), empty);
  assert.deepEqual(workoutCoverage(partial, date, '2025-05-01'),
    { start: '2025-05-01', coveredFrom: '2025-05-01', total: 0 });
  const noMatches = workoutPage([{ ...run, date }], { activity: 'WALKING', page: 8 });
  assert.deepEqual(noMatches.workouts, []);
  assert.equal(noMatches.total, 0);
  assert.equal(noMatches.offset, 0);
});

test('weekly progress distinguishes days from sessions, active time from elapsed, and run pace from other distances', () => {
  const week = exerciseWeek([
    { ...run, date: '2026-03-08', distanceMeters: 1000, activeSeconds: 330, elapsedSeconds: 370 },
    { type: 'WALKING', isRun: false, startMinute: 780, date: '2026-03-08', distanceMeters: 800, elapsedSeconds: 750, calories: 0 },
    { ...run, date: '2026-03-07', distanceMeters: 3000, activeSeconds: 900, paceSecondsPerKm: 295 },
    { ...run, date: '2026-03-07', distanceMeters: 2000 },
    { ...run, date: '2026-03-01', distanceMeters: 4000, calories: 200 },
  ], ['2026-03-02', '2026-03-03', '2026-03-04', '2026-03-05', '2026-03-06', '2026-03-07', '2026-03-08']);
  assert.equal(week.exerciseDays, 2);
  assert.equal(week.workoutCount, 4);
  assert.equal(week.workoutMinutes, 33);
  assert.equal(week.includesElapsed, true);
  assert.equal(week.workoutCalories, 0);
  assert.equal(week.runningDistanceMeters, 6000);
  assert.equal(week.runningMinutes, 20.5);
  assert.equal(week.runningPace, 303.75);
  assert.equal(week.days[0]?.minutes, null);
});

test('pace falls back to speed or paired time and distance, never division by zero', () => {
  const single = exerciseWeek([{ ...run, date: '2026-03-08', paceSecondsPerKm: 319 }], ['2026-03-08']);
  assert.equal(single.runningPace, 319);
  assert.equal(workoutPace({ speedKph: 12 }), 300);
  assert.equal(workoutPace({ elapsedSeconds: 240, distanceMeters: 500 }), 480);
  assert.equal(workoutPace({ activeSeconds: 0, elapsedSeconds: 30, distanceMeters: 100 }), null);
  assert.equal(workoutPace({ activeSeconds: 50, distanceMeters: 0 }), null);
  assert.equal(clockLabel(359.8), '6:00');
});

test('preview runs have matching split and daily totals without inventing readings on rest days', () => {
  const preview = sampleExercise('2026-03-07', 31);
  const splits = preview.workouts![0]!.splits!;
  assert.ok(splits.length > 1);
  assert.equal(preview.runningDistanceMeters, splits.reduce((meters, lap) => meters + lap.distanceMeters!, 0));
  assert.equal(preview.runningMinutes, splits.reduce((seconds, lap) => seconds + lap.activeSeconds!, 0) / 60);
  assert.equal(sampleExercise('2026-03-08', 32).workoutMinutes, null);
});
