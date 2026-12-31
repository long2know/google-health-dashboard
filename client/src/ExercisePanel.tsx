import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  CalendarLtr20Regular, ChevronLeft20Regular, ChevronRight20Regular, Run24Regular,
} from '@fluentui/react-icons';
import { dateLabel, datesEndingOn, reading, type Day } from './health.ts';
import { recentWorkouts } from './dashboard.ts';
import { errorText } from './api.ts';
import { activityName, altitudeLabel, mileMeters, paceLabel, speedLabel, workoutDistance } from './workoutFormat.ts';
import {
  calendarMonth, clockLabel, exerciseWeek, workoutActivity, workoutCoverage, workoutMonths, workoutPace, workoutPage,
  workoutSource, workoutsThrough, type Workout, type WorkoutEntry, type WorkoutSplit,
} from './exercise.ts';
import './exercise.css';

const number = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });
const calories = (kcal?: number | null) => kcal == null ? null : `${Math.round(kcal).toLocaleString('en-US')} kcal`;
const countLabel = (count: number) => `${number.format(count)} workout${count === 1 ? '' : 's'}`;
const historyDate = (date: string) => dateLabel(date, { dateStyle: 'medium' });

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

function ExerciseCalendar({ history, coveredFrom, date, months, month, changeMonth, selected, select }: DayPicker & {
  coveredFrom: string | null; date: string;
  history: WorkoutEntry[]; months: string[]; month: string; changeMonth: (month: string) => void;
}) {
  const index = months.indexOf(month);
  const year = month.slice(0, 4);
  const years = [...new Set(months.map(m => m.slice(0, 4)))].reverse();
  function changeYear(value: string) {
    const target = value + month.slice(4);
    changeMonth(target < months[0]! ? months[0]! : target > months.at(-1)! ? months.at(-1)! : target);
  }
  const { dates, offset } = calendarMonth(month);
  const monthLabel = dateLabel(dates[0]!, { month: 'long', year: 'numeric' });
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
        <select aria-label="Calendar month" value={month} onChange={event => changeMonth(event.target.value)}>
          {months.filter(m => m.startsWith(year)).map(m =>
            <option key={m} value={m}>{dateLabel(`${m}-01`, { month: 'short' })}</option>)}
        </select>
        <select aria-label="Calendar year" value={year} onChange={event => changeYear(event.target.value)}>
          {years.map(y => <option key={y}>{y}</option>)}
        </select>
        <button type="button" aria-label="Next month" disabled={index === months.length - 1}
          onClick={() => changeMonth(months[index + 1]!)}><ChevronRight20Regular /></button>
      </div>
      <div className="exercise-dates">
        {['M', 'T', 'W', 'T', 'F', 'S', 'S'].map((label, i) => <span aria-hidden="true" key={i}>{label}</span>)}
        {Array.from({ length: offset }, (_, i) => <span key={`pad${i}`} />)}
        {dates.map((day, i) => {
          const count = counts.get(day) ?? 0;
          const outside = !count && (!coveredFrom || day < coveredFrom || day > date);
          const label = `${dateLabel(day, { dateStyle: 'full' })}: ${outside ? 'Outside available history' : countLabel(count)}`;
          return (
            <button type="button" key={day} aria-label={label} title={label} aria-pressed={selected === day}
              disabled={!count} data-outside={outside} onClick={() => select(day)}>
              {i + 1}
            </button>
          );
        })}
      </div>
      <p aria-live="polite">{counts.size ? `Select a marked day in ${monthLabel} to see its workouts.` :
        `No saved workouts in ${monthLabel}.`}</p>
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
  const endurain = workoutSource(w) === 'endurain';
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
    ['Cadence', w.cadence == null ? null : `${number.format(w.cadence)} ${endurain ? '/min' : 'steps/min'}`],
    ['Stride length', w.strideMeters == null ? null : miles
      ? `${number.format(w.strideMeters / .3048)} ft` : `${number.format(w.strideMeters)} m`],
    ['Active Zone Minutes', w.activeZoneMinutes == null ? null : reading('activeZoneMinutes', w.activeZoneMinutes)],
    ['Run VO₂ max', w.runVo2Max == null ? null : reading('vo2Max', w.runVo2Max)],
    ['Swim lengths', w.swimLengths == null ? null : number.format(w.swimLengths)],
    ['Ground contact', w.groundContactMs == null ? null : `${number.format(w.groundContactMs)} ms`],
    ['Vertical oscillation', w.verticalOscillationCm == null ? null : miles
      ? `${number.format(w.verticalOscillationCm / 2.54)} in` : `${number.format(w.verticalOscillationCm)} cm`],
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
        <p>No {endurain ? 'Endurain' : 'Google'} measurements were recorded for this workout.</p>}
    </div>
  );
}

