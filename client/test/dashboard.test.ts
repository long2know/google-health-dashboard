import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  chartDays, dashboardWindow, goalInput, goalProgress, hasWorkoutWidget, initialLayout, matchingMetrics, offsetDate, panelKeys, recentWorkouts,
  scoreBand, setWorkoutWidget,
} from '../src/dashboard.ts';
import { sleepInterruptions } from '../src/sleep.ts';
import { readingSource, seriesFor, type HealthData } from '../src/health.ts';
import { metricTileData } from '../src/metricTile.ts';
import { wellnessSummary } from '../src/wellness.ts';

const data: HealthData = {
  today: '2026-03-02', timeZone: 'America/Los_Angeles', grants: ['sleep', 'activity', 'metrics'],
  days: [
    { date: '2026-02-28', weightKg: 70, mainSleepMinutes: 420, hourlySteps: Array(24).fill(null) },
    { date: '2026-03-01', heightCm: 200, mainSleepMinutes: 510, hourlySteps: Array(24).fill(0) },
    { date: '2026-03-02', weightKg: 80, bodyFatPercent: 25, hourlySteps: Array(24).fill(250) },
  ],
};

test('daily derivations use only past height, matched body readings and recorded goal hours', () => {
  const layout = initialLayout(data.grants);
  const days = chartDays(data, layout);
  assert.equal(days.length, 90);
  assert.equal(days.at(-3)?.bmi, null);
  assert.equal(days.at(-3)?.activeHours, null);
  assert.equal(days.at(-3)?.sleepShortfall, 60);
  assert.equal(days.at(-2)?.activeHours, 0);
  assert.equal(days.at(-2)?.sleepShortfall, 0);
  assert.equal(days.at(-1)?.sleepShortfall, null);
  assert.equal(days.at(-1)?.activeHours, 9);
  assert.equal(days.at(-1)?.bmi, 20);
  assert.equal(days.at(-1)?.leanMassKg, 60);
  assert.equal(chartDays(data, { ...layout, heightCm: 100 }).at(-3)?.bmi, 70);
});

test('retained days preserve older workouts, manual values and past height despite partial exercise coverage', () => {
  const workout = { type: 'RUNNING', isRun: true, startMinute: 400, activeSeconds: 300 };
  const calendar = chartDays({
    ...data, historyDays: 733, exerciseFrom: '2026-02-28',
    days: [...data.days, { date: '2024-02-29', heightCm: 200, workouts: [workout] }],
    androidDays: [{ date: '2024-03-01', values: { readiness: 0 } }],
  }, initialLayout(data.grants));
  assert.equal(calendar[0]?.date, '2024-02-29');
  assert.equal(calendar[1]?.readiness, 0);
  assert.equal(calendar[2]?.activeHours, null);
  assert.equal(calendar.at(-3)?.bmi, 17.5);
  assert.equal(recentWorkouts(calendar, data.today).latest[0]?.date, '2024-02-29');
});

