import { datesEndingOn, type Day } from './health.ts';

export const stepThreshold = 250;
export const weeklyZoneGoal = 150;

export function hourlyValues(values?: (number | null)[] | null) {
  return Array.from({ length: 24 }, (_, hour) => values?.[hour] ?? null);
}

export function activeHours(steps: Day['hourlySteps'], firstHour: number, lastHour: number) {
  const values = hourlyValues(steps);
  const hours = values.slice(firstHour, lastHour).map(value => value === null ? null : value >= stepThreshold);
  const recorded = hours.filter(hour => hour !== null);
  const count = recorded.length ? recorded.filter(Boolean).length : null;
  return { values, hours, count, missing: hours.length - recorded.length };
}

const zones = [
  ['Light', 'lightZoneMinutes'],
  ['Moderate', 'moderateMinutes'],
  ['Vigorous', 'vigorousMinutes'],
  ['Peak', 'peakMinutes'],
] as const;

export function timeInZones(day?: Day) {
  return zones.map(([label, metric]) => {
    const range = day?.heartZones?.find(zone => zone.heartRateZoneType === label.toUpperCase());
    return { label, metric, minutes: day?.[metric] ?? null, range };
  });
}

export function activityWeek(days: Day[], date: string) {
  const byDate = new Map(days.map(day => [day.date, day]));
  const week: Day[] = datesEndingOn(date, 7).map(date => byDate.get(date) ?? { date });
  function summary(metric: 'activeZoneMinutes' | 'activeMinutes' | 'steps' | 'distanceMeters') {
    const recorded = week.map(day => day[metric]).filter(value => value != null);
    return { count: recorded.length, total: recorded.length ? recorded.reduce((a, b) => a + b, 0) : null };
  }
  return {
    week,
    activeZoneMinutes: summary('activeZoneMinutes'),
    activeMinutes: summary('activeMinutes'),
    steps: summary('steps'),
    distanceMeters: summary('distanceMeters'),
  };
}

export function activeEnergyShare(day?: Day) {
  const active = day?.activeCalories;
  const total = day?.totalCalories;
  return active != null && total != null && total > 0 && active >= 0 && active <= total ? active / total : null;
}