export type RenderWorkout = (w: WorkoutEntry, compact: boolean) => ReactNode;
type Units = { miles: boolean; changeMiles: (miles: boolean) => Promise<void> };
type ExerciseProps = Units & { days: Day[]; date: string; earliest?: string; renderWorkout: RenderWorkout };

function DistanceUnits({ miles, changeMiles }: Units) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function update(next: boolean) {
    if (saving || next === miles) return;
    setError(null);
    setSaving(true);
    try { await changeMiles(next); }
    catch (cause) { setError(errorText(cause)); }
    finally { setSaving(false); }
  }
  return (
    <>
      <fieldset className="distance-units" aria-label="Dashboard units" disabled={saving}>
        <button type="button" aria-pressed={!miles} aria-label="Metric (km)" title="Kilometers, meters and kilograms"
          onClick={() => update(false)}>km</button>
        <button type="button" aria-pressed={miles} aria-label="Imperial (mi)" title="Miles, feet and pounds"
          onClick={() => update(true)}>mi</button>
      </fieldset>
      {error && <p role="alert" className="error-text">{error}</p>}
    </>
  );
}

function HistorySummary({ coverage, date, shown }: {
  coverage: ReturnType<typeof workoutCoverage>; date: string; shown?: number;
}) {
  const { start, coveredFrom, total } = coverage;
  if (!start) return null;
  return (
    <p className="exercise-coverage">
      {total > 0 && <strong>{shown == null ? countLabel(total) : `Latest ${shown} of ${countLabel(total)}`}</strong>}
      {coveredFrom ? <span>Coverage: {coveredFrom !== date && `${historyDate(coveredFrom)} – `}{historyDate(date)}</span>
        : <span>Through {historyDate(date)}</span>}
      {start !== coveredFrom && <span>Oldest saved workout: {historyDate(start)}</span>}
    </p>
  );
}

function WorkoutRows({ workouts, date, renderWorkout, compact = false, viewDay, filtered }: {
  workouts: WorkoutEntry[]; date: string; renderWorkout: RenderWorkout; compact?: boolean;
  viewDay?: (date: string) => void; filtered?: boolean;
}) {
  if (!workouts.length) return (
    <output className="exercise-matches">
      {filtered ? 'No workouts match these filters.' : `No saved workouts through ${historyDate(date)}.`}
    </output>
  );
  return (
    <div className={compact ? 'workout-list' : 'workout-gallery'}>
      {workouts.map((w, i) => {
        const year = w.date.slice(0, 4);
        const label = viewDay ? `View workouts on ${historyDate(w.date)}` : undefined;
        return (
          <Fragment key={w.id ?? `${w.date}-${w.startMinute}-${w.type}-${i}`}>
            {viewDay && workouts[i - 1]?.date.slice(0, 4) !== year && <h3 className="exercise-year">{year}</h3>}
            {viewDay ? (
              <div className="exercise-entry">
                {renderWorkout(w, compact)}
                <button type="button" className="exercise-view-day" title={label} aria-label={label} onClick={() => viewDay(w.date)}>
                  <CalendarLtr20Regular /><span>View day</span>
                </button>
              </div>
            ) : renderWorkout(w, compact)}
          </Fragment>
        );
      })}
    </div>
  );
}

