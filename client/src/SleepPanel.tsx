import { useState } from 'react';
import { dateLabel, datesEndingOn, reading, type Day } from './health.ts';
import { sleepClock, sleepInterruptions, sleepSchedule, stageBreakdown, stageLabels, type SleepBand, type SleepStage } from './sleep.ts';
import { offsetDate } from './dashboard.ts';
import './sleep.css';

function minutes(value: number | null | undefined) {
  if (value == null) return '—';
  return value > 0 && value < 1 ? '<1 min' : `${Math.round(value)} min`;
}

function duration(value: number | null | undefined) {
  return value != null && value >= 60 ? reading('sleepMinutes', value) : minutes(value);
}

function Clock({ local }: { local?: string | null }) {
  return local ? <time dateTime={local}>{sleepClock(local)}</time> : <>—</>;
}

function Timeline({ day, stages, rows }: { day: Day; stages: SleepBand[]; rows: ReturnType<typeof stageBreakdown> }) {
  const [cursor, setCursor] = useState<number | null>(null);
  const length = Math.max(day.timeInBedMinutes ?? 0, stages.at(-1)!.end);
  const x = (minute: number) => `${100 * minute / length}%`;
  const y = (type: SleepStage) => (rows.findIndex(r => r.type === type) + .5) * 40;
  const at = cursor ?? 0;
  const active = stages.find(s => s.start <= at && (at < s.end || (at === length && s.end === length)));
  const detail = active ? `${stageLabels[active.type]} · ${minutes(active.end - active.start)}` : 'No stage recorded';
  return (
    <div className="sleep-graph">
      <div className="sleep-labels" aria-hidden="true">
        {rows.map(({ type }) => <span key={type}>{stageLabels[type]}</span>)}
      </div>
      <div className="sleep-plot">
        <svg aria-hidden="true" width="100%" height={40 * rows.length}>
          {rows.map(({ type }) => (
            <line key={type} x2="100%" y1={y(type)} y2={y(type)} stroke="var(--grid)" strokeDasharray="3 4" />
          ))}
          {stages.map(({ type, start, end }, i) => {
            const previous = stages[i - 1];
            return (
              <g key={start} data-sleep-stage={type}>
                {previous?.end === start && (
                  <line x1={x(start)} x2={x(start)} y1={y(previous.type)} y2={y(type)}
                    stroke="var(--stage-color)" strokeWidth="2" opacity=".55" />
                )}
                <rect x={x(start)} y={y(type) - 9} width={x(end - start)} height="18" rx="4" fill="var(--stage-color)" />
              </g>
            );
          })}
          {cursor != null && <line x1={x(cursor)} x2={x(cursor)} y2="100%" stroke="var(--ink)" />}
        </svg>
        <input type="range" min={0} max={length} step={.5} value={at} aria-label="Explore sleep stages"
          aria-valuetext={`${minutes(at)} after bedtime: ${detail}`}
          onChange={event => setCursor(event.currentTarget.valueAsNumber)}
          onFocus={() => setCursor(at)} onBlur={() => setCursor(null)} onPointerLeave={() => setCursor(null)}
          onPointerMove={event => {
            const bounds = event.currentTarget.getBoundingClientRect();
            setCursor(Math.min(length, Math.max(0, (event.clientX - bounds.left) * length / bounds.width)));
          }} />
        {cursor != null && (
          <span className="sleep-tooltip" aria-hidden="true" style={{ left: `clamp(68px, ${x(cursor)}, 100% - 68px)` }}>
            <strong>{detail}</strong>{minutes(cursor)} after bedtime
          </span>
        )}
      </div>
      <div className="sleep-axis" aria-hidden="true">
        <span><Clock local={day.sleepSession?.bedtime} /></span>
        <span><Clock local={day.sleepSession?.wakeTime} /></span>
      </div>
    </div>
  );
}

