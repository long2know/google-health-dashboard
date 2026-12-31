import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  activityLinks, calendarMonth, clockLabel, endurainBaseUrl, exerciseWeek, sampleExercise,
  workoutCoverage, workoutMonths, workoutPace, workoutPage, workoutsThrough, type Workout,
} from '../src/exercise.ts';

const run: Workout = { type: 'RUNNING', isRun: true, startMinute: 400 };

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
