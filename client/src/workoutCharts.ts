import { clockLabel, type EndurainActivity, type Workout, type WorkoutSample } from './exercise.ts';
import type { Day } from './health.ts';
import { elapsedLabel, mileMeters, workoutDistance } from './workoutFormat.ts';

type Reading = number | null | undefined;
const finite = (n: Reading): n is number => n != null && Number.isFinite(n);
const nonnegative = (n: Reading): n is number => finite(n) && n >= 0;
const positive = (n: Reading): n is number => finite(n) && n > 0;

const zoneStyles = [
  { color: 'var(--distance)', dash: '0.1 22' },
  { color: 'var(--activity)', dash: '0.1 14' },
  { color: 'var(--zone)', dash: '0.1 9' },
  { color: 'var(--heart)', dash: '0.1 6' },
  { color: 'var(--hrv)', dash: '0.1 4' },
];

interface Bounds {
  min: number;
  max: number;
  exclusive?: 'min' | 'max';
}

function bounds(min: number, max: number): Bounds | null {
  return nonnegative(min) && finite(max) && max > min ? { min, max } : null;
}

function endurainBounds(range: string | null): Bounds | null {
  const text = range?.trim() ?? '';
  const pair = /^(\d{1,3})\s*[-–]\s*(\d{1,3})$/.exec(text);
  if (pair) return bounds(Number(pair[1]), Number(pair[2]));
  const below = /^<\s*(\d{1,3})$/.exec(text);
  if (below) return { min: -Infinity, max: Number(below[1]), exclusive: 'max' };
  const above = /^(?:>\s*(\d{1,3})|(\d{1,3})\s*\+)$/.exec(text);
  return above ? { min: Number(above[1] ?? above[2]), max: Infinity, exclusive: above[1] ? 'min' : undefined } : null;
}

function zoneDuration(seconds: number) {
  if (seconds < 1) return 'less than 1 second';
  const minutes = Math.floor(Math.round(seconds) / 60);
  const rest = Math.round(seconds) % 60;
  return [minutes && `${minutes} minute${minutes === 1 ? '' : 's'}`, rest && `${rest} second${rest === 1 ? '' : 's'}`]
    .filter(Boolean).join(' ');
}

function zoneStatement(zones: { name: string; seconds: number | null }[], numbered: boolean) {
  const known = zones.filter(z => z.seconds != null);
  const active = known.filter(z => z.name !== 'Light');
  const focus = active.length ? active : known;
  const name = (zone: string) => numbered ? zone : `the ${zone.toLowerCase()} zone`;
  const spent = focus.flatMap(z => z.seconds ? [`${zoneDuration(z.seconds)} in ${name(z.name)}`] : []);
  const zero = focus.filter(z => z.seconds === 0).map(z => z.name);
  const sentences = [];
  if (spent.length) sentences.push(`You spent ${new Intl.ListFormat('en-US').format(spent)}.`);
  if (zero.length) {
    const or = new Intl.ListFormat('en-US', { type: 'disjunction' });
    const list = numbered ? or.format(zero) : zero.length === 1 ? name(zero[0]!)
      : `${or.format(zero.map(z => z.toLowerCase()))} zones`;
    sentences.push(`You didn't spend any time in ${list}.`);
  }
  return sentences.join(' ');
}

export function workoutClock(startMinute: number, seconds = 0) {
  if (!Number.isInteger(startMinute) || startMinute < 0 || startMinute >= 1440) return null;
  const minute = (startMinute + Math.floor(seconds / 60)) % 1440;
  const hour = Math.floor(minute / 60);
  return `${hour % 12 || 12}:${String(minute % 60).padStart(2, '0')} ${hour < 12 ? 'AM' : 'PM'}`;
}

