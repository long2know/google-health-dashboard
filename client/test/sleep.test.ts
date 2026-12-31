import assert from 'node:assert/strict';
import { test } from 'node:test';
import { sampleSleep, sleepClock, sleepSchedule, sleepSummary, sleepTimeAt, sleepTimeline, stageBreakdown } from '../src/sleep.ts';

test('sleep cards prefer entered scores, distinguish local estimates and compare only completed main sleep', () => {
  const date = '2026-01-01';
  const day = { date, ...sampleSleep(date, 480, 4), sleepIndex: 81 };
  assert.deepEqual(sleepSummary({ ...day, sleepScore: 0 }, 480), {
    score: { metric: 'sleepScore', value: 0 }, minutes: day.mainSleepMinutes, goalMet: false,
  });
  assert.deepEqual(sleepSummary({ ...day, sleepScore: null }, day.mainSleepMinutes), {
    score: { metric: 'sleepIndex', value: 81 }, minutes: day.mainSleepMinutes, goalMet: true,
  });
  assert.deepEqual(sleepSummary({ date, sleepMinutes: 500 }, 480), { score: null, minutes: 500, goalMet: null });
  assert.equal(sleepSummary(day).goalMet, null);
  for (const flags of [{ nap: true }, { processing: true }]) {
    const sleepSession = { ...day.sleepSession, ...flags };
    assert.equal(sleepSummary({ ...day, sleepSession }, 480).goalMet, null);
  }
});

test('stage shares use time in bed, preserve zero and keep classic sleep separate', () => {
  const example = sampleSleep('2026-01-01', 250, 4);
  const night = {
    ...example, timeInBedMinutes: 200, mainSleepMinutes: 180, awakeMinutes: 20,
    lightMinutes: 150, remMinutes: 0, deepMinutes: null,
  };
  assert.deepEqual(stageBreakdown(night), [
    { type: 'AWAKE', minutes: 20, percent: 10 },
    { type: 'REM', minutes: 0, percent: 0 },
    { type: 'LIGHT', minutes: 150, percent: 75 },
    { type: 'DEEP', minutes: null, percent: null },
  ]);
  const classic = { ...example.sleepSession, classic: true, restlessMinutes: 5, stages: null };
  const rows = stageBreakdown({ ...night, sleepSession: classic, timeInBedMinutes: null });
  assert.deepEqual(rows, [
    { type: 'AWAKE', minutes: 20, percent: null },
    { type: 'RESTLESS', minutes: 5, percent: null },
    { type: 'ASLEEP', minutes: 180, percent: null },
  ]);
});

test('timeline joins only adjacent bands and never infers restlessness from awakenings or gaps', () => {
  const { sleepSession } = sampleSleep('2026-01-01', 160, 0);
  const night = {
    timeInBedMinutes: 60, awakeMinutes: 5, lightMinutes: 20, deepMinutes: 25,
    sleepSession: {
      ...sleepSession,
      stages: [
        { type: 'LIGHT' as const, start: 0, end: 20 },
        { type: 'AWAKE' as const, start: 20, end: 25 },
        { type: 'DEEP' as const, start: 30, end: 55 },
      ],
    },
  };
  const timeline = sleepTimeline(night)!;
  assert.equal(timeline.length, 60);
  assert.deepEqual(timeline.rows.map(row => row.type), ['AWAKE', 'LIGHT', 'DEEP']);
  assert.deepEqual(timeline.bands.map(b => [b.from, b.to]), [[null, 0], [1, null], [null, null]]);
  assert.equal(sleepTimeline({ ...night, sleepSession: { ...sleepSession, stages: null } }), null);
  const classic = { ...sleepSession, classic: true, stages: null };
  assert.deepEqual(stageBreakdown({ sleepSession: classic }).map(row => row.type), ['AWAKE', 'ASLEEP']);
  const recorded = { ...night.sleepSession, restlessMinutes: 0 };
  assert.deepEqual(stageBreakdown({ ...night, sleepSession: recorded })[1], { type: 'RESTLESS', minutes: 0, percent: 0 });
});

test('timeline labels cross midnight but do not guess intermediate clock times across an offset change', () => {
  const night = { bedtime: '2026-03-07T22:15:00', wakeTime: '2026-03-08T05:45:00', nap: false };
  assert.equal(sleepClock(sleepTimeAt(night, 450, 225)!), '2:00 AM');
  assert.equal(sleepTimeAt(night, 390, 195), null);
  assert.equal(sleepTimeAt(night, 390, 390), night.wakeTime);
  assert.equal(sleepTimeAt({ ...night, bedtime: null }, 450, 225), null);
});

test('brief awakenings overlay the stage timeline without replacing a stage or adding to its totals', () => {
  const night = sampleSleep('2026-02-01', 430, 2);
  const recorded = sleepTimeline(night)!;
  const overlay = sleepTimeline({ ...night, sleepSession: {
    ...night.sleepSession, shortAwakenings: [{ type: 'SHORT_AWAKE', start: 20, end: 21.5 }],
  } })!;
  assert.deepEqual(overlay.rows[1], { type: 'SHORT_AWAKE', minutes: 1.5, percent: null });
  assert.deepEqual(overlay.rows.filter(row => row.type !== 'SHORT_AWAKE'), recorded.rows);
  assert.equal(overlay.bands.length, recorded.bands.length);
  assert.equal(overlay.length, recorded.length);
});

test('schedule aligns local clock times across midnight and leaves gaps for missing nights and naps', () => {
  const dates = ['2026-03-08', '2026-03-09', '2026-03-10', '2026-03-11'];
  const { sleepSession } = sampleSleep('2026-03-08', 420, 0);
  const schedule = sleepSchedule([
    { date: '2026-03-09', sleepSession: { ...sleepSession, bedtime: '2026-03-09T01:00:00', wakeTime: '2026-03-09T05:00:00' } },
    { date: '2026-03-08', sleepSession: { ...sleepSession, bedtime: '2026-03-07T23:00:00', wakeTime: '2026-03-08T07:00:00' } },
    { date: '2026-03-11', sleepSession: { ...sleepSession, nap: true } },
  ], dates);
  assert.deepEqual(schedule.map(n => n.bar), [
    { left: '0%', width: '100%' }, { left: '25%', width: '50%' }, null, null,
  ]);
  assert.equal(sleepClock(schedule[0]!.bedtime!), '11:00 PM');
  assert.equal(sleepClock('2026-01-01T00:05:00'), '12:05 AM');
  assert.equal(sleepClock('2026-01-01T12:05:00'), '12:05 PM');
});

test('preview stages span the main session without counting the afternoon nap twice', () => {
  const day = sampleSleep('2026-01-01', 480, 89);
  assert.equal(day.sleepMinutes, day.mainSleepMinutes + day.otherSleeps![0]!.minutes);
  assert.equal(day.sleepSession.bedtime.slice(0, 10), '2025-12-31');
  assert.equal(day.sleepSession.wakeTime.slice(0, 10), '2026-01-01');
  let elapsed = 0;
  for (const stage of day.sleepSession.stages) {
    assert.equal(stage.start, elapsed);
    assert.ok(stage.end > stage.start);
    elapsed = stage.end;
  }
  assert.equal(elapsed, day.timeInBedMinutes);
  for (const row of stageBreakdown(day)) {
    const matching = day.sleepSession.stages.filter(s => s.type === row.type);
    assert.equal(matching.reduce((sum, s) => sum + (s.end - s.start), 0), row.minutes);
  }
});