test('the last Withings scale reading wins, with Google fallback and unconverted BMI and lean mass', () => {
  const group = { systolic: null, diastolic: null, boneMassKg: null, bodyWaterKg: null };
  const layout = { ...initialLayout(data.grants), heightCm: 200, workoutMiles: true };
  const source: HealthData = { ...data, layout, withings: {
    connected: true, configured: true, redirectUri: '', reconnectRequired: false, lastSyncedAt: null, error: null,
  }, days: [
    { date: '2026-03-01', weightKg: 72 },
    { date: data.today, weightKg: 79, bodyFatPercent: 20, withings: [
      { ...group, at: '2026-03-02T06:32:00Z', weightKg: 77 },
      { ...group, at: '2026-03-02T08:12:00Z', weightKg: 75 },
      { ...group, at: '2026-03-02T09:02:00Z', weightKg: null, bodyWaterKg: 42 },
    ] },
  ] };
  const days = chartDays(source, layout);
  assert.equal(readingSource('weightKg', days.at(-1)), ' · Withings');
  assert.equal(readingSource('weightKg', days.at(-2)), ' · Google Health');
  assert.equal(days.at(-1)?.bmi, 18.75);
  // The scale weight does not belong to Google's daily fat percentage.
  assert.equal(days.at(-1)?.leanMassKg, 63.2);
  assert.equal(readingSource('leanMassKg', days.at(-1)), ' · Google Health');
  assert.equal(seriesFor({ ...source, days }, 7, 'weightKg').average, 73.5);
  assert.deepEqual(seriesFor({ ...source, days }, 7, 'weightKg', 'google').values.slice(-2), [72, 79]);
  assert.deepEqual(seriesFor({ ...source, days }, 7, 'weightKg', 'withings').values.slice(-2), [null, 75]);
  assert.equal(seriesFor({ ...source, days, grants: ['sleep'] }, 7, 'weightKg', 'google').count, 0);
  assert.equal(metricTileData('weightKg', { ...source, days, grants: ['sleep'] })?.amount, '165.35 lb');
  assert.equal(source.days.at(-1)?.weightKg, 79);
});

test('Withings-only body charts use paired group values and do not expose stale Google readings', () => {
  const base = { systolic: null, diastolic: null, boneMassKg: null, bodyWaterKg: null };
  const layout = { ...initialLayout(['sleep']), workoutMiles: true };
  const source: HealthData = { ...data, layout, grants: ['sleep'], withings: {
    connected: true, configured: true, redirectUri: '', reconnectRequired: false, lastSyncedAt: null, error: null,
  }, days: [
    { date: '2026-03-01', weightKg: 72, bodyFatPercent: 45 },
    { date: data.today, weightKg: 79, bodyFatPercent: 30, withings: [
      { ...base, at: '2026-03-02T06:00:00Z', weightKg: 80, bodyWaterKg: 40, boneMassKg: 4, details: {
        values: { heightCm: 200, muscleMassKg: 52, fatMassKg: 20, fatFreeMassKg: 59.9, nerveResponseScore: 0 },
        segments: [], model: null,
      } },
      { ...base, at: '2026-03-02T07:00:00Z', weightKg: 78 },
      { ...base, at: '2026-03-02T08:00:00Z', details: { values: { pulseWaveVelocity: 7.4 }, segments: [], model: null } },
    ] },
  ] };
  const days = chartDays(source, layout);
  const last = days.at(-1)!;
  assert.equal(last.weightKg, 78);
  assert.equal(last.bmi, 19.5);
  assert.equal(last.leanMassKg, 59.9);
  assert.deepEqual([last.musclePercent, last.bodyFatPercent, last.bodyWaterPercent, last.bonePercent], [65, 25, 50, 5]);
  assert.equal(readingSource('bodyFatPercent', last), ' · Withings');
  assert.equal(metricTileData('muscleMassKg', { ...source, days })?.amount, '114.64 lb');
  assert.equal(metricTileData('pulseWaveVelocity', { ...source, days })?.amount, '7.4 m/s');
  assert.equal(seriesFor({ ...source, days }, 7, 'nerveResponseScore').average, 0);
  assert.equal(seriesFor({ ...source, days }, 7, 'weightKg').count, 1);
  const health = wellnessSummary(days, source.today, source.grants, null);
  assert.equal(health.body?.find(row => row.metric === 'muscleMassKg')?.latest?.value, 52);
  assert.equal(health.vitals, null);
});

