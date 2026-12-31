import assert from 'node:assert/strict';
import { test } from 'node:test';
import { hasWorkoutCharts, nearestWorkoutPoint, workoutHeart, workoutPlots } from '../src/workoutCharts.ts';

test('route-only and invalid samples do not create charts, but a single recorded zero is visible', () => {
  const route = [
    { seconds: 0, latitude: 1, longitude: 2, distanceMeters: 0, speedMps: null },
    { seconds: 1, distanceMeters: 5, bpm: NaN, elevationMeters: Infinity },
    { seconds: -1, powerWatts: 100 },
  ];
  assert.equal(hasWorkoutCharts(route), false);
  assert.deepEqual(workoutPlots(route, false).plots, []);
  const zero = [{ seconds: 0, powerWatts: 0, temperatureCelsius: 0 }];
  assert.equal(hasWorkoutCharts(zero), true);
  const charts = workoutPlots(zero, false);
  assert.deepEqual(charts.plots.map(p => p.name), ['Power', 'Temperature']);
  for (const plot of charts.plots) {
    assert.ok(plot.dots && !plot.line);
    assert.ok(Number.isFinite(plot.y(0)));
    assert.ok(plot.ticks.every(t => Number.isFinite(t.y)));
  }
});

test('speed includes stops but pace has a gap there, faster paces plot higher and units switch together', () => {
  const samples = [
    { seconds: 0, speedMps: 2.5, elevationMeters: 30.48, temperatureCelsius: -5 },
    { seconds: 5, speedMps: 0 },
    { seconds: 10, speedMps: 4 },
  ];
  const metric = workoutPlots(samples, false).plots;
  const speed = metric.find(p => p.name === 'Speed')!;
  const pace = metric.find(p => p.name === 'Pace')!;
  assert.deepEqual(speed.values, [9, 0, 14.4]);
  assert.deepEqual(pace.values, [400, null, 250]);
  assert.ok(!pace.line && pace.y(250) < pace.y(400));
  assert.equal(pace.summary, 'Fastest 4:10 · Slowest 6:40');
  const imperial = workoutPlots(samples, true).plots;
  assert.deepEqual(imperial.map(p => `${p.format(p.values[0]!)} ${p.unit}`),
    ['100 ft', '5.6 mph', '10:44 min/mi', '23.0 °F']);
});

test('a missing channel and a recording pause break the trace and fill without biasing the average', () => {
  const samples = [0, 1, 2, 3, 4, 100].map((seconds, i) => ({
    seconds, bpm: [120, 130, null, 140, 130, 150][i], cadence: 155,
  }));
  const [heart, cadence] = workoutPlots(samples, false).plots;
  assert.equal(heart!.summary, 'Avg 134 · Max 150');
  assert.equal(heart!.line.match(/M/g)?.length, 2);
  assert.equal(heart!.area.match(/Z/g)?.length, 2);
  assert.ok(heart!.dots);
  assert.equal(cadence!.line.match(/M/g)?.length, 1);
  assert.ok(Number.isFinite(cadence!.y(155)));
});

test('scrubbing follows actual time or distance and returns the original sample, not an array fraction', () => {
  const start = { seconds: 0, distanceMeters: 0, bpm: 120 };
  const middle = { seconds: 10, distanceMeters: 800, bpm: 130 };
  const finish = { seconds: 100, distanceMeters: 1000, bpm: 140 };
  const samples = [finish, middle, start];
  const time = workoutPlots(samples, false);
  const distance = workoutPlots(samples, false, true);
  assert.equal(time.points[nearestWorkoutPoint(time.points, 30)]!.sample, middle);
  assert.equal(distance.points[nearestWorkoutPoint(distance.points, 30)]!.sample, start);
  assert.equal(distance.points[nearestWorkoutPoint(distance.points, 85)]!.sample, middle);
  assert.equal(distance.ticks.at(-1)?.label, '1.00 km');
  assert.equal(samples[0], finish);

  const partial = workoutPlots([start, { ...middle, distanceMeters: null }, finish], false, true);
  assert.equal(partial.points.length, 2);
  assert.equal(partial.plots[0]!.line, '');
  for (const distanceMeters of [0, -1, 1100]) {
    const invalid = workoutPlots([start, { ...middle, distanceMeters }, { ...finish, distanceMeters: 0 }], false, true);
    assert.equal(invalid.distance, false);
  }
});

