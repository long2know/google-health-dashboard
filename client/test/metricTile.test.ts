import assert from 'node:assert/strict';
import { test } from 'node:test';
import { chartDays, initialLayout, offsetDate } from '../src/dashboard.ts';
import type { Day, HealthData } from '../src/health.ts';
import { metricTileData } from '../src/metricTile.ts';

const today = '2026-01-05';
const data: HealthData = { today, timeZone: 'America/New_York', grants: ['metrics', 'activity', 'sleep', 'nutrition'], days: [] };
const day = (offset: number, readings: Omit<Day, 'date'>): Day => ({ date: offsetDate(today, offset), ...readings });

test('weekly cardio shows this calendar week only, with no assumed values on future or unrecorded days', () => {
  const layout = { ...initialLayout(data.grants), weeklyCardioTarget: 200 };
  const input = { ...data, today: offsetDate(today, 3), layout, days: [
    day(-1, { estimatedCardioLoad: 55 }), day(0, { estimatedCardioLoad: 0 }),
    day(2, { estimatedCardioLoad: 49.7, cardioLoad: 60 }), day(3, { estimatedCardioLoad: 1.3 }),
  ] };
  const days = chartDays(input, layout);
  const tile = metricTileData('weeklyCardio', { ...input, days })!;
  assert.equal(tile.amount, '26%');
  assert.equal(tile.chip, '149 left');
  assert.equal(tile.active, 3);
  assert.deepEqual(tile.values, [0, null, 25, 26, null, null, null]);
  assert.equal(metricTileData('weeklyCardio', { ...input, days, grants: ['activity'] }), null);
  const noTarget = metricTileData('weeklyCardio', { ...input, days: chartDays(input, initialLayout(data.grants)) })!;
  assert.equal(noTarget.amount, '51');
  assert.equal(noTarget.chip, 'No target');
});

test('personal ranges use seven or more readings in the prior 30 calendar days, not the selected day or future', () => {
  const days = [
    day(-31, { hrvMs: 999 }), day(-30, { hrvMs: 17 }), day(-8, { hrvMs: null }),
    ...[21, 22, 20, 23, 25, 19].map((hrvMs, i) => day(i - 6, { hrvMs })),
    day(0, { hrvMs: 29 }), day(1, { hrvMs: 10 }),
  ];
  const tile = metricTileData('hrvMs', { ...data, days })!;
  assert.deepEqual(tile.range, { low: 17, high: 25, count: 7 });
  assert.equal(tile.chip, 'Above personal range');
  assert.equal(metricTileData('hrvMs', { ...data, days: days.slice(2) })?.range, null);
  assert.equal(metricTileData('restingBpm', { ...data, days })?.range, null);
});

test('heart rate keeps the daily extrema separate from sparse hourly averages and uses only the recorded zones', () => {
  const pulse = day(0, {
    averageBpm: 84, minBpm: 55, maxBpm: 169, hourlyBpm: [78, null, 92],
    heartZones: [
      { heartRateZoneType: 'MODERATE', minBeatsPerMinute: 80, maxBeatsPerMinute: 100 },
      { heartRateZoneType: 'PEAK', minBeatsPerMinute: 190, maxBeatsPerMinute: 150 },
    ],
  });
  const tile = metricTileData('averageBpm', { ...data, days: [pulse] })!;
  assert.equal(tile.amount, '55–169 bpm');
  assert.deepEqual(tile.values, [78, null, 92, ...Array(21).fill(null)]);
  assert.deepEqual(tile.zones, [{ label: 'Moderate', low: 80, high: 100 }]);
  assert.equal(tile.chip, 'Avg 84 · Moderate');
  const partial = metricTileData('averageBpm', { ...data, days: [{ ...pulse, heartZones: null, minBpm: null }] })!;
  assert.equal(partial.amount, '84 bpm');
  assert.deepEqual(partial.zones, []);
  assert.equal(metricTileData('averageBpm', { ...data, days: [pulse], grants: [] }), null);
});