function Stages({ day, days }: { day: Day; days: Day[] }) {
  const session = day.sleepSession;
  const rows = stageBreakdown(day);
  const interruptions = sleepInterruptions(session?.stages);
  const prior = days.filter(d => d.date >= offsetDate(day.date, -30) && d.date < day.date
    && d.sleepSession?.classic === session?.classic && !d.sleepSession?.nap);
  function average(type: SleepStage) {
    const samples = prior.flatMap(d => stageBreakdown(d).find(row => row.type === type)?.minutes ?? []);
    return samples.length ? samples.reduce((sum, n) => sum + n, 0) / samples.length : null;
  }
  const hasMinutes = rows.some(r => r.minutes != null);
  return (
    <div>
      <h3>{session?.classic ? 'Classic sleep' : 'Sleep stages'}</h3>
      {session?.classic && <p>Classic tracking distinguishes asleep, restless and awake time, not REM, light or deep sleep.</p>}
      {session?.processing && <p>Google Health is still processing this session.</p>}
      {session?.stages?.length ? (
        <Timeline key={day.date} day={day} stages={session.stages} rows={rows} />
      ) : !session?.processing && <p>No stage timeline was recorded for this {session?.nap ? 'nap' : 'session'}.</p>}
      {hasMinutes && (
        <>
          <dl className="sleep-breakdown">
            {rows.map(({ type, minutes: value, percent }) => (
              <div key={type} data-sleep-stage={type}>
                <dt>{stageLabels[type]}</dt>
                <dd>{minutes(value)}{percent != null && <span>{percent}%</span>}</dd>
                {!session?.nap && <dd className="stage-baseline">30-day avg {minutes(average(type))}</dd>}
              </div>
            ))}
          </dl>
          {rows.some(r => r.percent != null) && <p>Percentages are shares of time in bed.</p>}
          {interruptions && <p>Awake intervals over 5 minutes within this session: <strong>{interruptions.count}</strong>
            {' '}({minutes(interruptions.minutes)}). Excludes settling in and final wake-up.</p>}
        </>
      )}
    </div>
  );
}

export function SleepPanel({ days, date }: { days: Day[]; date: string }) {
  const day = days.find(d => d.date === date);
  const session = day?.sleepSession;
  const detailed = session != null || day?.mainSleepMinutes != null;
  const schedule = sleepSchedule(days, datesEndingOn(date, 7));
  const shown = detailed ? day?.mainSleepMinutes : day?.sleepMinutes;
  const others = day?.otherSleeps;

  return (
    <section className="sleep-panel" aria-label="Sleep details">
      <div className="sleep-heading">
        <div>
          <h2>Sleep details</h2>
          <p>{dateLabel(date, { weekday: 'long', month: 'short', day: 'numeric' })}
            {detailed && (session?.nap ? ' · Nap' : ' · Main session')}</p>
        </div>
        {shown != null && <div className="sleep-duration"><strong>{duration(shown)}</strong> {detailed ? 'asleep' : 'total'}</div>}
      </div>
      {day && detailed && (
        <dl className="sleep-facts">
          <div><dt>Bedtime</dt><dd><Clock local={session?.bedtime} /></dd></div>
          <div><dt>Wake-up</dt><dd><Clock local={session?.wakeTime} /></dd></div>
          <div><dt>Time in bed</dt><dd>{duration(day.timeInBedMinutes)}</dd></div>
          <div><dt>Time to fall asleep</dt><dd>{minutes(day.timeToSleepMinutes)}</dd></div>
          <div><dt>Sleep efficiency</dt><dd>{day.sleepEfficiency == null ? '—' : reading('sleepEfficiency', day.sleepEfficiency)}</dd></div>
        </dl>
      )}
      <div className="sleep-layout">
        {day && detailed ? <Stages day={day} days={days} /> : (
          <p>{day?.sleepMinutes == null
            ? 'No sleep recorded for this date.'
            : 'Only the daily total is available. Sync to check for session details.'}</p>
        )}
        {schedule.some(n => n.wakeTime) && (
          <div className="sleep-schedule">
            <h3>Sleep schedule</h3>
            <p>Bedtime to wake-up · Local times</p>
            <ol>
              {schedule.map(night => (
                <li key={night.date} aria-current={night.date === date ? 'date' : undefined}>
                  <time dateTime={night.date}>{dateLabel(night.date, { weekday: 'short' })}</time>
                  <span><Clock local={night.bedtime} /></span>
                  <span aria-hidden="true" className="sleep-track">{night.bar && <i style={night.bar} />}</span>
                  <span><Clock local={night.wakeTime} /></span>
                </li>
              ))}
            </ol>
          </div>
        )}
      </div>
      {!!others?.length && (
        <div className="sleep-others">
          <h3>Naps &amp; other sleep</h3>
          <ul>
            {others.map((other, i) => (
              <li key={`${other.wakeTime}-${i}`}>
                <strong>{other.nap ? 'Nap' : 'Other session'}</strong>
                <span><Clock local={other.bedtime} /> – <Clock local={other.wakeTime} /></span>
                <strong>{duration(other.minutes)}</strong>
              </li>
            ))}
          </ul>
          <p>Total recorded sleep: <strong>{duration(day?.sleepMinutes)}</strong></p>
        </div>
      )}
    </section>
  );
}