test('body smoothing is applied after daily reconciliation and separately to each selectable source', () => {
  const group = { systolic: null, diastolic: null, boneMassKg: null, bodyWaterKg: null };
  const source: HealthData = { ...data, withings: {
    connected: true, configured: true, redirectUri: '', reconnectRequired: false, lastSyncedAt: null, error: null,
  }, days: [
    { date: '2026-02-27', weightKg: 96 },
    { date: '2026-02-28', weightKg: 90, withings: [
      { ...group, at: '2026-02-28T06:00:00Z', weightKg: 82 },
      { ...group, at: '2026-02-28T07:00:00Z', weightKg: 80 },
    ] },
    { date: data.today, weightKg: 92, withings: [{ ...group, at: '2026-03-02T07:00:00Z', weightKg: 76 }] },
  ] };
  const chart = { ...source, days: chartDays(source, initialLayout(source.grants)) };
  assert.equal(seriesFor(chart, 7, 'weightKg').trend?.values.at(-1), (96 + 80 + 76) / 3);
  assert.equal(seriesFor(chart, 7, 'weightKg', 'withings').trend?.values.at(-1), 78);
  assert.equal(seriesFor(chart, 7, 'weightKg', 'google').trend?.values.at(-1), (96 + 90 + 92) / 3);
});

test('Endurain provides workout metrics without unlocking Google activity totals', () => {
  const endurain: HealthData = { ...data, grants: ['sleep'], endurainUrl: 'https://fitness.example.org',
    days: [{ date: data.today, workoutDistanceMeters: 5000, steps: 7200, distanceMeters: 12000 }] };
  assert.equal(metricTileData('workoutDistanceMeters', endurain)?.amount, '5 km');
  assert.equal(metricTileData('steps', endurain), null);
  assert.equal(seriesFor(endurain, 7, 'distanceMeters').count, 0);
});

test('Strava imports provide standalone workout trends, not Google daily activity metrics', () => {
  const source: HealthData = { ...data, grants: ['sleep'], strava: {
    imported: 1, matched: 0, lastImportedAt: null, lastImportCount: 1, inboxUrl: '/inbox', receiving: false,
  }, days: [{ date: data.today, workoutDistanceMeters: 5000, steps: 7200, distanceMeters: 12000 }] };
  assert.equal(metricTileData('workoutDistanceMeters', source)?.amount, '5 km');
  assert.equal(seriesFor(source, 7, 'workoutDistanceMeters').count, 1);
  assert.equal(metricTileData('steps', source), null);
  assert.equal(seriesFor(source, 7, 'distanceMeters').count, 0);
});
test('dashboard date navigation bounds daily and annual windows without leaking later readings', () => {
  const today = '2025-03-01';
  const calendar = chartDays({ ...data, historyDays: 733, days: [
    { date: '2024-02-29', weightKg: 72 }, { date: '2024-03-02', weightKg: 74 },
    { date: today, weightKg: 70 }, { date: '2025-03-02', weightKg: 99 },
  ] }, initialLayout(data.grants));
  const { days, trendDays } = dashboardWindow(calendar, today);
  assert.equal(days[0]?.date, '2024-12-02');
  const annual = seriesFor({ ...data, days: trendDays, today }, 365, 'weightKg');
  assert.equal(annual.dates[0], '2024-03-02');
  assert.equal(annual.count, 2);
  assert.equal(annual.average, 72);
  assert.equal(annual.trend?.values[0], 73);
  assert.equal(days.at(-1)?.date, '2025-03-01');
  assert.equal(trendDays.at(-1)?.date, '2025-03-01');
  assert.equal(dashboardWindow(calendar, '2024-02-29').days.length, 1);
  assert.equal(dashboardWindow(calendar, '2024-02-28').days.at(-1)?.date, data.today);
});