test('only applicable goals produce remaining amounts; missing readings are not zero', () => {
  const layout = { ...initialLayout(data.grants), foodTarget: 1800, target: 8500, sleepTarget: 450 };
  const days = [day(-2, { steps: 500 }), day(0, { steps: 0, foodCalories: 2000, activeZoneMinutes: 2, mainSleepMinutes: 451 })];
  const actual = { ...data, days, layout };
  const steps = metricTileData('steps', actual)!;
  assert.deepEqual(steps.values, [null, null, null, null, 500, null, 0]);
  assert.equal(steps.chip, '8,500 left');
  assert.equal(metricTileData('steps', { ...actual, days: [day(-1, { steps: 0 })] })?.chip, '1 of 7 days');
  assert.equal(metricTileData('activeZoneMinutes', actual)?.target, null);
  assert.equal(metricTileData('mainSleepMinutes', actual)?.chip, 'Goal reached');
  assert.equal(metricTileData('foodCalories', actual)?.chip, '200 kcal over');
});

test('distance tiles calculate progress in meters before formatting the reading, goal and remainder', () => {
  const layout = { ...initialLayout(data.grants), primary: 'distanceMeters' as const, target: 5000, workoutMiles: true };
  const days = [day(-2, { distanceMeters: 0 }), day(0, { distanceMeters: 3000 })];
  const tile = metricTileData('distanceMeters', { ...data, layout, days })!;
  assert.deepEqual(tile.values.slice(-3), [0, null, 3000]);
  assert.equal(tile.target, 5000);
  assert.equal(tile.amount, '1.86 mi');
  assert.equal(tile.chip, '1.24 mi left');
  assert.match(tile.detail, /^Goal: 3\.11 mi\./);
  const metric = metricTileData('distanceMeters', { ...data, days, layout: { ...layout, workoutMiles: false } })!;
  assert.equal(metric.amount, '3 km');
  assert.equal(metric.chip, '2 km left');
});

test('90-day trends retain gaps and never carry an old measurement or infer a VO₂ fitness level', () => {
  const days = [
    day(-90, { weightKg: 82 }), day(-89, { weightKg: 80 }), day(-2, { weightKg: 79 }),
    day(-1, { vo2Max: 41, cardioFitnessLevel: 'GOOD' }), day(0, { vo2Max: 42 }),
  ];
  const weight = metricTileData('weightKg', { ...data, days })!;
  assert.equal(weight.values.length, 90);
  assert.equal(weight.values[0], 80);
  assert.deepEqual(weight.values.slice(-3), [79, null, null]);
  assert.equal(weight.amount, null);
  assert.equal(weight.axis.at(-1), 'Jan 5');
  assert.equal(metricTileData('vo2Max', { ...data, days })?.chip, '2 of 90 days');
  const cardioFitnessLevel = 'VERY_GOOD';
  assert.equal(metricTileData('vo2Max', { ...data, days: [day(0, { cardioFitnessLevel, vo2Max: 42 })] })?.chip, 'Very good');
  assert.equal(metricTileData('vo2Max', { ...data, days: [day(0, { cardioFitnessLevel })] })?.chip, '0 of 90 days');
});

test('a body composition card distinguishes the latest measurement from the smoothed line', () => {
  const source = { ...data, layout: { ...initialLayout(data.grants), workoutMiles: true },
    days: [day(-4, { boneMassKg: 3 }), day(-2, { boneMassKg: 3.2 }), day(0, { boneMassKg: 3.1 })] };
  const tile = metricTileData('boneMassKg', source)!;
  assert.equal(tile.amount, '6.83 lb');
  assert.deepEqual(tile.values.slice(-5), [3, null, 3.2, null, 3.1]);
  assert.equal(tile.trend?.values.at(-3), 3.1);
  assert.equal(tile.trend?.lines.length, 1);
  assert.equal(metricTileData('boneMassKg', { ...source, layout: { ...source.layout, bodyTrendDays: 0 } })?.trend, null);
});
