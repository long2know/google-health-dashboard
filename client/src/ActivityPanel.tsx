import { useState } from 'react';
import {
  DataBarVertical24Regular, Fire24Regular, HeartPulse24Regular, Pulse24Regular,
  Steps24Regular, Timer24Regular,
} from '@fluentui/react-icons';
import { dateLabel, reading, type Day } from './health.ts';
import {
  activeEnergyShare, activeHours, activityWeek, hourlyValues, stepThreshold, timeInZones, weeklyZoneGoal,
} from './activity.ts';
import './activity.css';

type PanelProps = { days: Day[]; date: string; firstHour: number; lastHour: number; miles?: boolean };
type Week = ReturnType<typeof activityWeek>;
const clock = (hour: number) => `${String(hour).padStart(2, '0')}:00`;
const hourCenter = (hour: number) => `${100 * (hour + .5) / 24}%`;

function HourlyChart({ values, goals }: {
  values: (number | null)[];
  goals?: { firstHour: number; hours: (boolean | null)[] };
}) {
  const [cursor, pointTo] = useState<number | null>(null);
  const recorded = values.filter(value => value !== null);
  const label = goals ? 'steps' : 'heart rate';
  if (!recorded.length) return <p className="activity-empty">No hourly {label} readings for this date.</p>;

  const min = goals ? 0 : Math.max(0, Math.floor((Math.min(...recorded) - 4) / 5) * 5);
  const max = goals ? Math.max(stepThreshold, ...recorded) : Math.ceil((Math.max(...recorded) + 4) / 5) * 5;
  const y = (value: number) => `${100 * (max - value) / (max - min)}%`;
  const focus = cursor ?? values.findIndex(value => value !== null);
  const time = `${clock(focus)}–${clock(focus + 1)}`;
  const value = values[focus];
  const detail = value == null ? 'No reading' : goals ? `${reading('steps', value)} steps` : reading('averageBpm', value);

  return (
    <div className="activity-hourly">
      <div className="activity-scale" aria-hidden="true"><span>{max.toLocaleString('en-US')}</span><span>{min}</span></div>
      <div className="activity-plot">
        {goals ? (
          <div className="activity-columns" aria-hidden="true">
            {values.map((steps, hour) => {
              const met = goals.hours[hour - goals.firstHour];
              return (
                <span key={hour} data-window={met !== undefined} data-met={met}>
                  {steps != null && <i style={{ height: `${100 * steps / max}%` }} />}
                </span>
              );
            })}
          </div>
        ) : (
          <svg aria-hidden="true" width="100%" height="100%">
            {values.map((bpm, hour) => {
              if (bpm === null) return null;
              const previous = values[hour - 1];
              return (
                <g key={hour}>
                  {previous != null && <line x1={hourCenter(hour - 1)} y1={y(previous)} x2={hourCenter(hour)}
                    y2={y(bpm)} stroke="currentColor" strokeWidth="2.5" />}
                  <circle cx={hourCenter(hour)} cy={y(bpm)} r="3" fill="currentColor" />
                </g>
              );
            })}
          </svg>
        )}
        <input type="range" min={0} max={23} value={focus} aria-label={`Explore hourly ${label}`}
          aria-valuetext={`${time}, ${detail}`} onChange={event => pointTo(event.currentTarget.valueAsNumber)}
          onFocus={() => pointTo(focus)} onBlur={() => pointTo(null)}
          onPointerLeave={event => { if (event.pointerType === 'mouse') pointTo(null); }}
          onPointerMove={event => {
            const bounds = event.currentTarget.getBoundingClientRect();
            pointTo(Math.max(0, Math.min(23, Math.floor((event.clientX - bounds.left) * 24 / bounds.width))));
          }} />
        {cursor != null && (
          <>
            <span className="activity-guide" aria-hidden="true" style={{ left: hourCenter(cursor) }} />
            <span className="activity-tip" aria-hidden="true" style={{ left: `clamp(64px, ${hourCenter(cursor)}, 100% - 64px)` }}>
              {time}<strong>{detail}</strong>
            </span>
          </>
        )}
      </div>
      <div className="activity-axis" aria-hidden="true">
        {[0, 6, 12, 18, 24].map(hour => <span key={hour}>{clock(hour)}</span>)}
      </div>
    </div>
  );
}