export function workoutHeart(workout: Pick<Workout, 'startMinute' | 'startTime' | 'averageBpm' |
  'lightSeconds' | 'moderateSeconds' | 'vigorousSeconds' | 'peakSeconds'>,
  ranges?: Day['heartZones'], activity?: Pick<EndurainActivity, 'zones' | 'averageBpm'>) {
  const recorded = activity?.zones?.filter(zone => zoneStyles[zone.number - 1]);
  const times = [workout.lightSeconds, workout.moderateSeconds, workout.vigorousSeconds, workout.peakSeconds];
  const zones = recorded?.length
    ? recorded.map(({ number, range, seconds }) => {
      const limits = endurainBounds(range);
      return {
        name: `Zone ${number}`, bounds: limits, range: limits ? range : null,
        seconds: nonnegative(seconds) ? seconds : null, ...zoneStyles[number - 1]!,
      };
    })
    : ['Light', 'Moderate', 'Vigorous', 'Peak'].map((name, i) => {
      const range = ranges?.find(r => r?.heartRateZoneType === name.toUpperCase());
      const limits = range && bounds(range.minBeatsPerMinute, range.maxBeatsPerMinute);
      const seconds = times[i];
      return {
        name, bounds: limits, range: limits ? `${limits.min}–${limits.max}` : null,
        seconds: nonnegative(seconds) ? seconds : null, ...zoneStyles[i]!,
      };
    });
  // startMinute is the workout's local clock; the exact instant supplies only the missing seconds.
  const offset = workout.startTime ? new Date(workout.startTime).getUTCSeconds() || 0 : 0;
  return {
    zones, source: recorded?.length ? 'Endurain' : 'Google Health',
    averageBpm: [activity?.averageBpm, workout.averageBpm].find(positive),
    statement: zoneStatement(zones, !!recorded?.length),
    clock: (seconds: number) => workoutClock(workout.startMinute, offset + seconds),
  };
}

export type WorkoutHeart = ReturnType<typeof workoutHeart>;

function zoneAxis(zones: WorkoutHeart['zones'], low: number, high: number) {
  const bands = zones.flatMap(zone => zone.bounds ? [{ ...zone, ...zone.bounds }] : [])
    .sort((a, b) => a.min - b.min);
  if (!bands.length || bands.some((z, i) => i > 0 && z.min < bands[i - 1]!.max)) return null;

  const limits = bands.flatMap((zone, i) => {
    if (!finite(zone.min) && zone.max === bands[i + 1]?.min) return [];
    return [{ zone, bpm: finite(zone.min) ? zone.min : zone.max }];
  });
  const min = Math.min(low, ...limits.map(g => g.bpm));
  const max = Math.max(high, ...limits.map(g => g.bpm));
  const pad = Math.max(1, (max - min) * .05);
  const y = (value: number) => +(100 * (max + pad - value) / (max - min + 2 * pad)).toFixed(3);
  // Allow a line of text between close labels without moving the boundaries.
  const spacing = 9;
  let previous = 100 + spacing;
  const guides = limits.map(({ zone, bpm }, i) => {
    const labelY = Math.min(previous - spacing, Math.max(y(bpm), (limits.length - i - 1) * spacing));
    previous = labelY;
    return { zone, bpm, labelY };
  });

  // Adjacent whole-bpm ranges change color at the next reported lower bound.
  const intervals = bands.map((zone, i) => {
    const next = bands[i + 1]?.min;
    const end = zone.exclusive !== 'max' && next === zone.max + 1 ? next : zone.max;
    return { zone, end };
  }).reverse();
  const zoneAt = (bpm: number) => intervals.find(({ zone, end }) =>
    (bpm > zone.min || (bpm === zone.min && zone.exclusive !== 'min')) &&
    (bpm < end || (bpm === zone.max && zone.exclusive !== 'max')))?.zone;

  // Hard stops in plot coordinates color crossings without reconnecting gaps or changing samples.
  const cuts = [...new Set(intervals.flatMap(({ zone, end }) => [zone.min, end]))]
    .filter(value => value > min - pad && value < max + pad).sort((a, b) => a - b);
  const edges = [min - pad, ...cuts, max + pad];
  const stops = edges.slice(1).flatMap((end, i) => {
    const start = edges[i]!;
    const color = zoneAt((start + end) / 2)?.color ?? 'var(--muted)';
    return [start, end].map(value => ({ offset: 100 - y(value), color }));
  });
  return { bands, guides, zoneAt, stops, y };
}

