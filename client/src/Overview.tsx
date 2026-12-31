import { useMemo, useState, type ReactNode } from 'react';
import { Button } from '@fluentui/react-components';
import {
  CalendarLtr20Regular, ChevronLeft20Regular, ChevronRight20Regular, Edit20Regular, HeartPulse20Regular,
  History20Regular, Home20Regular, PersonRunning20Regular, WeatherMoon20Regular,
} from '@fluentui/react-icons';
import { dateLabel, metrics, permissions, reading, readingSource } from './health.ts';
import type { AndroidReadings, HealthData, Layout, Metric, Section } from './health.ts';
import {
  chartDays, dashboardWindow, hasMetric, hasWorkoutWidget, initialLayout, matchingMetrics, missingGrant, offsetDate, panelKeys, sections,
} from './dashboard.ts';
import { WidgetEditor } from './WidgetEditor.tsx';
import { Trend } from './Trend.tsx';
import { SleepDetails, SleepTracked } from './SleepPanel.tsx';
import { ExercisePanel, RecentWorkouts, type RenderWorkout } from './ExercisePanel.tsx';
import { HealthPanel, RecoveryPanel } from './HealthPanel.tsx';
import { WithingsPanel } from './Withings.tsx';
import { ActivityPanel, HeartPanel } from './ActivityPanel.tsx';
import { PhoneReadings } from './AndroidReadings.tsx';
import { LocalEstimates } from './LocalEstimates.tsx';
import { TodayFocus, WeekHighlights } from './TodayFocus.tsx';
import { MetricTile } from './MetricTile.tsx';
import { StepLeaderboard } from './StepLeaderboard.tsx';
import type { Api } from './api.ts';

const sectionIcons = { today: Home20Regular, fitness: PersonRunning20Regular, sleep: WeatherMoon20Regular, health: HeartPulse20Regular };

function Availability({ section }: { section: Section }) {
  const note = {
    today: 'Readiness here is a local comparison of HRV, resting heart rate and sleep. Google’s Readiness and Resilience results are not in the public API.',
    fitness: 'Estimated load uses minute heart rate and movement, not weighted zone minutes or VO₂ max. The weekly baseline and load comparison are local, not Google’s target or training status.',
    sleep: 'The sleep index uses your goal and recorded efficiency. The public API does not include Google’s Sleep Score, adaptive sleep need or sleep debt.',
    health: 'Withings has its own history. Daily weight and body fat prefer Withings, then Google Health. Manual blood pressure, bone mass and water entries override the daily chart only.',
  };
  return (
    <details className="coverage">
      <summary>Data sources &amp; differences from Android</summary>
      <p>{note[section]} Missing readings aren’t counted as zero. Device and account support varies.</p>
      <a href="https://github.com/long2know/health-dashboard#android-dashboard-coverage" rel="noopener noreferrer" target="_blank">
        See metric definitions and availability
      </a>
    </details>
  );
}

interface OverviewProps {
  data: HealthData;
  api?: Api;
  controls?: ReactNode;
  renderWorkout: RenderWorkout;
  connect?: () => void;
  openProfile?: () => void;
  openHistory?: () => void;
  saveLayout: (value: Layout) => Promise<void>;
  saveAndroid: (value: AndroidReadings) => Promise<void>;
}