export function RecentWorkouts({ days, date, earliest, miles, changeMiles, renderWorkout, openLog }: ExerciseProps & { openLog: () => void }) {
  const { latest, week, coverage } = useMemo(() => ({
    ...recentWorkouts(days, date), coverage: workoutCoverage(days, date, earliest),
  }), [days, date, earliest]);
  return (
    <div className="exercise-panel">
      <section className="exercise-card exercise-log exercise-widget" aria-label="Recent workouts">
        <div className="exercise-heading">
          <div>
            <h2>Recent workouts</h2>
            <HistorySummary coverage={coverage} date={date} shown={latest.length} />
            {week.workoutCount != null && <p>{[
              `7 days through ${historyDate(date)}`, countLabel(week.workoutCount), weekTime(week.workoutMinutes),
              workoutDistance(week.workoutDistanceMeters, miles),
            ].filter(Boolean).join(' · ')}</p>}
          </div>
          <div className="exercise-controls">
            <DistanceUnits miles={miles} changeMiles={changeMiles} />
            <button type="button" onClick={openLog}>View all in Fitness <ChevronRight20Regular /></button>
          </div>
        </div>
        <WorkoutRows workouts={latest} date={date} renderWorkout={renderWorkout} />
      </section>
    </div>
  );
}

function WorkoutFilters({ types, periods, activity, period, source, change }: {
  types: string[]; periods: string[]; activity: string; period: string; source: string;
  change: (period: string, activity: string, source: string) => void;
}) {
  const years = [...new Set(periods.map(p => p.slice(0, 4)))];
  const year = period.slice(0, 4);
  return (
    <div className="exercise-controls exercise-filters">
      <select aria-label="Filter workouts by source" value={source} onChange={e => change(period, activity, e.target.value)}>
        <option value="">All sources</option>
        <option value="google">Google Health only</option>
        <option value="endurain">Endurain only</option>
        <option value="both">Matched (both)</option>
      </select>
      {types.length > 1 && (
        <select aria-label="Filter workouts by activity" value={activity} onChange={e => change(period, e.target.value, source)}>
          <option value="">All activities</option>
          {types.map(type => <option key={type} value={type}>{activityName(type)}</option>)}
        </select>
      )}
      {years.length > 1 && (
        <select aria-label="Filter workouts by year" value={year} onChange={e => change(e.target.value, activity, source)}>
          <option value="">All years</option>
          {years.map(y => <option key={y}>{y}</option>)}
        </select>
      )}
      {periods.length > 1 && (year || years.length === 1) && (
        <select aria-label="Filter workouts by month" value={period} onChange={e => change(e.target.value, activity, source)}>
          <option value={years.length === 1 ? '' : year}>All months</option>
          {periods.filter(p => p.startsWith(year)).map(p =>
            <option key={p} value={p}>{dateLabel(`${p}-01`, { month: 'long' })}</option>)}
        </select>
      )}
      {(period || activity || source) && <button type="button" onClick={() => change('', '', '')}>Clear filters</button>}
    </div>
  );
}

function focusLog(heading: HTMLHeadingElement | null) {
  heading?.focus({ preventScroll: true });
  heading?.scrollIntoView({ block: 'start' });
}

