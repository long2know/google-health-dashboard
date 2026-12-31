import { useState } from 'react';
import { WeatherMoon20Filled } from '@fluentui/react-icons';
import { dateLabel, datesEndingOn, metrics, reading, type Day } from './health.ts';
import {
  sleepClock, sleepInterruptions, sleepSchedule, sleepSummary, sleepTimeAt, sleepTimeline, stageBreakdown, stageLabels,
  type SleepStage,
} from './sleep.ts';
import { offsetDate, scoreBand } from './dashboard.ts';
import './sleep.css';

interface SleepProps {
  days: Day[];
  date: string;
  sleepTarget?: number;
}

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

function Timeline({ session, timeline }: {
  session: NonNullable<Day['sleepSession']>;
  timeline: NonNullable<ReturnType<typeof sleepTimeline>>;
}) {
  const [cursor, setCursor] = useState<number | null>(null);
  const { length, rows, bands, brief } = timeline;
  const x = (minute: number) => `${100 * minute / length}%`;
  const at = cursor ?? 0;
  const active = bands.find(s => s.start <= at && (at < s.end || (at === length && s.end === length)));
  const briefAt = brief.find(band => band.start <= at && at < band.end);
  const detail = briefAt ? `Brief awakening · ${minutes(briefAt.end - briefAt.start)}` :
    active ? `${stageLabels[active.type]} · ${minutes(active.end - active.start)}` : 'No stage recorded';
  const elapsed = `${minutes(at)} ${session.bedtime ? 'after bedtime' : 'into session'}`;
  const local = sleepTimeAt(session, length, at);
  const midpoint = sleepTimeAt(session, length, length / 2);
  return (
    <fieldset className="sleep-graph" aria-label="Sleep stage timeline">
      <div className="sleep-plot">
        {rows.map(({ type, minutes: value }, row) => (
          <div className="sleep-lane" key={type} data-sleep-stage={type} style={{ gridRow: row + 1 }}>
            <span>{type === 'AWAKE' ? 'Total awake' : type === 'RESTLESS' ? 'Restlessness' : stageLabels[type]}
              {' · '}{duration(value)}</span>
            <div className="sleep-channel" aria-hidden="true">
              {type === 'SHORT_AWAKE' && brief.map(band => (
                <i key={band.start} style={{ left: x(band.start), width: x(band.end - band.start) }} />
              ))}
              {bands.filter(band => band.row === row).map(({ start, end, from, to }) => (
                <i key={start} style={{
                  left: x(start), width: x(end - start),
                  borderTopLeftRadius: from != null && from <= row ? 0 : undefined,
                  borderBottomLeftRadius: from != null && from >= row ? 0 : undefined,
                  borderTopRightRadius: to != null && to <= row ? 0 : undefined,
                  borderBottomRightRadius: to != null && to >= row ? 0 : undefined,
                }} />
              ))}
            </div>
          </div>
        ))}
        {bands.map(({ start, from, row, type }) => from != null && from !== row && (
          <i key={start} className="sleep-transition" aria-hidden="true" data-sleep-stage={type}
            style={{ left: x(start), gridRow: `${Math.min(from, row) + 2} / span ${Math.abs(from - row)}` }} />
        ))}
        {cursor != null && <i className="sleep-cursor" aria-hidden="true" style={{ left: x(cursor) }} />}
        <input type="range" min={0} max={length} step={.5} value={at} aria-label="Explore sleep stages"
          aria-valuetext={`${local ? `${sleepClock(local)}, ` : ''}${elapsed}: ${detail}`}
          onChange={event => setCursor(event.currentTarget.valueAsNumber)}
          onFocus={() => setCursor(at)} onBlur={() => setCursor(null)} onPointerLeave={() => setCursor(null)}
          onPointerMove={event => {
            const bounds = event.currentTarget.getBoundingClientRect();
            setCursor(Math.min(length, Math.max(0, (event.clientX - bounds.left) * length / bounds.width)));
          }} />
        {cursor != null && (
          <span className="sleep-tooltip" aria-hidden="true" style={{ left: `clamp(76px, ${x(cursor)}, 100% - 76px)` }}>
            <strong>{detail}</strong>{local ? sleepClock(local) : elapsed}
          </span>
        )}
      </div>
      <div className="sleep-axis">
        <span><Clock local={session.bedtime} /></span>
        <span>{midpoint && <Clock local={midpoint} />}</span>
        <span><Clock local={session.wakeTime} /></span>
      </div>
      {!!brief.length && <p className="brief-note">Brief awakenings can overlap stages. They aren’t added to the awake total.</p>}
    </fieldset>
  );
}