interface Channel {
  name: string;
  unit: string;
  color: string;
  read: (sample: WorkoutSample) => Reading;
  decimal?: boolean;
  kind?: 'range' | 'pace' | 'heart';
}

function channels(miles: boolean): Channel[] {
  const meters = miles ? mileMeters : 1000;
  return [
    { name: 'Heart rate', unit: 'bpm', color: 'var(--heart)', kind: 'heart', read: s => positive(s.bpm) ? s.bpm : null },
    { name: 'Elevation', unit: miles ? 'ft' : 'm', color: 'var(--activity)', kind: 'range',
      read: s => finite(s.elevationMeters) ? s.elevationMeters / (miles ? .3048 : 1) : null },
    { name: 'Speed', unit: miles ? 'mph' : 'km/h', color: 'var(--distance)', decimal: true,
      read: s => nonnegative(s.speedMps) ? s.speedMps * 3600 / meters : null },
    { name: 'Pace', unit: miles ? 'min/mi' : 'min/km', color: 'var(--teal)', kind: 'pace',
      read: s => finite(s.speedMps) && s.speedMps > 0 ? meters / s.speedMps : null },
    { name: 'Cadence', unit: 'per min', color: 'var(--sleep)', read: s => nonnegative(s.cadence) ? s.cadence : null },
    { name: 'Power', unit: 'W', color: 'var(--zone)', read: s => nonnegative(s.powerWatts) ? s.powerWatts : null },
    { name: 'Temperature', unit: miles ? '°F' : '°C', color: 'var(--hrv)', kind: 'range', decimal: true,
      read: s => miles && finite(s.temperatureCelsius) ? s.temperatureCelsius * 1.8 + 32 : s.temperatureCelsius },
  ];
}

const metrics = channels(false);
export function hasWorkoutCharts(samples: WorkoutSample[]) {
  return samples.some(s => nonnegative(s.seconds) && metrics.some(metric => finite(metric.read(s))));
}

interface Point {
  sample: WorkoutSample;
  x: number;
  gap: boolean;
}

function plot(channel: Channel, points: Point[], heart?: WorkoutHeart) {
  let low = Infinity, high = -Infinity, sum = 0, count = 0;
  const values = points.map(({ sample }) => {
    const value = channel.read(sample);
    if (!finite(value)) return null;
    low = Math.min(low, value);
    high = Math.max(high, value);
    sum += value;
    count++;
    return value;
  });
  if (!count) return null;

  const pace = channel.kind === 'pace';
  const format = pace ? clockLabel : (value: number) => value.toFixed(channel.decimal ? 1 : 0);
  const summary = count === 1 ? `1 reading · ${format(low)}`
    : pace ? `Fastest ${format(low)} · Slowest ${format(high)}`
    : channel.kind === 'range' ? `Low ${format(low)} · High ${format(high)}`
    : `Avg ${format(sum / count)} · Max ${format(high)}`;
  const history = channel.kind === 'heart' && heart ? {
    average: format(heart.averageBpm ?? sum / count), statement: heart.statement, axis: zoneAxis(heart.zones, low, high),
  } : null;

  const raw = Math.max((high - low) / 4, channel.decimal ? .1 : 1);
  const scale = 10 ** Math.floor(Math.log10(raw));
  const step = ([1, 2, 5].find(n => n * scale >= raw) ?? 10) * scale;
  const bottom = Math.floor(low / step) - (low === high ? 1 : 0);
  const first = channel.kind === 'range' ? bottom : Math.max(0, bottom);
  const intervals = Math.max(2, Math.ceil(high / step) - first);
  // A faster pace is a smaller number of seconds, so it goes at the top.
  const y = history?.axis?.y ?? ((value: number) => {
    const percent = 100 * (value / step - first) / intervals;
    return +(pace ? percent : 100 - percent).toFixed(3);
  });
  const ticks = Array.from({ length: intervals + 1 }, (_, i) => {
    const value = (first + i) * step;
    return { y: y(value), label: format(value) };
  });

  let line = '', area = '', dots = '', start = 0;
  values.forEach((value, i) => {
    if (value == null) return;
    const { x, gap } = points[i]!;
    const begin = gap || values[i - 1] == null;
    const end = points[i + 1]?.gap || values[i + 1] == null;
    const xy = `${x},${y(value)}`;
    if (begin && end) {
      dots += `M${xy}h0`;
      return;
    }
    if (begin) start = x;
    const segment = `${begin ? 'M' : 'L'}${xy}`;
    line += segment;
    area += segment + (end ? `V100H${start}Z` : '');
  });
  return { name: channel.name, unit: channel.unit, color: channel.color, summary, history, values, format, ticks, y, line, area, dots };
}

