import { Fragment, useEffect, useRef, useState, type ReactNode } from 'react';
import {
  ChevronLeft20Regular, ChevronRight20Regular, Run24Regular,
} from '@fluentui/react-icons';
import { dateLabel, datesEndingOn, reading, type Day } from './health.ts';
import { recentWorkouts } from './dashboard.ts';
import { activityName, altitudeLabel, mileMeters, paceLabel, speedLabel, workoutDistance } from './workoutFormat.ts';
import {
  calendarMonth, clockLabel, exerciseWeek, workoutPace, workoutsThrough,
  type Workout, type WorkoutEntry, type WorkoutSplit,
} from './exercise.ts';
import './exercise.css';

const number = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });
const calories = (kcal?: number | null) => kcal == null ? null : `${Math.round(kcal).toLocaleString('en-US')} kcal`;
const countLabel = (count: number) => `${count} workout${count === 1 ? '' : 's'}`;

function duration(seconds?: number | null) {
  if (seconds == null) return null;
  const total = Math.round(seconds);
  const h = Math.floor(total / 3600);
  const m = Math.floor(total / 60) % 60;
  const s = total % 60;
  return [h && `${h}h`, m && `${m}m`, (s || !total) && `${s}s`].filter(Boolean).join(' ');
}

function weekTime(minutes: number | null) {
  return minutes == null ? null : duration((minutes < 1 ? minutes : Math.round(minutes)) * 60);
}

type DayPicker = { selected: string | null; select: (date: string) => void };

function WeeklyProgress({ history, date, selected, select, miles }: DayPicker & { history: WorkoutEntry[]; date: string; miles: boolean }) {
  const dates = datesEndingOn(date, 7);
  const week = exerciseWeek(history, dates);
  const peak = Math.max(1, ...week.days.map(day => day.minutes ?? 0));
  return (
    <section className="exercise-card exercise-week">
      <div className="exercise-heading">
        <div>
          <h2>Weekly progress</h2>
          <p>{dateLabel(dates[0]!)} – {dateLabel(date)}</p>
        </div>
        <strong className="exercise-days">{week.exerciseDays} of 7 days</strong>
      </div>
      <div className="exercise-bars">
        {week.days.map(day => {
          const value = day.minutes == null ? '—' : day.minutes < 1 ? weekTime(day.minutes) : `${Math.round(day.minutes)}m`;
          const label = [dateLabel(day.date), countLabel(day.count), weekTime(day.minutes)].filter(Boolean).join(', ');
          return (
            <button key={day.date} type="button" disabled={!day.count} aria-label={label} title={label}
              aria-pressed={selected === day.date} onClick={() => select(day.date)}>
              <strong>{value}</strong>
              <span className="exercise-bar">
                <span style={{ height: `${100 * (day.minutes ?? 0) / peak}%` }} />
              </span>
              {dateLabel(day.date, { weekday: 'short' })}
            </button>
          );
        })}
      </div>
      <dl className="exercise-stats">
        <div><dt>Workouts</dt><dd>{week.workoutCount ?? '—'}</dd></div>
        <div><dt>{week.includesElapsed ? 'Workout time' : 'Active time'}</dt><dd>{weekTime(week.workoutMinutes) ?? '—'}</dd></div>
        <div><dt>Distance</dt><dd>{workoutDistance(week.workoutDistanceMeters, miles) ?? '—'}</dd></div>
        <div><dt>Calories</dt><dd>{calories(week.workoutCalories) ?? '—'}</dd></div>
      </dl>
      {week.runCount > 0 && (
        <div className="exercise-running">
          <Run24Regular />
          <strong>{week.runCount} {week.runCount === 1 ? 'run' : 'runs'}</strong>
          <span>{[workoutDistance(week.runningDistanceMeters, miles), weekTime(week.runningMinutes), paceLabel(week.runningPace, miles)]
            .filter(Boolean).join(' · ')}</span>
        </div>
      )}
    </section>
  );
}