const personalZones = [
  { heartRateZoneType: 'VIGOROUS', minBeatsPerMinute: 127, maxBeatsPerMinute: 157 },
  { heartRateZoneType: 'PEAK', minBeatsPerMinute: 158, maxBeatsPerMinute: 198 },
  { heartRateZoneType: 'LIGHT', minBeatsPerMinute: 48, maxBeatsPerMinute: 107 },
  { heartRateZoneType: 'MODERATE', minBeatsPerMinute: 108, maxBeatsPerMinute: 127 },
];

test('heart history uses recorded average, workout zone times and local clock across midnight', () => {
  const heart = workoutHeart({
    startMinute: 23 * 60 + 57, startTime: '2026-01-02T04:57:38Z', averageBpm: 139.8,
    lightSeconds: 40, moderateSeconds: 125, vigorousSeconds: 0, peakSeconds: 0,
  }, personalZones);
  const { plots, ticks } = workoutPlots([{ seconds: 0, bpm: 58 }, { seconds: 165, bpm: 177 }], false, false, heart);
  const history = plots[0]!.history!;
  assert.equal(history.average, '140');
  assert.equal(history.statement,
    "You spent 2 minutes 5 seconds in the moderate zone. You didn't spend any time in vigorous or peak zones.");
  assert.deepEqual([ticks[0]!.clock, ticks.at(-1)!.clock], ['11:57 PM', '12:00 AM']);
  const axis = history.axis!;
  assert.deepEqual(axis.guides.map(g => g.bpm), [48, 108, 127, 158]);
  assert.deepEqual([47, 107.6, 108, 157, 158, 199].map(n => axis.zoneAt(n)?.name),
    [undefined, 'Light', 'Moderate', 'Vigorous', 'Peak', undefined]);
  assert.deepEqual(axis.stops.filter(stop => stop.offset === 100 - plots[0]!.y(127)).map(stop => stop.color),
    [axis.zoneAt(126)!.color, axis.zoneAt(127)!.color]);
});

test('matched Endurain zones keep their own labels, limits and times without filling holes from Google', () => {
  const heart = workoutHeart({ startMinute: 720, averageBpm: 142, moderateSeconds: 300 }, personalZones, {
    averageBpm: 120, zones: [
      { number: 1, range: '< 94', seconds: 0 }, { number: 2, range: '95 - 115', seconds: 1 },
      { number: 3, range: '150 - 130', seconds: 26 }, { number: 5, range: '165+', seconds: 60 },
    ],
  });
  const { history } = workoutPlots([{ seconds: 0, bpm: 81 }, { seconds: 87, bpm: 174 }], false, false, heart).plots[0]!;
  assert.equal(history!.average, '120');
  assert.equal(history!.statement,
    "You spent 1 second in Zone 2, 26 seconds in Zone 3, and 1 minute in Zone 5. You didn't spend any time in Zone 1.");
  const axis = history!.axis!;
  assert.deepEqual(axis.bands.map(b => b.name), ['Zone 1', 'Zone 2', 'Zone 5']);
  assert.deepEqual([93, 94, 95, 116, 165].map(n => axis.zoneAt(n)?.name), ['Zone 1', undefined, 'Zone 2', undefined, 'Zone 5']);
});

test('missing ranges and times are not inferred, and switching axes keeps the average of valid samples', () => {
  const heart = workoutHeart({ startMinute: 385, moderateSeconds: NaN, vigorousSeconds: -1 });
  const samples = [
    { seconds: 0, bpm: 80, distanceMeters: 0 }, { seconds: 10, bpm: 140 },
    { seconds: 20, bpm: 0 }, { seconds: 60, bpm: 100, distanceMeters: 500 },
  ];
  for (const distance of [false, true]) {
    const { plots, ticks } = workoutPlots(samples, true, distance, heart);
    assert.equal(plots[0]!.history!.average, '107');
    assert.equal(plots[0]!.history!.statement, '');
    assert.equal(plots[0]!.history!.axis, null);
    assert.equal(ticks.at(-1)!.clock, distance ? null : '6:26 AM');
  }
  assert.equal(workoutHeart({ startMinute: 0, moderateSeconds: 9, peakSeconds: null }).statement,
    'You spent 9 seconds in the moderate zone.');
});
