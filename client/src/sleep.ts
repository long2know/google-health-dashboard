import type { Day } from './health.ts';

export const stageLabels = {
  AWAKE: 'Awake', REM: 'REM', LIGHT: 'Light', DEEP: 'Deep', RESTLESS: 'Restless', ASLEEP: 'Asleep',
  SHORT_AWAKE: 'Brief awakenings',
} as const;
export type SleepStage = keyof typeof stageLabels;
export type SleepBand = { type: SleepStage; start: number; end: number };

type SleepTimes = { bedtime: string | null; wakeTime: string; nap: boolean };

export interface SleepDetails {
  sleepSession?: (SleepTimes & {
    classic: boolean;
    processing: boolean;
    restlessMinutes: number | null;
    stages: SleepBand[] | null;
    shortAwakenings?: SleepBand[] | null;
  }) | null;
  otherSleeps?: (SleepTimes & { minutes: number | null })[] | null;
}

export function sleepSummary(day: Day, sleepTarget?: number) {
  const session = day.sleepSession;
  const score = day.sleepScore != null ? { metric: 'sleepScore' as const, value: day.sleepScore }
    : day.sleepIndex != null ? { metric: 'sleepIndex' as const, value: day.sleepIndex } : null;
  const minutes = session || day.mainSleepMinutes != null ? day.mainSleepMinutes : day.sleepMinutes;
  const goalMet = !session?.nap && !session?.processing && day.mainSleepMinutes != null
    && sleepTarget != null && sleepTarget > 0 ? day.mainSleepMinutes >= sleepTarget : null;
  return { score, minutes: minutes ?? null, goalMet };
}

type StageReadings = Pick<Day, 'sleepSession' | 'timeInBedMinutes' | 'mainSleepMinutes' | 'awakeMinutes'
  | 'remMinutes' | 'lightMinutes' | 'deepMinutes'>;

export function stageBreakdown(day: StageReadings) {
  const session = day.sleepSession;
  const inBed = day.timeInBedMinutes;
  const recorded = (type: SleepStage) => session?.stages?.some(s => s.type === type);
  const stages: [SleepStage, number | null | undefined][] = [['AWAKE', day.awakeMinutes]];
  if (session?.restlessMinutes != null || recorded('RESTLESS')) stages.push(['RESTLESS', session?.restlessMinutes]);
  const staged = !session?.classic || recorded('REM') || recorded('LIGHT') || recorded('DEEP');
  if (staged) stages.push(['REM', day.remMinutes], ['LIGHT', day.lightMinutes], ['DEEP', day.deepMinutes]);
  if (!staged || recorded('ASLEEP')) stages.push(['ASLEEP', day.mainSleepMinutes]);
  return stages.map(([type, minutes]) => ({
    type,
    minutes: minutes ?? null,
    percent: inBed != null && inBed > 0 && minutes != null && minutes <= inBed ? Math.round(100 * minutes / inBed) : null,
  }));
}

export function sleepTimeline(day: StageReadings) {
  const stages = day.sleepSession?.stages;
  if (!stages?.length) return null;
  const length = Math.max(day.timeInBedMinutes ?? 0, stages.at(-1)!.end);
  const rows = stageBreakdown(day).filter(row => row.minutes != null || stages.some(s => s.type === row.type));
  const brief = day.sleepSession?.shortAwakenings?.filter(s => s.start >= 0 && s.end > s.start && s.end <= length) ?? [];
  if (brief.length) rows.splice(rows[0]?.type === 'AWAKE' ? 1 : 0, 0, {
    type: 'SHORT_AWAKE', minutes: brief.reduce((sum, s) => sum + s.end - s.start, 0), percent: null,
  });
  const rowOf = (band: SleepBand) => rows.findIndex(row => row.type === band.type);
  const bands = stages.map((band, i) => {
    const previous = stages[i - 1];
    const next = stages[i + 1];
    return {
      ...band, row: rowOf(band),
      from: previous?.end === band.start ? rowOf(previous) : null,
      to: next?.start === band.end ? rowOf(next) : null,
    };
  });
  return { length, rows, bands, brief };
}

export function sleepInterruptions(stages?: SleepBand[] | null) {
  if (!stages?.length) return null;
  const asleep = (band: SleepBand) => band.type !== 'AWAKE' && band.type !== 'RESTLESS';
  const first = stages.find(asleep);
  const last = stages.filter(asleep).at(-1);
  if (!first || !last) return null;
  const waking = stages.filter(b => b.type === 'AWAKE' && b.start >= first.end && b.end <= last.start && b.end - b.start > 5);
  return { count: waking.length, minutes: waking.reduce((sum, band) => sum + band.end - band.start, 0) };
}

