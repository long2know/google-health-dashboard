import { hourlyValues, timeInZones } from './activity.ts';
import { hasMetric, initialLayout, offsetDate } from './dashboard.ts';
import { dateLabel, hasBodyTrend, metrics, reading, seriesFor, type Day, type HealthData, type Metric } from './health.ts';

const vitals: Metric[] = ['restingBpm', 'hrvMs', 'oxygenPercent', 'respiratoryRate', 'skinTemperatureDelta'];
const weekday = new Intl.DateTimeFormat('en-US', { weekday: 'narrow', timeZone: 'UTC' });

function recorded(value?: number | null): value is number {
  return value != null && Number.isFinite(value);
}

function personalRange(data: HealthData, metric: Metric) {
  if (!vitals.includes(metric)) return null;
  const start = offsetDate(data.today, -30);
  const values = data.days.filter(day => day.date >= start && day.date < data.today)
    .map(day => day[metric]).filter(recorded);
  if (values.length < 7) return null;
  return { low: Math.min(...values), high: Math.max(...values), count: values.length };
}

function dailyTarget(data: HealthData, metric: Metric) {
  const layout = data.layout ?? initialLayout(data.grants);
  const goal = metric === layout.primary ? layout.target : metric === 'mainSleepMinutes' ? layout.sleepTarget :
    metric === 'foodCalories' ? layout.foodTarget : null;
  return recorded(goal) && goal > 0 ? goal : null;
}

function heartBands(day?: Day) {
  return timeInZones(day).flatMap(({ label, range }) => {
    const low = range?.minBeatsPerMinute;
    const high = range?.maxBeatsPerMinute;
    return recorded(low) && recorded(high) && low >= 0 && low <= high ? [{ label, low, high }] : [];
  });
}

function fitnessLabel(level?: string | null) {
  const name = level?.trim().replace(/^CARDIO_FITNESS_LEVEL_/i, '').replaceAll('_', ' ').toLowerCase();
  if (!name || name === 'unspecified' || name === 'unknown') return null;
  return name.charAt(0).toUpperCase() + name.slice(1);
}

export function metricTileData(metric: Metric, data: HealthData) {
  const config = metrics[metric];
  if (!hasMetric(metric, data.grants, data)) return null;

  const day = data.days.find(d => d.date === data.today);
  const value = day?.[metric];
  const format = (amount: number) => reading(metric, amount, data.layout?.workoutMiles);
  const hourly = metric === 'averageBpm';
  const long = hasBodyTrend(metric) || metric === 'vo2Max';
  const series = hourly ? { dates: [], values: hourlyValues(day?.hourlyBpm), trend: null } : seriesFor(data, long ? 90 : 7, metric);
  const trend = series.trend?.lines.some(line => line.length > 1) ? series.trend : null;
  let values = series.values.map(v => recorded(v) ? v : null);
  let axis = hourly ? ['12 AM', '12 PM', '12 AM'] : long ?
    [0, 44, 89].map(index => dateLabel(series.dates[index]!)) :
    series.dates.map(date => weekday.format(new Date(date)));
  const range = personalRange(data, metric);
  let target = dailyTarget(data, metric);
  if (metric === 'weeklyCardio') {
    const weekdayIndex = (new Date(data.today).getUTCDay() + 6) % 7;
    values = [...values.slice(6 - weekdayIndex), ...Array(6 - weekdayIndex).fill(null)];
    axis = ['M', 'T', 'W', 'T', 'F', 'S', 'S'];
    target = day?.weekGoal ? 100 : null;
  }
  const zones = hourly ? heartBands(day) : [];
  const count = values.filter(recorded).length;
  const coverage = `${count} of ${values.length} ${hourly ? 'hours' : 'days'}`;
  let label = metric === 'vo2Max' ? 'VO₂ max' : metric === 'oxygenPercent' ? 'Blood oxygen (SpO₂)' : config.label;
  let amount = recorded(value) ? format(value) : null;
  let chip = coverage;
  let caption = '';
  let detail = `${coverage} recorded through ${dateLabel(data.today)}.`;

  if (metric === 'weeklyCardio') {
    const total = day?.weekLoad;
    const goal = day?.weekGoal;
    amount = total == null ? null : goal ? `${Math.round(100 * total / goal)}%` : `${total}`;
    chip = total == null ? 'No load data' : !goal ? 'No target' : total >= goal ? 'Goal reached' : `${goal - total} left`;
    caption = total != null && goal ? `Est. · ${total} of ${goal}` : 'Estimated load';
    detail = `Estimated since Monday. Target: ${data.layout?.weeklyCardioTarget ? 'your weekly goal' : 'four-week baseline'}.`;
  } else if (hourly) {
    const low = day?.minBpm;
    const high = day?.maxBpm;
    if (recorded(low) && recorded(high) && low <= high) {
      label = 'Heart rate';
      amount = `${Math.round(low)}–${Math.round(high)} bpm`;
      if (recorded(value)) chip = `Avg ${format(value)}`;
    }
    if (recorded(value)) {
      const average = Math.round(value);
      const matches = zones.filter(z => average >= z.low && average <= z.high);
      if (matches.length === 1) chip = `Avg ${average} · ${matches[0]!.label}`;
    }
    detail = `Hourly averages · ${coverage} recorded. ` +
      zones.map(z => `${z.label}: ${z.low}–${z.high} bpm.`).join(' ');
  } else if (range) {
    if (recorded(value)) {
      chip = value < range.low ? 'Below personal range' : value > range.high ? 'Above personal range' : 'In range';
    }
    caption = `Local 30d · ${Number(range.low.toFixed(1))}–${format(range.high)}`;
    detail = `Local personal range: ${format(range.low)} to ${format(range.high)}. ` +
      `Minimum and maximum of ${range.count} recorded days in the previous 30 days (at least 7 required). Not a clinical range.`;
  } else if (target != null) {
    if (recorded(value)) {
      const left = target - value;
      chip = left > 0 ? `${format(left)} left` : metric === 'foodCalories' && left < 0 ?
        `${format(-left)} over` : 'Goal reached';
    }
    detail = `Goal: ${format(target)}. ${detail}`;
  } else if (metric === 'vo2Max' && recorded(value)) {
    chip = fitnessLabel(day?.cardioFitnessLevel) ?? coverage;
  }
  if (trend) {
    caption = `${trend.window}-day trend`;
    detail += ` Gray: daily readings. Blue: trailing ${trend.window}-day average.`;
  }

  const active = metric === 'weeklyCardio' ? (new Date(data.today).getUTCDay() + 6) % 7 : values.length - 1;
  return { label, amount, values, trend, axis, range, target, zones, chip, caption, detail, active, bar: config.chart === 'bar' };
}