export function SleepTracked({ days, date, sleepTarget }: SleepProps) {
  const day = days.find(d => d.date === date);
  if (!day) return null;
  const session = day.sleepSession;
  const { score, minutes: shown, goalMet } = sleepSummary(day, sleepTarget);
  if (!session && shown == null) return null;
  const band = score?.metric === 'sleepScore' ? scoreBand(score.metric, score.value) : null;
  const timeline = sleepTimeline(day);
  const durationBadge = session?.processing ? 'Processing' : session?.nap ? 'Nap' : shown == null ? 'No reading'
    : day.mainSleepMinutes == null ? 'Daily total' : goalMet == null ? 'Main session' : goalMet ? 'Goal met' : 'Goal not met';
  return (
    <section className="sleep-tracked" aria-label="Sleep tracked">
      <div className="sleep-tracked-layout">
        <div>
          <div className="sleep-heading">
            <div className="sleep-stamp">
              <WeatherMoon20Filled aria-hidden="true" />
              <span><time dateTime={date}>{dateLabel(date, { weekday: 'long', month: 'short', day: 'numeric' })}</time>
                {session && <>, <Clock local={session.wakeTime} /></>}</span>
            </div>
            <h2>Sleep tracked</h2>
          </div>
          <dl className="sleep-cards">
            <div>
              <dt>{metrics[score?.metric ?? 'sleepScore'].label}</dt>
              <dd className="sleep-value">{score ? reading(score.metric, score.value) : '—'}</dd>
              <dd className="sleep-badges">
                <span data-band={band}>{band ?? (score ? 'Estimate' : 'No reading')}</span>
                {band && <small>Android</small>}
              </dd>
            </div>
            <div>
              <dt>Sleep duration</dt>
              <dd className="sleep-value">{duration(shown)}</dd>
              <dd className="sleep-badges">
                <span data-goal={goalMet} title={goalMet != null ? `Sleep goal: ${duration(sleepTarget)}` : undefined}>
                  {durationBadge}
                </span>
              </dd>
            </div>
          </dl>
        </div>
        {session && timeline && <Timeline key={day.date} session={session} timeline={timeline} />}
      </div>
    </section>
  );
}

function Stages({ day, days }: { day: Day; days: Day[] }) {
  const session = day.sleepSession;
  const rows = stageBreakdown(day);
  const interruptions = sleepInterruptions(session?.stages);
  const prior = days.filter(d => d.date >= offsetDate(day.date, -30) && d.date < day.date
    && d.sleepSession?.classic === session?.classic && !d.sleepSession?.nap).map(stageBreakdown);
  function average(type: SleepStage) {
    const samples = prior.flatMap(stages => stages.find(row => row.type === type)?.minutes ?? []);
    return samples.length ? samples.reduce((sum, n) => sum + n, 0) / samples.length : null;
  }
  const hasMinutes = rows.some(r => r.minutes != null);
  return (
    <div>
      <h3>{session?.classic ? 'Classic sleep' : 'Sleep stages'}</h3>
      {session?.classic && <p>Classic tracking distinguishes asleep, restless and awake time, not REM, light or deep sleep.</p>}
      {session?.processing && <p>Google Health is still processing this session.</p>}
      {!session?.stages?.length && !session?.processing && (
        <p>No stage timeline was recorded for this {session?.nap ? 'nap' : 'session'}.</p>
      )}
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

export function SleepDetails({ days, date }: SleepProps) {
  const day = days.find(d => d.date === date);
  const session = day?.sleepSession;
  const detailed = session != null || day?.mainSleepMinutes != null;
  const schedule = sleepSchedule(days, datesEndingOn(date, 7));
  const others = day?.otherSleeps;

  return (
    <section className="sleep-panel" aria-label="Sleep details">
      <h2>Sleep details</h2>
      <p>{dateLabel(date, { weekday: 'long', month: 'short', day: 'numeric' })}
        {detailed && (session?.nap ? ' · Nap' : ' · Main session')}</p>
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
