import { useMemo, useState, type ReactNode } from 'react';
import { Button } from '@fluentui/react-components';
import {
  CalendarLtr20Regular, ChevronLeft20Regular, ChevronRight20Regular, Edit20Regular, HeartPulse20Regular,
  Home20Regular, PersonRunning20Regular, WeatherMoon20Regular,
} from '@fluentui/react-icons';
import { dateLabel, metrics, permissions, reading } from './health.ts';
import type { AndroidReadings, HealthData, Layout, Metric, Section } from './health.ts';
import { chartDays, hasMetric, hasWorkoutWidget, initialLayout, matchingMetrics, missingGrant, offsetDate, panelKeys, sections } from './dashboard.ts';
import { WidgetEditor } from './WidgetEditor.tsx';
import { Trend } from './Trend.tsx';
import { SleepDetails, SleepTracked } from './SleepPanel.tsx';
import { ExercisePanel, RecentWorkouts, type RenderWorkout } from './ExercisePanel.tsx';
import { HealthPanel, RecoveryPanel } from './HealthPanel.tsx';
import { ActivityPanel, HeartPanel } from './ActivityPanel.tsx';
import { PhoneReadings } from './AndroidReadings.tsx';
import { LocalEstimates } from './LocalEstimates.tsx';
import { TodayFocus, WeekHighlights } from './TodayFocus.tsx';
import { MetricTile } from './MetricTile.tsx';

const sectionIcons = { today: Home20Regular, fitness: PersonRunning20Regular, sleep: WeatherMoon20Regular, health: HeartPulse20Regular };

function Availability({ section }: { section: Section }) {
  const note = {
    today: 'Readiness here is a local comparison of HRV, resting heart rate and sleep. Google’s Readiness and Resilience results are not in the public API.',
    fitness: 'Estimated load uses minute heart rate and movement, not weighted zone minutes or VO₂ max. The weekly baseline and load comparison are local, not Google’s target or training status.',
    sleep: 'The sleep index uses your goal and recorded efficiency. The public API does not include Google’s Sleep Score, adaptive sleep need or sleep debt.',
    health: 'Google Health’s public data API doesn’t currently expose medical records, blood pressure, body responses, mood or cycle history for these read-only dashboards.',
  };
  return (
    <details className="coverage">
      <summary>Data sources &amp; differences from Android</summary>
      <p>{note[section]} Missing readings aren’t counted as zero. Device and account support varies.</p>
      <a href="https://github.com/long2know/google-health-dashboard#android-dashboard-coverage" rel="noopener noreferrer" target="_blank">
        See metric definitions and availability
      </a>
    </details>
  );
}

interface OverviewProps {
  data: HealthData;
  controls?: ReactNode;
  renderWorkout: RenderWorkout;
  connect?: () => void;
  saveLayout: (value: Layout) => Promise<void>;
  saveAndroid: (value: AndroidReadings) => Promise<void>;
}

export function Overview({ data, controls, renderWorkout, connect, saveLayout, saveAndroid }: OverviewProps) {
  const [section, setSection] = useState<Section>('today');
  const [jumpToLog, setJumpToLog] = useState(false);
  const [anchor, setAnchor] = useState<string | null>(null);
  const [selection, select] = useState<Metric | null>(null);
  const [editing, setEditing] = useState(false);
  const [logging, setLogging] = useState(false);
  const [exploring, setExploring] = useState(false);
  const [search, setSearch] = useState('');
  const layout = useMemo(() => data.layout ?? initialLayout(data.grants), [data]);
  const days = useMemo(() => chartDays(data, layout), [data, layout]);
  const earliest = offsetDate(data.today, -89);
  const date = anchor && anchor >= earliest && anchor <= data.today ? anchor : data.today;
  const current = days.find(d => d.date === date);
  const through = { ...data, days: days.filter(d => d.date <= date), today: date };
  const cards = panelKeys(section, data);
  const has = (key: Metric) => hasMetric(key, data.grants);
  const allowed = cards.filter(has);
  const metric = selection && has(selection) ? selection :
    allowed.find(key => through.days.some(day => day[key] != null)) ?? allowed[0];
  const activityProps = { days, date, firstHour: layout.firstHour, lastHour: layout.lastHour };
  const workoutProps = { days, date, miles: !!layout.workoutMiles, renderWorkout };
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
              <button key={key} type="button" disabled={!has(key) && !connect} onClick={() => has(key) ? explore(key) : connect?.()}>
                <span>{metrics[key].label}{metrics[key].grant === 'android' && ' · Manual'}</span>
                <strong>{has(key) ? reading(key, current?.[key]) : `Connect ${permissions[missingGrant(key, data.grants)!].name}`}</strong>
              </button>
            ))}
            {!matches.length && <p>No matching metrics</p>}
          </div>
        </div>
      )}
      {section === 'today' && (
        <div className="today-overview">
          <TodayFocus data={through} layout={layout} cards={cards} selected={metric} explore={explore} edit={edit}
            log={() => setLogging(true)} workouts={() => changeView('fitness', true)} library={library} connect={connect} />
          {has('steps') && <WeekHighlights data={through} explore={(key, day) => { setAnchor(day); explore(key); }} />}
        </div>
      )}
      {tiles.length > 0 && (
        <fieldset className="metrics" data-view={section} aria-label="Key metrics. Select a metric to explore its trend.">
          {tiles.map(key => (
            <MetricTile key={key} metric={key} data={through} section={section} shared={has(key)} selected={key === metric}
              disabled={!has(key) && !connect} onClick={() => has(key) ? explore(key) : connect?.()} />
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
          open={logging} setOpen={setLogging} preview={!connect} explore={explore} />}
        {section === 'fitness' && has('workoutCount') && (
          <ExercisePanel {...workoutProps} jumpToLog={jumpToLog} />
        )}
        {section === 'sleep' && has('sleepMinutes') && <SleepDetails days={days} date={date} />}
        {section === 'health' && <HealthPanel days={days} date={date} grants={data.grants} foodTarget={layout.foodTarget} connect={connect ?? edit} />}
        {section === 'fitness' && has('steps') && <ActivityPanel {...activityProps} />}
        {section === 'health' && has('averageBpm') && <HeartPanel {...activityProps} />}
      </div>
      {metric && <Trend data={through} metric={metric} />}
      <Availability section={section} />
      <WidgetEditor open={editing} close={() => setEditing(false)} data={data} section={section}
        saveLayout={saveLayout} connect={connect} />
    </>
  );
}
