import { clockLabel, type WorkoutSample } from './exercise.ts';
import { elapsedLabel, mileMeters, workoutDistance } from './workoutFormat.ts';

type Reading = number | null | undefined;
const finite = (n: Reading): n is number => n != null && Number.isFinite(n);
const nonnegative = (n: Reading): n is number => finite(n) && n >= 0;

interface Channel {
  name: string;
  unit: string;
  color: string;
  read: (sample: WorkoutSample) => Reading;
  decimal?: boolean;
  kind?: 'range' | 'pace';
}

function channels(miles: boolean): Channel[] {
  const meters = miles ? mileMeters : 1000;
  return [
    { name: 'Heart rate', unit: 'bpm', color: 'var(--heart)', read: s => finite(s.bpm) && s.bpm > 0 ? s.bpm : null },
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

function plot(channel: Channel, points: Point[]) {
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

  const raw = Math.max((high - low) / 4, channel.decimal ? .1 : 1);
  const scale = 10 ** Math.floor(Math.log10(raw));
  const step = ([1, 2, 5].find(n => n * scale >= raw) ?? 10) * scale;
  const bottom = Math.floor(low / step) - (low === high ? 1 : 0);
  const first = channel.kind === 'range' ? bottom : Math.max(0, bottom);
  const intervals = Math.max(2, Math.ceil(high / step) - first);
  // A faster pace is a smaller number of seconds, so it goes at the top.
  const y = (value: number) => {
    const percent = 100 * (value / step - first) / intervals;
    return +(pace ? percent : 100 - percent).toFixed(3);
  };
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
  return { name: channel.name, unit: channel.unit, color: channel.color, summary, values, format, ticks, y, line, area, dots };
}

export function workoutPlots(samples: WorkoutSample[], miles: boolean, byDistance = false) {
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
    return { x, label: distance ? distanceLabel(value) : elapsedLabel(value) };
  });
  const plots = channels(miles).map(channel => plot(channel, points)).filter(chart => chart != null);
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