function ExerciseCalendar({ history, months, month, changeMonth, selected, select }: DayPicker & {
  history: WorkoutEntry[]; months: string[]; month: string; changeMonth: (month: string) => void;
}) {
  const index = months.indexOf(month);
  const { dates, offset } = calendarMonth(month);
  const counts = new Map<string, number>();
  for (const entry of history) {
    if (entry.date.startsWith(month)) counts.set(entry.date, (counts.get(entry.date) ?? 0) + 1);
  }
  return (
    <section className="exercise-card exercise-calendar">
      <div className="exercise-heading">
        <h2>Exercise days</h2>
        <strong className="exercise-days">{counts.size} {counts.size === 1 ? 'day' : 'days'}</strong>
      </div>
      <div className="exercise-month">
        <button type="button" aria-label="Previous month" disabled={index === 0}
          onClick={() => changeMonth(months[index - 1]!)}><ChevronLeft20Regular /></button>
        <strong aria-live="polite">{dateLabel(dates[0]!, { month: 'long', year: 'numeric' })}</strong>
        <button type="button" aria-label="Next month" disabled={index === months.length - 1}
          onClick={() => changeMonth(months[index + 1]!)}><ChevronRight20Regular /></button>
      </div>
      <div className="exercise-dates">
        {['M', 'T', 'W', 'T', 'F', 'S', 'S'].map((label, i) => <span aria-hidden="true" key={i}>{label}</span>)}
        {Array.from({ length: offset }, (_, i) => <span key={`pad${i}`} />)}
        {dates.map((day, i) => {
          const count = counts.get(day) ?? 0;
          const label = `${dateLabel(day, { dateStyle: 'full' })}: ${countLabel(count)}`;
          return (
            <button type="button" key={day} aria-label={label} title={label} aria-pressed={selected === day}
              disabled={!count} onClick={() => select(day)}>
              {i + 1}
            </button>
          );
        })}
      </div>
      <p>{counts.size ? 'Select a marked day to see its workouts.' : 'No workouts recorded this month.'}</p>
    </section>
  );
}

function Splits({ splits, miles }: { splits: WorkoutSplit[]; miles: boolean }) {
  const hasPulse = splits.some(split => split.averageBpm != null);
  return (
    <div className="exercise-splits">
      <table>
        <caption>Splits</caption>
        <thead><tr>
          <th scope="col">#</th><th scope="col">Distance</th><th scope="col">Time</th>
          <th scope="col">Pace/{miles ? 'mi' : 'km'}</th>{hasPulse && <th scope="col">BPM</th>}
        </tr></thead>
        <tbody>
          {splits.map((split, i) => {
            const seconds = split.activeSeconds ?? split.elapsedSeconds;
            const splitPace = workoutPace(split);
            return (
              <tr key={i}>
                <th scope="row">{i + 1}</th><td>{workoutDistance(split.distanceMeters, miles) ?? '—'}</td>
                <td>{seconds == null ? '—' : clockLabel(seconds)}</td>
                <td>{splitPace == null ? '—' : clockLabel(splitPace * (miles ? mileMeters / 1000 : 1))}</td>
                {hasPulse && <td>{split.averageBpm ?? '—'}</td>}
              </tr>
            );
          })}
        </tbody>
      </table>
      <p>Times in min:sec use active time when available, otherwise elapsed time.</p>
    </div>
  );
}

export function Measurements({ workout: w, miles }: { workout: Workout; miles: boolean }) {
  const details = [
    ['Active time', duration(w.activeSeconds)],
    ['Elapsed time', duration(w.elapsedSeconds)],
    ['Distance', workoutDistance(w.distanceMeters, miles)],
    ['Average pace', paceLabel(workoutPace(w), miles)],
    ['Calories', calories(w.calories)],
    ['Average heart rate', w.averageBpm == null ? null : `${w.averageBpm} bpm`],
    ['Steps', w.steps == null ? null : number.format(w.steps)],
    ['Elevation gain', w.elevationGainMeters == null ? null : altitudeLabel(w.elevationGainMeters, miles)],
    ['Average speed', w.speedKph == null ? null : speedLabel(w.speedKph, miles)],
    ['Cadence', w.cadence == null ? null : `${number.format(w.cadence)} steps/min`],
    ['Stride length', w.strideMeters == null ? null : `${number.format(w.strideMeters)} m`],
    ['Active Zone Minutes', w.activeZoneMinutes == null ? null : reading('activeZoneMinutes', w.activeZoneMinutes)],
    ['Run VO₂ max', w.runVo2Max == null ? null : reading('vo2Max', w.runVo2Max)],
    ['Swim lengths', w.swimLengths == null ? null : number.format(w.swimLengths)],
    ['Ground contact', w.groundContactMs == null ? null : `${number.format(w.groundContactMs)} ms`],
    ['Vertical oscillation', w.verticalOscillationCm == null ? null : `${number.format(w.verticalOscillationCm)} cm`],
  ].filter(([, value]) => value != null);
  return (
    <div className="exercise-measurements">
      {details.length > 0 && (
        <dl className="exercise-stats">
          {details.map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}
        </dl>
      )}
      {w.splits?.length ? <Splits splits={w.splits} miles={miles} /> : null}
      {!details.length && !w.splits?.length && [w.lightSeconds, w.moderateSeconds, w.vigorousSeconds, w.peakSeconds].every(v => v == null) &&
        <p>No Google measurements were recorded for this workout.</p>}
    </div>
  );
}

