import { datesEndingOn, reading, scaleMetrics, type Day, type ScaleMetric, type WithingsReading } from './health.ts';

type Measurement = { date: string; at: string; value: string; source?: string; calculated?: boolean };
export type WithingsSeries = { selected: Measurement[]; history: Measurement[] };
type GroupKey = ScaleMetric | 'weightKg' | 'boneMassKg' | 'bodyWaterKg' | 'systolic' | 'diastolic';
const scaleKeys = ['heightCm', 'bodyFatPercent', ...Object.keys(scaleMetrics)] as ScaleMetric[];
const positions: Record<number, string> = { 2: 'Right arm', 3: 'Left arm', 10: 'Left leg', 11: 'Right leg', 12: 'Torso' };
const attributions: Record<number, string> = { 1: 'Unconfirmed user', 2: 'Entered in Withings', 4: 'Profile entry',
  5: 'Automatic cuff reading', 15: 'Guided scan' };

function groupValues(group: WithingsReading) {
  const values: Partial<Record<GroupKey, number>> = { ...group.details?.values };
  const calculated: GroupKey[] = [];
  const { weightKg, boneMassKg, bodyWaterKg, systolic, diastolic } = group;
  if (systolic != null && diastolic != null) {
    values.systolic = systolic;
    values.diastolic = diastolic;
  }
  if (boneMassKg != null) values.boneMassKg = boneMassKg;
  if (bodyWaterKg != null) values.bodyWaterKg = bodyWaterKg;
  if (weightKg != null && weightKg > 0) {
    values.weightKg = weightKg;
    // Derive only within a single group, before reconciling readings or applying manual edits.
    const percent = (key: ScaleMetric, kg: number | null | undefined) => {
      if (kg == null || kg < 0 || kg > weightKg || values[key] != null) return;
      values[key] = 100 * kg / weightKg;
      calculated.push(key);
    };
    percent('bodyFatPercent', values.fatMassKg);
    percent('musclePercent', values.muscleMassKg);
    percent('bonePercent', boneMassKg);
    percent('bodyWaterPercent', bodyWaterKg);
  }
  return { values, calculated };
}

export function dailyWithings(readings: Day['withings']) {
  if (!readings?.length) return;
  const daily: Partial<Record<GroupKey | 'leanMassKg', number>> = {};
  // The service orders groups by instant. Missing fields never erase a previous reading.
  for (const group of readings) {
    const { values } = groupValues(group);
    Object.assign(daily, values);
    if (values.fatFreeMassKg != null) daily.leanMassKg = values.fatFreeMassKg;
    else if (values.weightKg != null && values.bodyFatPercent != null)
      daily.leanMassKg = values.weightKg * (1 - values.bodyFatPercent / 100);
  }
  return daily;
}

export function withingsReadings(days: Day[], date: string, imperial = false) {
  const start = datesEndingOn(date, 31)[0]!;
  // The server assigns the calendar day. Daily metric fields may contain manual overrides.
  const groups = days.filter(day => day.date >= start && day.date <= date)
    .flatMap(day => (day.withings ?? []).map(group => {
      const { model, attribution, segments } = group.details ?? {};
      const source = [model, attributions[attribution ?? 0]].filter(Boolean).join(' · ');
      return { ...groupValues(group), date: day.date, at: group.at, source, segments };
    }))
    .sort((a, b) => b.date.localeCompare(a.date) || Date.parse(b.at) - Date.parse(a.at));

  function series(key: GroupKey | 'pressure'): WithingsSeries {
    const selected: Measurement[] = [];
    const history: Measurement[] = [];
    for (const { values, date: day, at, source, calculated } of groups) {
      if (key === 'pressure' ? values.systolic == null : values[key] == null) continue;
      const value = key === 'pressure' ? `${values.systolic}/${values.diastolic} mmHg` : reading(key, values[key], imperial);
      const rows = day === date ? selected : history;
      rows.push({ date: day, at, value, ...(source && { source }),
        ...(key !== 'pressure' && calculated.includes(key) && { calculated: true }) });
    }
    return { selected, history };
  }

  const segments = groups.flatMap(group => !group.segments?.length ? [] : [{
    date: group.date, at: group.at, source: group.source,
    readings: group.segments.map(({ position, metric, kg }) => ({
      region: position == null ? 'Unspecified' : positions[position] ?? `Position ${position}`,
      metric, value: reading(metric, kg, imperial),
    })),
  }]);
  return {
    pressure: series('pressure'), weight: series('weightKg'), boneMass: series('boneMassKg'), bodyWater: series('bodyWaterKg'),
    details: scaleKeys.map(key => ({ key, series: series(key) })).filter(item => item.series.selected.length || item.series.history.length),
    segments,
  };
}
