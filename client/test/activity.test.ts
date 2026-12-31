import assert from 'node:assert/strict';
import { test } from 'node:test';
import { activeEnergyShare, activeHours, activityWeek, timeInZones } from '../src/activity.ts';

const date = '2026-01-02';

test('only hours inside the configured window count, starting at exactly 250 steps', () => {
  const result = activeHours([300, 250, 0, null, 249, 260, 500], 1, 6);
  assert.deepEqual(result.hours, [true, false, null, false, true]);
  assert.equal(result.count, 2);
  assert.equal(result.missing, 1);
  assert.equal(result.values.length, 24);
  assert.equal(result.values[6], 500);
  assert.equal(result.values[7], null);
});

test('missing hours are not inactive hours, including at the end of the day', () => {
  assert.equal(activeHours([900, null], 1, 24).count, null);
  assert.equal(activeHours(undefined, 0, 24).missing, 24);
  assert.equal(activeHours([0], 0, 24).count, 0);
  const steps = Array(24).fill(null);
  steps[23] = 251;
  assert.equal(activeHours(steps, 23, 24).count, 1);
});

test('zone durations are not earned minutes and personal ranges match by type, not array order', () => {
  const zones = timeInZones({
    date, activeZoneMinutes: 120, moderateMinutes: 0, vigorousMinutes: 12.5,
    heartZones: [
      { heartRateZoneType: 'VIGOROUS', minBeatsPerMinute: 140, maxBeatsPerMinute: 164 },
      { heartRateZoneType: 'LIGHT', minBeatsPerMinute: 40, maxBeatsPerMinute: 104 },
    ],
  });
  assert.deepEqual(zones.map(zone => [zone.label, zone.minutes, zone.range?.minBeatsPerMinute]), [
    ['Light', null, 40], ['Moderate', 0, undefined], ['Vigorous', 12.5, 140], ['Peak', null, undefined],
  ]);
});

test('the selected date ends a rolling week of already weighted minutes with independent coverage per metric', () => {
  const result = activityWeek([
    { date: '2026-01-03', activeZoneMinutes: 99 },
    { date, activeZoneMinutes: 100, vigorousMinutes: 50, activeMinutes: 45, steps: 2200 },
    { date: '2025-12-26', activeZoneMinutes: 88 },
    { date: '2025-12-27', activeZoneMinutes: 60, peakMinutes: 30, steps: 0 },
    { date: '2025-12-31', activeZoneMinutes: 0, activeMinutes: null },
  ], date);
  assert.equal(result.week[0]?.date, '2025-12-27');
  assert.equal(result.week.at(-1)?.date, date);
  assert.deepEqual(result.activeZoneMinutes, { count: 3, total: 160 });
  assert.deepEqual(result.activeMinutes, { count: 1, total: 45 });
  assert.deepEqual(result.steps, { count: 2, total: 2200 });
  assert.deepEqual(result.distanceMeters, { count: 0, total: null });
  assert.equal(activityWeek([{ date, activeMinutes: 70 }], date).activeZoneMinutes.total, null);
});

test('active calories are a share of the supplied total, never an addition to it', () => {
  assert.equal(activeEnergyShare({ date, activeCalories: 300, totalCalories: 1200 }), .25);
  assert.equal(activeEnergyShare({ date, activeCalories: 0, totalCalories: 1200 }), 0);
  assert.equal(activeEnergyShare({ date, activeCalories: 300 }), null);
  assert.equal(activeEnergyShare({ date, activeCalories: 0, totalCalories: 0 }), null);
  assert.equal(activeEnergyShare({ date, activeCalories: 1400, totalCalories: 1200 }), null);
});
