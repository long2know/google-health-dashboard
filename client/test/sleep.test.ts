import assert from 'node:assert/strict';
import { test } from 'node:test';
import { sampleSleep, sleepClock, sleepSchedule, stageBreakdown } from '../src/sleep.ts';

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
