import { offsetDate } from './dashboard.ts';
import { reading, type Day, type WithingsReading } from './health.ts';

type Measurement = { date: string; at: string; value: string };
export type WithingsSeries = { selected: Measurement[]; history: Measurement[] };

export function withingsReadings(days: Day[], date: string) {
  const start = offsetDate(date, -30);
  // The server assigns the calendar day. Daily metric fields may contain manual overrides.
  const groups = days.filter(day => day.date >= start && day.date <= date)
    .flatMap(day => (day.withings ?? []).map(group => ({ ...group, date: day.date })))
    .sort((a, b) => b.date.localeCompare(a.date) || Date.parse(b.at) - Date.parse(a.at));

  function series(format: (group: WithingsReading) => string | null): WithingsSeries {
    const selected: Measurement[] = [];
    const history: Measurement[] = [];
    for (const group of groups) {
      const value = format(group);
      if (value == null) continue;
      const rows = group.date === date ? selected : history;
      rows.push({ date: group.date, at: group.at, value });
    }
    return { selected, history };
  }

  const mass = (key: 'boneMassKg' | 'bodyWaterKg') =>
    series(group => Number.isFinite(group[key]) ? reading(key, group[key]) : null);
  return {
    pressure: series(({ systolic, diastolic }) => Number.isFinite(systolic) && Number.isFinite(diastolic)
      ? `${systolic}/${diastolic} mmHg` : null),
    boneMass: mass('boneMassKg'),
    bodyWater: mass('bodyWaterKg'),
  };
}