export function Overview({ data, api, controls, renderWorkout, connect, openProfile, openHistory, saveLayout, saveAndroid }: OverviewProps) {
  const [section, setSection] = useState<Section>('today');
  const [jumpToLog, setJumpToLog] = useState(false);
  const [anchor, setAnchor] = useState<string | null>(null);
  const [selection, select] = useState<Metric | null>(null);
  const [editing, setEditing] = useState(false);
  const [logging, setLogging] = useState(false);
  const [exploring, setExploring] = useState(false);
  const [search, setSearch] = useState('');
  const layout = useMemo(() => data.layout ?? initialLayout(data.grants), [data]);
  const calendar = useMemo(() => chartDays(data, layout), [data, layout]);
  const { days, trendDays } = useMemo(() => dashboardWindow(calendar, anchor), [calendar, anchor]);
  // Blank calendar days and other metrics do not establish workout coverage.
  const workoutDays = useMemo(() => data.days.filter(day => day.workouts?.length), [data.days]);
  const earliest = calendar[0]!.date;
  const current = days.at(-1)!;
  const date = current.date;
  const through = { ...data, days, today: date };
  const charts = { ...through, days: trendDays };
  const cards = panelKeys(section, data);
  const has = (key: Metric) => hasMetric(key, data.grants, data);
  const connectMetric = (key: Metric) => metrics[key].grant === 'withings' ? openProfile?.() : connect?.();
  const allowed = cards.filter(has);
  const metric = selection && has(selection) ? selection :
    allowed.find(key => days.some(day => day[key] != null)) ?? allowed[0];
  const activityProps = { days, date, firstHour: layout.firstHour, lastHour: layout.lastHour, miles: !!layout.workoutMiles };
  const googleFrom = data.exerciseThrough && date > data.exerciseThrough ? undefined : data.exerciseFrom;
  const importedFrom = data.endurain?.through && data.endurain.through >= date ? data.endurain.from : undefined;
  const coveredFrom = data.endurainUrl && data.grants.includes('activity')
    ? (googleFrom && importedFrom ? [googleFrom, importedFrom].sort()[1] : undefined)
    : data.endurainUrl ? importedFrom : googleFrom;
  const workoutProps = {
    days: workoutDays, date, miles: !!layout.workoutMiles, renderWorkout,
    changeMiles: (workoutMiles: boolean) => saveLayout({ ...layout, workoutMiles }),
    earliest: !connect ? earliest : coveredFrom ?? undefined,
  };
  const edit = () => setEditing(true);
  const matches = exploring ? matchingMetrics(search) : [];
  const tiles = section === 'today' ? cards.slice(3) : cards;
  function changeView(tab: Section, openLog = false) {
    setSection(tab);
    setJumpToLog(openLog);
    select(null);
    setExploring(false);
    setSearch('');
    if (!openLog) window.scrollTo({ top: 0 });
  }
  function library() {
    setExploring(true);
    window.requestAnimationFrame(() => document.querySelector<HTMLInputElement>('#metric-library input')?.focus());
  }
  function explore(key: Metric) {
    select(key);
    setExploring(false);
    window.requestAnimationFrame(() => {
      const chart = document.getElementById('trend');
      if (chart && chart.getBoundingClientRect().top > window.innerHeight - 220) {
        chart.scrollIntoView({ block: 'nearest' });
      }
    });
  }
  return (
    <>
      <div className="dashboard-bar">
        <nav aria-label="Dashboard views">
          {(Object.keys(sections) as Section[]).map(tab => {
            const Icon = sectionIcons[tab];
            return (
              <button type="button" key={tab} aria-current={tab === section ? 'page' : undefined}
                onClick={() => changeView(tab)}><span><Icon /></span>{sections[tab]}</button>
            );
          })}
        </nav>
        <div className="date-picker">
          <Button icon={<ChevronLeft20Regular />} aria-label="Previous day" disabled={date === earliest}
            onClick={() => setAnchor(offsetDate(date, -1))} />
          <input type="date" aria-label="Dashboard date" min={earliest} max={data.today} value={date}
            onChange={event => {
              const next = event.target.value;
              if (next >= earliest && next <= data.today) setAnchor(next);
            }} />
          <Button icon={<ChevronRight20Regular />} aria-label="Next day" disabled={date === data.today}
            onClick={() => setAnchor(offsetDate(date, 1))} />
          <Button appearance="subtle" icon={<CalendarLtr20Regular />} aria-label="Jump to today"
            title="Jump to today" onClick={() => setAnchor(null)} />
        </div>
      </div>
      <div className="overview-head" data-view={section}>
        <div>
          <h1>{section === 'today' && date !== data.today ? 'Day overview' : sections[section]}</h1>
          <p>{dateLabel(date, { dateStyle: 'full' })} · {data.timeZone}</p>
        </div>
        {controls}
      </div>
      {section === 'sleep' && has('sleepMinutes') && (
        <SleepTracked days={days} date={date} sleepTarget={layout.sleepTarget} />
      )}
      <div className="metric-head">
        <h2>{section === 'today' ? 'Focus metrics' : section === 'fitness' ? 'Cardio fitness' : 'Key metrics'}</h2>
        <div>
          <Button appearance="subtle" aria-expanded={exploring} aria-controls="metric-library" onClick={() => setExploring(!exploring)}>
            {exploring ? 'Hide metrics' : 'All metrics'}
          </Button>
          <Button className="edit-widgets" appearance="subtle" icon={<Edit20Regular />} onClick={edit}>Customize</Button>
        </div>
      </div>
      {exploring && (
        <div id="metric-library" className="metric-library">
          <input type="search" aria-label="Find a metric" value={search} onChange={e => setSearch(e.target.value)}
            placeholder="Find a metric, like steps or oxygen" />
          <div>
            {matches.map(key => (
              <button key={key} type="button" disabled={!has(key) && !connect} onClick={() => has(key) ? explore(key) : connectMetric(key)}>
                <span>{metrics[key].label}{readingSource(key, current)}</span>
                <strong>{has(key) ? reading(key, current?.[key], layout.workoutMiles) : `Connect ${permissions[missingGrant(key, data.grants)!].name}`}</strong>
              </button>
            ))}
            {!matches.length && <p>No matching metrics</p>}
          </div>
        </div>
      )}
      {section === 'today' && (
        <div className="today-overview">
          <TodayFocus data={through} layout={layout} cards={cards} selected={metric} explore={explore} edit={edit}
            log={() => setLogging(true)} workouts={() => changeView('fitness', true)} library={library} connect={connect && connectMetric} />
          {has('steps') && date === data.today && <StepLeaderboard data={data} api={api} />}
          {has('steps') && <WeekHighlights data={through} explore={(key, day) => { setAnchor(day); explore(key); }} />}
        </div>
      )}
      {tiles.length > 0 && (
        <fieldset className="metrics" data-view={section} aria-label="Key metrics. Select a metric to explore its trend.">
          {tiles.map(key => (
            <MetricTile key={key} metric={key} data={charts} section={section} shared={has(key)} selected={key === metric}
              disabled={!has(key) && !connect} onClick={() => has(key) ? explore(key) : connectMetric(key)} />
          ))}
        </fieldset>
      )}
      <div className="dashboard-sections">
        {section === 'today' && has('sleepMinutes') && current?.sleepSession && (
          <SleepTracked days={days} date={date} sleepTarget={layout.sleepTarget} />
        )}
        {has('workoutCount') && hasWorkoutWidget(section, layout) && (
          <RecentWorkouts {...workoutProps} openLog={() => changeView('fitness', true)} />
        )}
        <LocalEstimates days={days} date={date} grants={data.grants} section={section} explore={explore} />
        {section === 'today' && <RecoveryPanel days={days} date={date} grants={data.grants} />}
        {section === 'today' && <PhoneReadings key={date} date={date} days={days} save={saveAndroid}
          open={logging} setOpen={setLogging} preview={!connect} explore={explore} imperial={layout.workoutMiles} />}
        {section === 'fitness' && has('workoutCount') && (
          <>
            {openHistory && (
              <div className="workout-history">
                <p>{data.endurain
                  ? `Endurain: ${data.endurain.imported.toLocaleString()} imported · ${data.endurain.matched.toLocaleString()} matched to Google · ${(data.endurain.imported - data.endurain.matched).toLocaleString()} standalone`
                  : data.exerciseFrom && data.exerciseFrom <= date
                  ? `Google workouts checked ${dateLabel(data.exerciseFrom, { dateStyle: 'medium' })} – ${dateLabel(data.exerciseThrough ?? data.today, { dateStyle: 'medium' })}.`
                  : 'Missing workouts? Check syncs or import older history.'}</p>
                <Button appearance="subtle" icon={<History20Regular />} onClick={openHistory}>Manage history</Button>
              </div>
            )}
            <ExercisePanel {...workoutProps} jumpToLog={jumpToLog} />
          </>
        )}
        {section === 'sleep' && has('sleepMinutes') && <SleepDetails days={days} date={date} />}
        {section === 'health' && data.withings?.connected &&
          <WithingsPanel days={days} date={date} imperial={layout.workoutMiles} explore={explore} />}
        {section === 'health' && <HealthPanel days={days} date={date} grants={data.grants} imperial={layout.workoutMiles}
          foodTarget={layout.foodTarget} connect={connect ?? edit} />}
        {section === 'fitness' && has('steps') && <ActivityPanel {...activityProps} />}
        {section === 'health' && has('averageBpm') && <HeartPanel {...activityProps} />}
      </div>
      {metric && <Trend data={charts} metric={metric}
        changeSmoothing={bodyTrendDays => saveLayout({ ...layout, bodyTrendDays })} />}
      <Availability section={section} />
      <WidgetEditor open={editing} close={() => setEditing(false)} data={data} section={section}
        saveLayout={saveLayout} connect={connect} />
    </>
  );
}
