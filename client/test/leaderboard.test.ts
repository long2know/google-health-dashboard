import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { HealthData } from '../src/health.ts';
import { boardChange, boardRows, localLeaderboard } from '../src/leaderboard.ts';

const data: HealthData = {
  today: '2026-01-05', timeZone: 'America/Los_Angeles', grants: ['activity'],
  days: [
    { date: '2025-12-28', steps: 9000 },
    { date: '2025-12-29', steps: 1200 },
    { date: '2026-01-01', steps: null },
    { date: '2026-01-04', steps: 8000 },
    { date: '2026-01-05', steps: 0 },
    { date: '2026-01-06', steps: 4000 },
  ],
};

test('private totals separate Monday-to-date, last week and rolling days across a year boundary', () => {
  const { week, lastWeek, last7 } = localLeaderboard(data, false);
  assert.deepEqual(week, {
    from: data.today, through: data.today, rows: [{ name: 'You', steps: 0, days: 1, rank: 1, you: true }],
  });
  assert.deepEqual([lastWeek.from, lastWeek.through, lastWeek.rows[0]?.steps, lastWeek.rows[0]?.days],
    ['2025-12-29', '2026-01-04', 9200, 2]);
  assert.deepEqual([last7.from, last7.through, last7.rows[0]?.steps, last7.rows[0]?.days],
    ['2025-12-30', '2026-01-05', 8000, 2]);
  assert.match(boardRows(last7, false)[0]!.coverage, /2 of 7 days/);
  const sunday = localLeaderboard({ ...data, today: '2026-01-04' }, false);
  assert.deepEqual(sunday.week, lastWeek);
  assert.deepEqual(sunday.last7, sunday.week);
});

test('missing readings and missing Activity permission leave you visible but unranked', () => {
  for (const source of [{ ...data, days: [] }, { ...data, grants: [] }]) {
    const { week } = localLeaderboard(source, true);
    const you = boardRows(week, false).at(-1)!;
    assert.equal(you.you, true);
    assert.equal(you.rank, null);
    assert.equal(you.steps, null);
    assert.equal(you.days, 0);
    assert.match(you.coverage, /No readings/);
  }
});

test('preview ties share a rank, skip the next place and never create a membership', () => {
  const top = localLeaderboard(data, true).week.rows[0]!;
  const preview = localLeaderboard({ ...data, days: [{ date: data.today, steps: top.steps }] }, true);
  assert.equal(preview.code, null);
  assert.equal(preview.name, null);
  assert.deepEqual(boardRows(preview.week, false).map(row => [row.rank, row.tied]), [[1, true], [1, true], [3, false]]);
});

test('compact rankings retain your place and ties even when the other tied member is hidden', () => {
  const period = {
    from: '2026-03-02', through: '2026-03-08',
    rows: [
      { name: 'A', steps: 300, days: 7, rank: 1, you: false },
      { name: 'B', steps: 200, days: 7, rank: 2, you: false },
      { name: 'C', steps: 100, days: 6, rank: 3, you: false },
      { name: 'D', steps: 100, days: 7, rank: 3, you: true },
      { name: 'E', steps: null, days: 0, rank: null, you: false },
      { name: 'F', steps: null, days: 0, rank: null, you: false },
    ],
  };
  const short = boardRows(period, false);
  assert.deepEqual(short.map(row => row.name), ['A', 'B', 'D']);
  assert.equal(short[2]?.tied, true);
  assert.deepEqual(boardRows(period, true).map(row => row.tied), [false, false, true, true, false, false]);
});

test('only joins send a validated invite, and nickname changes cannot share an email', () => {
  const code = 'ab1234'.repeat(4);
  assert.deepEqual(boardChange('join', '  Rene\u0301  ', ` ${code} `), { action: 'join', name: 'René', code: code.toUpperCase() });
  assert.deepEqual(boardChange('create', 'A'.repeat(32), code), { action: 'create', name: 'A'.repeat(32) });
  assert.deepEqual(boardChange('rename', ' O\'Neil-7 ', code), { action: 'rename', name: 'O\'Neil-7' });
  assert.deepEqual(boardChange('leave', 'Name', code), { action: 'leave' });
  for (const value of ['', code.slice(1), `${code}1`, 'G'.repeat(24)]) {
    assert.throws(() => boardChange('join', 'Runner', value), /invite code/);
  }
  for (const value of ['  ', 'x'.repeat(33), '---', 'a@example.org', 'a\nb']) {
    assert.throws(() => boardChange('rename', value));
  }
});