// The API supplies device-local wall times, not instants to convert to the browser's time zone.
export function sleepClock(local: string) {
  const hours = Number(local.slice(11, 13));
  return `${hours % 12 || 12}:${local.slice(14, 16)} ${hours < 12 ? 'AM' : 'PM'}`;
}

export function sleepTimeAt({ bedtime, wakeTime }: SleepTimes, length: number, minute: number) {
  if (minute === 0) return bedtime;
  if (minute === length) return wakeTime;
  if (!bedtime) return null;
  const start = Date.parse(`${bedtime}Z`);
  const end = Date.parse(`${wakeTime}Z`);
  // Elapsed and wall-clock time can differ across an offset change. Only the endpoints are known then.
  if (!(start < end) || Math.abs((end - start) / 60_000 - length) >= 1) return null;
  return new Date(start + (end - start) * minute / length).toISOString().slice(0, 19);
}

export function sleepSchedule(days: (SleepDetails & { date: string })[], dates: string[]) {
  const byDate = new Map(days.map(day => [day.date, day.sleepSession]));
  const nights = dates.map(date => {
    const session = byDate.get(date);
    if (!session || session.nap) return { date };
    const { bedtime, wakeTime } = session;
    const midnight = Date.parse(`${date}T00:00:00Z`);
    const start = bedtime ? Date.parse(`${bedtime}Z`) - midnight : NaN;
    const end = Date.parse(`${wakeTime}Z`) - midnight;
    return { date, bedtime, wakeTime, window: start < end ? { start, end } : null };
  });
  const windows = nights.flatMap(n => n.window ?? []);
  const min = Math.min(...windows.map(w => w.start));
  const max = Math.max(...windows.map(w => w.end));
  return nights.map(n => ({
    date: n.date, bedtime: n.bedtime, wakeTime: n.wakeTime,
    bar: n.window ? {
      left: `${100 * (n.window.start - min) / (max - min)}%`,
      width: `${100 * (n.window.end - n.window.start) / (max - min)}%`,
    } : null,
  }));
}

export function sampleSleep(date: string, minutes: number, index: number) {
  const nap = index % 5 === 4 && minutes > 180 ? 20 + index % 11 : 0;
  const mainSleepMinutes = minutes - nap;
  const timeToSleepMinutes = 6 + (index * 7) % 18;
  const awakeMinutes = timeToSleepMinutes + 18 + (index * 13) % 29;
  const timeInBedMinutes = mainSleepMinutes + awakeMinutes;
  const remMinutes = Math.round(mainSleepMinutes * (.21 + .03 * Math.sin(index)));
  const deepMinutes = Math.round(mainSleepMinutes * (.17 + .04 * Math.cos(index * .9)));
  const lightMinutes = mainSleepMinutes - remMinutes - deepMinutes;
  const wake = 365 + (index * 37) % 95;
  const local = (minute: number) => new Date(Date.parse(`${date}T00:00:00Z`) + minute * 60_000).toISOString().slice(0, 19);

  const stages: SleepBand[] = [{ type: 'AWAKE', start: 0, end: timeToSleepMinutes }];
  const totals = { LIGHT: lightMinutes, DEEP: deepMinutes, REM: remMinutes, AWAKE: awakeMinutes - timeToSleepMinutes };
  const allocated = { LIGHT: 0, DEEP: 0, REM: 0, AWAKE: 0 };
  function add(type: keyof typeof totals, cumulativePercent: number) {
    const next = Math.round(totals[type] * cumulativePercent / 100);
    const start = stages.at(-1)!.end;
    const end = start + next - allocated[type];
    if (end > start) stages.push({ type, start, end });
    allocated[type] = next;
  }
  // Four fictional cycles, with more deep sleep early and longer REM periods later.
  for (const [light, deep, rem, awake] of [[22, 46, 14, 12], [48, 78, 34, 46], [74, 95, 64, 75], [100, 100, 100, 100]] as const) {
    add('LIGHT', light - 8);
    add('DEEP', deep);
    add('LIGHT', light);
    add('REM', rem);
    add('AWAKE', awake);
  }

  return {
    sleepMinutes: minutes, mainSleepMinutes, timeInBedMinutes, timeToSleepMinutes, awakeMinutes,
    remMinutes, lightMinutes, deepMinutes, sleepEfficiency: 100 * mainSleepMinutes / timeInBedMinutes,
    sleepSession: {
      bedtime: local(wake - timeInBedMinutes), wakeTime: local(wake), nap: false,
      classic: false, processing: false, restlessMinutes: null, stages,
    },
    otherSleeps: nap ? [{ bedtime: local(855), wakeTime: local(855 + nap), nap: true, minutes: nap }] : null,
  };
}