test('latest paired Withings pressure is independent of scale times, water intake and manual overrides', () => {
  const base = { systolic: null, diastolic: null, boneMassKg: null, bodyWaterKg: null };
  const withings = [
    { ...base, at: '2026-03-02T06:00:00Z', systolic: 125, diastolic: 80 },
    { ...base, at: '2026-03-02T07:00:00Z', systolic: 118, diastolic: 74 },
    { ...base, at: '2026-03-02T08:00:00Z', systolic: 111 },
    { ...base, at: '2026-03-02T09:00:00Z', boneMassKg: 2.95, bodyWaterKg: 40 },
  ];
  const imported = { ...data, days: [{ date: data.today, withings, waterMl: 350 }] };
  const layout = initialLayout(data.grants);
  const result = chartDays(imported, layout).at(-1)!;
  assert.deepEqual([result.systolic, result.diastolic, result.boneMassKg, result.bodyWaterKg, result.waterMl],
    [118, 74, 2.95, 40, 350]);
  assert.equal(result.manual, undefined);
  const entered = { systolic: 116, diastolic: 72 };
  const override = chartDays({ ...imported, androidDays: [{ date: data.today, values: entered }] }, layout).at(-1)!;
  assert.equal(override.systolic, 116);
  assert.equal(override.bodyWaterKg, 40);
  assert.deepEqual(override.manual, entered);
  assert.deepEqual(override.withings, withings);
  const history: HealthData = { ...data, days: [override], withings: {
    connected: true, configured: true, redirectUri: '', reconnectRequired: false, lastSyncedAt: null, error: null,
  } };
  assert.equal(seriesFor(history, 7, 'systolic', 'manual').average, 116);
  assert.equal(seriesFor(history, 7, 'systolic', 'withings').average, 118);
  assert.equal(seriesFor(history, 7, 'systolic').average, 116);
  assert.equal(readingSource('systolic', override), ' · Manual');
  assert.equal(readingSource('systolic', result), ' · Withings');
});

test('custom cards keep their order and search recognizes Android metric vocabulary', () => {
  const layout = initialLayout(['sleep']);
  assert.equal(layout.primary, 'mainSleepMinutes');
  layout.panels.today = ['sleepEfficiency', 'sleepMinutes'];
  assert.deepEqual(panelKeys('today', { ...data, layout }), layout.panels.today);
  assert.ok(matchingMetrics('SpO2').includes('oxygenPercent'));
  assert.ok(matchingMetrics('Vo2 max').includes('vo2Max'));
  assert.ok(matchingMetrics('calories burned').includes('totalCalories'));
  assert.ok(matchingMetrics('workouts').includes('workoutCount'));
});

test('default Today highlights respect the different scope requirements for readiness and steps', () => {
  assert.deepEqual(panelKeys('today', data).slice(0, 3), ['steps', 'estimatedReadiness', 'mainSleepMinutes']);
  assert.equal(panelKeys('today', { ...data, grants: ['metrics'] }).includes('estimatedReadiness'), false);
  assert.equal(panelKeys('today', { ...data, grants: ['sleep'] }).includes('steps'), false);
});

test('recent workouts default to Today on old layouts and pin independently of Workout count', () => {
  const layout = initialLayout(data.grants);
  layout.panels.today = ['workoutCount'];
  assert.ok(hasWorkoutWidget('today', layout));
  delete layout.workoutViews;
  assert.ok(hasWorkoutWidget('today', { ...layout, workoutViews: null }));
  const sleep = setWorkoutWidget(layout, 'sleep', true);
  assert.deepEqual(sleep.workoutViews, ['today', 'sleep']);
  const health = setWorkoutWidget(setWorkoutWidget(sleep, 'health', true), 'today', false);
  assert.deepEqual(health.workoutViews, ['sleep', 'health']);
  assert.equal(hasWorkoutWidget('fitness', health), false);
  assert.deepEqual(panelKeys('today', { ...data, layout: health }), ['workoutCount']);
  const hidden = setWorkoutWidget(layout, 'today', false);
  assert.deepEqual(hidden.workoutViews, []);
  assert.equal(hasWorkoutWidget('today', hidden), false);
});

test('recent workouts list the latest three through the anchor, but summarize the whole trailing week', () => {
  const run = { type: 'RUNNING', isRun: true, startMinute: 400, activeSeconds: 300 };
  const days = [
    { date: '2026-02-28', workouts: [run, { ...run, startMinute: 900 }] },
    { date: '2026-03-02', workouts: [run] },
    { date: '2026-02-22', workouts: [run] },
    { date: '2026-02-23', workouts: [run] },
    { date: '2026-03-01', workouts: [run] },
  ];
  const { latest, week } = recentWorkouts(days, '2026-03-01');
  assert.deepEqual(latest.map(w => [w.date, w.startMinute]), [
    ['2026-03-01', 400], ['2026-02-28', 900], ['2026-02-28', 400],
  ]);
  assert.equal(week.workoutCount, 4);
  assert.equal(week.workoutMinutes, 20);
  assert.equal(recentWorkouts(days, '2026-03-15').latest[0]?.date, '2026-03-02');
  assert.deepEqual(recentWorkouts(days, '2026-02-21').latest, []);
});