function Steps({ day, firstHour, lastHour, miles }: { day: Day; firstHour: number; lastHour: number; miles: boolean }) {
  const { values, hours, count, missing } = activeHours(day.hourlySteps, firstHour, lastHour);
  return (
    <section className="activity-card activity-steps">
      <div className="activity-heading">
        <h2><Steps24Regular />Hourly steps</h2>
        <strong>
          {day.steps == null ? 'No daily step total' : `${reading('steps', day.steps)} steps`}
          {day.distanceMeters != null && ` · ${reading('distanceMeters', day.distanceMeters, miles)}`}
        </strong>
      </div>
      <HourlyChart key={day.date} values={values} goals={{ firstHour, hours }} />
      <div className="activity-window">
        <div className="activity-heading">
          <strong>Active hours · {count ?? '—'} of {hours.length}</strong>
          <p>{clock(firstHour)}–{clock(lastHour)} · {stepThreshold}+ steps per hour{missing > 0 && ` · ${missing} missing`}</p>
        </div>
        <div className="activity-slots" aria-hidden="true">
          {hours.map((met, i) => <span key={i} data-met={met ?? 'missing'} />)}
        </div>
      </div>
    </section>
  );
}

function ZoneTimes({ day }: { day: Day }) {
  const zones = timeInZones(day);
  const recorded = zones.some(zone => zone.minutes != null);
  return (
    <section className="activity-card activity-zones">
      <h2><Pulse24Regular />Time in heart rate zones</h2>
      <div className="activity-distribution" aria-hidden="true">
        {zones.map(({ metric, minutes }) => minutes != null && minutes > 0 && (
          <span key={metric} data-zone={metric} style={{ flex: minutes }} />
        ))}
      </div>
      <dl>
        {zones.map(({ metric, label, minutes, range }) => (
          <div key={metric} data-zone={metric}>
            <dt>{label}
              {range && <span>{range.minBeatsPerMinute}–{range.maxBeatsPerMinute} bpm</span>}
            </dt>
            <dd>{minutes == null ? '—' : minutes > 0 && minutes < 1 ? '<1 min' : reading(metric, minutes)}</dd>
          </div>
        ))}
      </dl>
      <p>{recorded ? 'Actual time, without intensity weighting.' : 'No zone times recorded for this date.'}
        {!zones.some(zone => zone.range) && ' No personal ranges available.'}</p>
    </section>
  );
}

function ZoneProgress({ minutes, period }: { minutes: Week['activeZoneMinutes']; period: string }) {
  const { count, total } = minutes;
  return (
    <section className="activity-card activity-progress">
      <h2><Timer24Regular />Active Zone Minutes</h2>
      <div className="activity-goal">
        <div className="activity-ring">
          <svg viewBox="0 0 100 100" aria-hidden="true">
            <circle cx="50" cy="50" r="45" stroke="var(--control)" />
            {total != null && total > 0 && (
              <circle cx="50" cy="50" r="45" pathLength="100" stroke="var(--zone)" strokeLinecap="round"
                transform="rotate(-90 50 50)" strokeDasharray={`${Math.min(100, 100 * total / weeklyZoneGoal)} 100`} />
            )}
          </svg>
          <strong>{total == null ? '—' : Math.round(total).toLocaleString('en-US')}</strong>
          <span>of {weeklyZoneGoal} min</span>
        </div>
        <div><strong>7-day goal</strong><p>{period}</p><p>{count} of 7 days recorded</p></div>
      </div>
      <p>Google already counts vigorous and peak minutes twice.</p>
    </section>
  );
}