export type RenderWorkout = (w: WorkoutEntry, compact: boolean) => ReactNode;
type ExerciseProps = { days: Day[]; date: string; miles: boolean; renderWorkout: RenderWorkout };

function WorkoutRows({ workouts, date, renderWorkout, compact = false }: {
  workouts: WorkoutEntry[]; date: string; renderWorkout: RenderWorkout; compact?: boolean;
}) {
  if (!workouts.length) return <p>No workouts recorded through {dateLabel(date)}.</p>;
  return (
    <div className={compact ? 'workout-list' : 'workout-gallery'}>
      {workouts.map((w, i) => (
        <Fragment key={w.id ?? `${w.date}-${w.startMinute}-${w.type}-${i}`}>{renderWorkout(w, compact)}</Fragment>
      ))}
    </div>
  );
}

export function RecentWorkouts({ days, date, miles, renderWorkout, openLog }: ExerciseProps & { openLog: () => void }) {
  const { latest, week } = recentWorkouts(days, date);
  const summary = week.workoutCount
    ? [`7 days through ${dateLabel(date)}`, countLabel(week.workoutCount), weekTime(week.workoutMinutes),
      workoutDistance(week.workoutDistanceMeters, miles)].filter(Boolean).join(' · ')
    : `Latest sessions through ${dateLabel(date)}`;
  return (
    <div className="exercise-panel">
      <section className="exercise-card exercise-log exercise-widget" aria-label="Recent workouts">
        <div className="exercise-heading">
          <div>
            <h2>Recent workouts</h2>
            {latest.length > 0 && <p>{summary}</p>}
          </div>
          <div className="exercise-controls">
            <button type="button" onClick={openLog}>View all in Fitness <ChevronRight20Regular /></button>
          </div>
        </div>
        <WorkoutRows workouts={latest} date={date} renderWorkout={renderWorkout} />
      </section>
    </div>
  );
}

const group = (workout: Workout) => workout.isRun ? 'RUNNING' : workout.type;

function focusLog(heading: HTMLHeadingElement | null) {
  heading?.focus({ preventScroll: true });
  heading?.scrollIntoView({ block: 'start' });
}

export function ExercisePanel({ days, date, miles, renderWorkout, jumpToLog = false }: ExerciseProps & { jumpToLog?: boolean }) {
  const history = workoutsThrough(days, date);
  const months = [...new Set([date.slice(0, 7), ...days.filter(d => d.date <= date).map(d => d.date.slice(0, 7))])].sort();
  const [month, setMonth] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const [all, setAll] = useState(jumpToLog);
  const [activity, setActivity] = useState('');
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    if (jumpToLog) focusLog(heading.current);
  }, [jumpToLog]);
  const types = [...new Set(history.map(group))].sort();
  const active = selected && history.some(w => w.date === selected) ? selected : null;
  const filter = types.includes(activity) ? activity : '';
  const visible = active ? history.filter(w => w.date === active)
    : all ? history.filter(w => !filter || group(w) === filter) : history.slice(0, 4);
  function select(day: string) {
    setMonth(day.slice(0, 7));
    setSelected(active === day ? null : day);
    if (heading.current && heading.current.getBoundingClientRect().top > window.innerHeight - 150) {
      focusLog(heading.current);
    }
  }
  return (
    <section className="exercise-panel" aria-label="Fitness">
      <div className="exercise-overview">
        <WeeklyProgress history={history} date={date} selected={active} select={select} miles={miles} />
        <ExerciseCalendar history={history} months={months} month={months.includes(month) ? month : months.at(-1)!}
          changeMonth={value => { setMonth(value); setSelected(null); }} selected={active} select={select} />
      </div>
      <section className="exercise-card exercise-log">
        <div className="exercise-heading">
          <h2 tabIndex={-1} ref={heading} aria-live="polite">
            {active ? `Workouts · ${dateLabel(active)}` : all ? 'All workouts' : 'Recent workouts'}
          </h2>
          {history.length > 0 && (
            <div className="exercise-controls">
              {all && !active && types.length > 1 && (
                <select aria-label="Filter workouts by activity" value={filter} onChange={e => setActivity(e.target.value)}>
                  <option value="">All activities</option>
                  {types.map(type => <option key={type} value={type}>{activityName(type)}</option>)}
                </select>
              )}
              <button type="button" onClick={() => { setSelected(null); setAll(!all && !active); setActivity(''); }}>
                {all || active ? 'Recent workouts' : `All workouts (${history.length})`}
              </button>
            </div>
          )}
        </div>
        <WorkoutRows workouts={visible} date={date} renderWorkout={renderWorkout} compact={!!all || !!active} />
      </section>
    </section>
  );
}