test('a goal can be exceeded, missed, or unknown, and date paging crosses year boundaries', () => {
  assert.equal(goalProgress(13200, 10000), 132);
  assert.equal(goalProgress(0, 10000), 0);
  assert.equal(goalProgress(null, 10000), null);
  assert.equal(goalProgress(10000, 0), null);
  assert.equal(offsetDate('2026-01-01', -1), '2025-12-31');
});

test('distance goal edits use the selected unit without rounding the saved meters on unit changes', () => {
  const layout = initialLayout(data.grants);
  layout.primary = 'distanceMeters';
  layout.target = 5000;
  const metric = goalInput(layout);
  assert.equal(metric.unit, 'km');
  assert.equal(metric.value, 5);
  assert.equal(metric.toTarget(2.75), 2750);
  layout.workoutMiles = true;
  const imperial = goalInput(layout);
  assert.equal(imperial.unit, 'mi');
  assert.equal(imperial.value, 3.107);
  assert.equal(layout.target, 5000);
  layout.target = imperial.toTarget(2.5);
  layout.workoutMiles = false;
  assert.equal(goalInput(layout).value, 4.023);
  assert.equal(layout.target, 4023.36);
});

test('distance goal bounds follow meters in both systems and other goals remain whole numbers', () => {
  const layout = initialLayout(data.grants);
  const steps = goalInput({ ...layout, workoutMiles: true });
  assert.equal(steps.unit, 'steps');
  assert.equal(steps.step, 1);
  assert.equal(steps.toTarget(7500), 7500);
  layout.primary = 'distanceMeters';
  for (const workoutMiles of [false, true]) {
    layout.workoutMiles = workoutMiles;
    const goal = goalInput({ ...layout, target: 1_000_000 });
    assert.equal(goal.step, 'any');
    assert.ok(goal.value <= goal.max);
    assert.equal(goal.toTarget(goal.max), 1_000_000);
    assert.ok(goalInput({ ...layout, target: 1_000_000.01 }).value > goal.max);
    assert.ok(goalInput({ ...layout, target: 0 }).value < goal.min);
  }
});

test('reported score bands honor their boundaries, and missing scores are never computed', () => {
  assert.deepEqual([29, 30, 64, 65].map(n => scoreBand('readiness', n)), ['Low', 'Moderate', 'Moderate', 'High']);
  assert.deepEqual([59, 60, 79, 80, 89, 90].map(n => scoreBand('sleepScore', n)),
    ['Poor', 'Fair', 'Fair', 'Good', 'Good', 'Excellent']);
  const logs = { ...data, androidDays: [{ date: data.today, values: { readiness: 0 } }] };
  const days = chartDays(logs, initialLayout(data.grants));
  assert.equal(days.at(-1)?.readiness, 0);
  assert.equal(days.at(-1)?.sleepScore, undefined);
  assert.equal(days.at(-2)?.readiness, undefined);
});

test('only interior wake episodes longer than five minutes count as interruptions', () => {
  assert.deepEqual(sleepInterruptions([
    { type: 'AWAKE', start: 0, end: 9 }, { type: 'LIGHT', start: 9, end: 15 },
    { type: 'AWAKE', start: 15, end: 20 }, { type: 'DEEP', start: 20, end: 41 },
    { type: 'AWAKE', start: 41, end: 50 }, { type: 'REM', start: 50, end: 70 },
    { type: 'AWAKE', start: 70, end: 77 },
  ]), { count: 1, minutes: 9 });
  assert.equal(sleepInterruptions(null), null);
});
