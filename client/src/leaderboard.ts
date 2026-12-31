import { offsetDate } from './dashboard.ts';
import { datesEndingOn, type HealthData } from './health.ts';

export interface BoardChange {
  action: 'create' | 'join' | 'rename' | 'leave';
  name?: string;
  code?: string;
}

export interface Row {
  name: string;
  steps: number | null;
  days: number;
  rank: number | null;
  you: boolean;
}

interface BoardPeriod {
  from: string;
  through: string;
  rows: Row[];
}

export interface Leaderboard {
  name: string | null;
  code: string | null;
  week: BoardPeriod;
  lastWeek: BoardPeriod;
  last7: BoardPeriod;
}

export function boardChange(action: BoardChange['action'], nickname = '', invite = ''): BoardChange {
  if (action === 'leave') return { action };
  const name = nickname.trim().normalize();
  if (name.length > 32 || !/[\p{L}\p{Nd}]/u.test(name) || /[^\p{L}\p{Nd} _'-]/u.test(name)) {
    throw new Error('Use 1–32 letters or numbers. Spaces, hyphens, underscores and apostrophes are also allowed.');
  }
  if (action !== 'join') return { action, name };
  const code = invite.trim().toUpperCase();
  if (!/^[0-9A-F]{24}$/.test(code)) throw new Error('Enter the 24-character invite code using 0–9 and A–F.');
  return { action, name, code };
}

export function localLeaderboard({ today, days, grants }: HealthData, preview: boolean): Leaderboard {
  const elapsed = (new Date(today).getUTCDay() + 6) % 7 + 1;
  const byDate = new Map(grants.includes('activity') ? days.map(day => [day.date, day.steps]) : []);
  function period(through: string, count: number): BoardPeriod {
    const dates = datesEndingOn(through, count);
    const recorded = dates.map(date => byDate.get(date)).filter((value): value is number => value != null && value >= 0);
    const steps = recorded.length ? recorded.reduce((sum, value) => sum + value, 0) : null;
    const rows: Row[] = [{ name: 'You', steps, days: recorded.length, rank: null, you: true }];
    if (preview) {
      rows.push(
        { name: 'Riley', steps: 9324 * count, days: count, rank: null, you: false },
        { name: 'Sam', steps: 6753 * count, days: count, rank: null, you: false },
      );
      rows.sort((a, b) => (b.steps ?? -1) - (a.steps ?? -1));
    }
    for (const row of rows) {
      if (row.steps != null) row.rank = rows.findIndex(other => other.steps === row.steps) + 1;
    }
    return { from: dates[0]!, through, rows };
  }
  return {
    name: null, code: null, week: period(today, elapsed),
    lastWeek: period(offsetDate(today, -elapsed), 7), last7: period(today, 7),
  };
}

export function boardRows({ from, through, rows }: BoardPeriod, expanded: boolean) {
  const length = (Date.parse(through) - Date.parse(from)) / 86_400_000 + 1;
  const ranked = rows.map((row, index) => {
    const tied = row.rank != null && (rows[index - 1]?.rank === row.rank || rows[index + 1]?.rank === row.rank);
    const coverage = row.steps == null ? 'No readings yet' : row.days < length ? `${row.days} of ${length} days · Partial`
      : `${row.days} ${row.days === 1 ? 'day' : 'days'} recorded`;
    return { ...row, tied, coverage };
  });
  if (expanded || ranked.length <= 3) return ranked;
  const visible = ranked.slice(0, 3);
  const you = ranked.find(row => row.you);
  if (you && !visible.includes(you)) visible[2] = you;
  return visible;
}