function Energy({ day }: { day: Day }) {
  const share = activeEnergyShare(day);
  return (
    <section className="activity-card activity-energy">
      <h2><Fire24Regular />Energy burned</h2>
      <dl className="activity-facts">
        <div><dt>Active</dt><dd>{day.activeCalories == null ? '—' : reading('activeCalories', day.activeCalories)}</dd></div>
        <div><dt>Total</dt><dd>{day.totalCalories == null ? '—' : reading('totalCalories', day.totalCalories)}</dd></div>
      </dl>
      {share != null && (
        <div>
          <div className="activity-share" aria-hidden="true"><span style={{ width: `${share * 100}%` }} /></div>
          <p>{Math.round(share * 100)}% from activity</p>
        </div>
      )}
      <p>Total energy includes active calories.</p>
    </section>
  );
}

function WeeklyActivity({ summary, period, miles }: { summary: Week; period: string; miles: boolean }) {
  const { week, activeMinutes, steps, distanceMeters } = summary;
  const max = Math.max(1, ...week.map(day => day.activeMinutes ?? 0));
  const total = activeMinutes.total == null ? 'No active minutes recorded' : `${reading('activeMinutes', activeMinutes.total)} active`;
  return (
    <section className="activity-card activity-week">
      <h2><DataBarVertical24Regular />Weekly activity</h2>
      <p>{period} · {total}{activeMinutes.count > 0 && activeMinutes.count < 7 && ` (${activeMinutes.count}/7 days)`}</p>
      <ol aria-label="Moderate and vigorous minutes per day">
        {week.map(({ date, activeMinutes: minutes }) => (
          <li key={date} aria-current={date === week.at(-1)!.date ? 'date' : undefined}
            title={`${dateLabel(date)} · ${reading('activeMinutes', minutes)}`}>
            <strong>{minutes == null ? '—' : minutes > 0 && minutes < 1 ? '<1' : Math.round(minutes)}</strong>
            <span aria-hidden="true">{minutes != null && <i style={{ height: `${100 * minutes / max}%` }} />}</span>
            <time dateTime={date}>{dateLabel(date, { weekday: 'short' })}</time>
          </li>
        ))}
      </ol>
      <dl className="activity-facts">
        <div><dt>Steps · {steps.count}/7 days</dt><dd>{steps.total == null ? '—' : reading('steps', steps.total)}</dd></div>
        <div><dt>Distance · {distanceMeters.count}/7 days</dt><dd>{distanceMeters.total == null ? '—' : reading('distanceMeters', distanceMeters.total, miles)}</dd></div>
      </dl>
    </section>
  );
}

export function ActivityPanel({ days, date, firstHour, lastHour, miles = false }: PanelProps) {
  const summary = activityWeek(days, date);
  const day = summary.week.at(-1)!;
  const period = `${dateLabel(summary.week[0]!.date)} – ${dateLabel(date)}`;
  return (
    <div className="activity-panel">
      <div className="activity-grid">
        <Steps day={day} firstHour={firstHour} lastHour={lastHour} miles={miles} />
        <ZoneTimes day={day} />
        <ZoneProgress minutes={summary.activeZoneMinutes} period={period} />
        <Energy day={day} />
        <WeeklyActivity summary={summary} period={period} miles={miles} />
      </div>
    </div>
  );
}

export function HeartPanel({ days, date }: PanelProps) {
  const day = days.find(day => day.date === date);
  return (
    <section className="activity-card activity-heart">
      <div>
        <h2><HeartPulse24Regular />Heart rate</h2>
        <p>{dateLabel(date)} · Hourly averages in bpm</p>
        <dl className="activity-facts">
          {([['minBpm', 'Minimum'], ['averageBpm', 'Average'], ['maxBpm', 'Maximum']] as const).map(([metric, label]) => (
            <div key={metric}><dt>{label}</dt><dd>{day?.[metric] == null ? '—' : reading(metric, day[metric])}</dd></div>
          ))}
        </dl>
      </div>
      <HourlyChart key={date} values={hourlyValues(day?.hourlyBpm)} />
    </section>
  );
}