export function ExercisePanel({ days, date, earliest, miles, changeMiles, renderWorkout, jumpToLog = false }: ExerciseProps & { jumpToLog?: boolean }) {
  const { history, coverage, months, types, periods } = useMemo(() => {
    const history = workoutsThrough(days, date);
    const coverage = workoutCoverage(days, date, earliest);
    const types = [...new Set(history.map(workoutActivity))].sort();
    const periods = [...new Set(history.map(w => w.date.slice(0, 7)))];
    return { history, coverage, months: workoutMonths(coverage.start, date), types, periods };
  }, [days, date, earliest]);
  const [all, setAll] = useState(jumpToLog);
  const initial = { date, month: date.slice(0, 7), day: '', dayPage: 1, period: '', activity: '', source: '', page: 1 };
  const [saved, setSaved] = useState(initial);
  const view = saved.date === date ? saved : initial;
  const update = (next: Partial<typeof view>) => setSaved({ ...view, ...next });
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    if (jumpToLog) focusLog(heading.current);
  }, [jumpToLog]);
  const active = view.day && history.some(w => w.date === view.day) ? view.day : null;
  const activity = types.includes(view.activity) ? view.activity : '';
  const period = periods.some(p => p.startsWith(view.period)) ? view.period : '';
  const { source } = view;
  const filtered = !!(period || activity || source);
  const results = workoutPage(history, active ? { period: active, page: view.dayPage } : { period, activity, source, page: view.page });
  const compact = all || !!active;
  const visible = compact ? results.workouts : history.slice(0, 4);
  function select(day: string, fromList = false) {
    update({ month: day.slice(0, 7), day: active === day ? '' : day, dayPage: 1 });
    const top = heading.current?.getBoundingClientRect().top;
    if (fromList || (top != null && (top < 0 || top > window.innerHeight - 150))) focusLog(heading.current);
  }
  function showList(showAll: boolean) {
    setAll(showAll);
    setSaved(showAll ? { ...view, day: '' } : initial);
    heading.current?.focus({ preventScroll: true });
  }
  function filter(nextPeriod: string, nextActivity: string, source: string) {
    const target = nextPeriod && periods.find(p => p.startsWith(nextPeriod));
    update({ period: nextPeriod, activity: nextActivity, source, page: 1, month: nextPeriod === period ? view.month : target || initial.month });
  }
  function goToPage(page: number) {
    update(active ? { dayPage: page } : { page });
    focusLog(heading.current);
  }
  return (
    <section className="exercise-panel" aria-label="Fitness">
      <div className="exercise-overview">
        <WeeklyProgress history={history} date={date} selected={active} select={select} miles={miles} />
        <ExerciseCalendar history={history} coveredFrom={coverage.coveredFrom} date={date} months={months}
          month={months.includes(view.month) ? view.month : initial.month}
          changeMonth={month => update({ month, day: '' })} selected={active} select={select} />
      </div>
      <section className="exercise-card exercise-log">
        <div className="exercise-heading">
          <div>
            <h2 tabIndex={-1} ref={heading} aria-live="polite">
              {active ? `Workouts · ${historyDate(active)}` : all ? 'All workouts' : 'Recent workouts'}
            </h2>
            {active ? <p>{countLabel(results.total)}</p> :
              <HistorySummary coverage={coverage} date={date} shown={all ? undefined : visible.length} />}
          </div>
          {history.length > 0 && (
            <div className="exercise-controls">
              <DistanceUnits miles={miles} changeMiles={changeMiles} />
              {(!all || active) && (
                <button type="button" onClick={() => showList(true)}>
                  {all ? 'Back to results' : `All workouts (${number.format(history.length)})`}
                </button>
              )}
              {compact && <button type="button" onClick={() => showList(false)}>Recent workouts</button>}
            </div>
          )}
        </div>
        {all && !active && history.length > 0 && (
          <WorkoutFilters types={types} periods={periods} period={period} activity={activity} source={source} change={filter} />
        )}
        {compact && results.total > 0 && (results.pages > 1 || (!active && filtered)) && (
          <output className="exercise-matches">
            {results.pages > 1
              ? `Showing ${number.format(results.offset + 1)}–${number.format(results.offset + visible.length)} of ${countLabel(results.total)}`
              : `${countLabel(results.total)} found`}
          </output>
        )}
        <WorkoutRows workouts={visible} date={date} renderWorkout={renderWorkout} compact={compact}
          filtered={filtered} viewDay={all && !active ? day => select(day, true) : undefined} />
        {compact && results.pages > 1 && (
          <nav className="exercise-controls exercise-pager" aria-label="Workout pages">
            <button type="button" disabled={results.page === 1} onClick={() => goToPage(results.page - 1)}>
              <ChevronLeft20Regular />Newer
            </button>
            <span>Page {results.page} of {results.pages}</span>
            <button type="button" disabled={results.page === results.pages} onClick={() => goToPage(results.page + 1)}>
              Older<ChevronRight20Regular />
            </button>
          </nav>
        )}
      </section>
    </section>
  );
}