export function workoutPlots(samples: WorkoutSample[], miles: boolean, byDistance = false, heart?: WorkoutHeart) {
  const ordered = samples.filter(s => nonnegative(s.seconds)).sort((a, b) => a.seconds - b.seconds);
  const measured = ordered.filter((s): s is WorkoutSample & { distanceMeters: number } => nonnegative(s.distanceMeters));
  const total = measured.at(-1)?.distanceMeters ?? 0;
  const canDistance = measured.length > 1 && total > measured[0]!.distanceMeters &&
    measured.every((s, i) => !i || s.distanceMeters >= measured[i - 1]!.distanceMeters) && hasWorkoutCharts(measured);
  const distance = byDistance && canDistance;
  const distanceLabel = (value: number) => total < (miles ? mileMeters : 1000) / 10
    ? `${+(value / (miles ? .3048 : 1)).toFixed(1)} ${miles ? 'ft' : 'm'}` : workoutDistance(value, miles)!;
  const position = (s: WorkoutSample) => [elapsedLabel(s.seconds),
    nonnegative(s.distanceMeters) ? distanceLabel(s.distanceMeters) : null].filter(Boolean).join(' · ');

  // Break across unusually long pauses even if the recorder omitted those samples entirely.
  const deltas = ordered.slice(1).map((s, i) => s.seconds - ordered[i]!.seconds).filter(n => n > 0).sort((a, b) => a - b);
  const gapLimit = Math.max(10, 4 * (deltas[Math.floor((deltas.length - 1) / 2)] ?? 0));
  const extent = distance ? total : ordered.at(-1)?.seconds ?? 0;
  const points: Point[] = [];
  ordered.forEach((sample, i) => {
    const value = distance ? sample.distanceMeters : sample.seconds;
    if (!nonnegative(value)) return;
    const prev = ordered[i - 1];
    const gap = !prev || sample.seconds - prev.seconds > gapLimit || (distance && !nonnegative(prev.distanceMeters));
    points.push({ sample, gap, x: extent ? +(100 * value / extent).toFixed(3) : 50 });
  });
  const steps = !extent ? 0 : distance || extent >= 4 ? 4 : extent >= 2 ? 2 : 1;
  const ticks = Array.from({ length: steps + 1 }, (_, i) => {
    const x = steps ? 100 * i / steps : 50;
    const value = extent * x / 100;
    return { x, label: distance ? distanceLabel(value) : elapsedLabel(value),
      clock: !distance && heart && (extent === 0 || extent >= 60) ? heart.clock(value) : null };
  });
  if (distance && heart && heart.averageBpm == null) {
    const pulse = ordered.map(s => s.bpm).filter(positive);
    if (pulse.length) heart = { ...heart, averageBpm: pulse.reduce((sum, bpm) => sum + bpm, 0) / pulse.length };
  }
  const plots = channels(miles).map(channel => plot(channel, points, heart)).filter(chart => chart != null);
  return { points, plots, ticks, canDistance, distance, position };
}

// Samples need not be evenly spaced on either axis.
export function nearestWorkoutPoint(points: Point[], percent: number) {
  let lo = 0, hi = points.length - 1;
  while (lo < hi) {
    const mid = Math.floor((lo + hi) / 2);
    if (points[mid]!.x < percent) lo = mid + 1;
    else hi = mid;
  }
  return lo > 0 && percent - points[lo - 1]!.x < points[lo]!.x - percent ? lo - 1 : lo;
}
