import { useMemo, useState, type ReactNode } from 'react';
import { Button } from '@fluentui/react-components';
import {
  HeartPulse24Regular, LockClosed16Regular, Map24Regular, Pulse24Regular, Settings20Regular,
  Steps24Regular, Timer24Regular, WeatherMoon24Regular, ChevronLeft20Regular, ChevronRight20Regular,
  Food24Regular, LeafTwo24Regular, Home20Regular, PersonRunning20Regular, WeatherMoon20Regular,
  HeartPulse20Regular, Target24Regular, CalendarLtr20Regular, DataTrending24Regular,
} from '@fluentui/react-icons';
import { dateLabel, metrics, permissions, reading, segments, seriesFor } from './health.ts';
import type { AndroidReadings, Day, HealthData, Layout, Metric, Section } from './health.ts';
import { chartDays, goalProgress, hasWorkoutWidget, initialLayout, matchingMetrics, offsetDate, panelKeys, sections } from './dashboard.ts';
import { WidgetEditor } from './WidgetEditor.tsx';
import { Trend } from './Trend.tsx';
import { SleepPanel } from './SleepPanel.tsx';
import { ExercisePanel, RecentWorkouts, type RenderWorkout } from './ExercisePanel.tsx';
import { HealthPanel, RecoveryPanel } from './HealthPanel.tsx';
import { ActivityPanel, HeartPanel } from './ActivityPanel.tsx';
import { PhoneReadings } from './AndroidReadings.tsx';
import { LocalEstimates } from './LocalEstimates.tsx';

const icons: Partial<Record<Metric, typeof Steps24Regular>> = {
  steps: Steps24Regular,
  distanceMeters: Map24Regular,
  activeZoneMinutes: Timer24Regular,
  sleepMinutes: WeatherMoon24Regular,
  restingBpm: HeartPulse24Regular,
  hrvMs: Pulse24Regular,
};
const categoryIcons = {
  activity: DataTrending24Regular, sleep: WeatherMoon24Regular, metrics: HeartPulse24Regular,
  nutrition: Food24Regular, mindfulness: LeafTwo24Regular, ecg: Pulse24Regular, rhythm: HeartPulse24Regular,
  android: DataTrending24Regular, location: Map24Regular,
};
const sectionIcons = { today: Home20Regular, fitness: PersonRunning20Regular, sleep: WeatherMoon20Regular, health: HeartPulse20Regular };

function MiniChart({ metric, values }: { metric: Metric; values: (number | null)[] }) {
  const recorded = values.filter(v => v !== null);
  if (!recorded.length) return null;
  const baseline = metrics[metric].chart === 'line' ? Math.min(...recorded) - 3 : 0;
  const max = Math.max(...recorded) - baseline || 1;
  const x = (i: number) => 5 + i * 12;
  const y = (v: number) => 36 - (v - baseline) / max * 32;
  return (
    <svg aria-hidden="true" viewBox="0 0 82 40" className="mini-chart">
      {metrics[metric].chart === 'bar' ? values.map((v, i) => v !== null && (
        <rect key={i} x={x(i) - 4} y={y(v)} width="8" height={Math.max(2, 37 - y(v))} rx="4"
          opacity={i === 6 ? 1 : .45} fill="currentColor" />
      )) : segments(values).map(line => (
        <g key={line[0]!.index}>
          <polyline points={line.map(p => `${x(p.index)},${y(p.value)}`).join(' ')}
            stroke="currentColor" fill="none" strokeWidth="2.5" strokeLinejoin="round" strokeLinecap="round" />
          <circle cx={x(line.at(-1)!.index)} cy={y(line.at(-1)!.value)} r="3" fill="currentColor" />
        </g>
      ))}
    </svg>
  );
}

function PrimaryGoal({ day, layout, edit }: { day?: Day; layout: Layout; edit: () => void }) {
  const amount = day?.[layout.primary];
  const progress = goalProgress(amount, layout.target);
  return (
    <button type="button" className="goal-card" onClick={edit} data-category={metrics[layout.primary].grant}
      aria-label={`Edit primary goal: ${metrics[layout.primary].label}, ${reading(layout.primary, layout.target)}`}>
      <span className="goal-ring">
        <svg viewBox="0 0 120 120" aria-hidden="true">
          <circle cx="60" cy="60" r="51" fill="none" stroke="var(--control)" strokeWidth="11" />
          {progress != null && progress > 0 && (
            <circle cx="60" cy="60" r="51" fill="none" stroke="var(--accent)" strokeWidth="11" pathLength="100"
              strokeLinecap="round" transform="rotate(-90 60 60)" strokeDasharray={`${Math.min(progress, 100)} 100`} />
          )}
        </svg>
        <strong>{progress == null ? '—' : `${progress}%`}</strong>
      </span>
      <span className="goal-text">
        <span><Target24Regular /> Primary goal</span>
        <strong>{metrics[layout.primary].label}</strong>
        <span>{reading(layout.primary, amount)} of {reading(layout.primary, layout.target)}</span>
        {progress != null && progress >= 100 && <strong className="achieved">Goal reached</strong>}
      </span>
    </button>
  );
}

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
  const [exploring, setExploring] = useState(false);
  const [search, setSearch] = useState('');
  const layout = useMemo(() => data.layout ?? initialLayout(data.grants), [data]);
  const days = useMemo(() => chartDays(data, layout), [data, layout]);
  const earliest = offsetDate(data.today, -89);
  const date = anchor && anchor >= earliest && anchor <= data.today ? anchor : data.today;
  const current = days.find(d => d.date === date);
  const through = { ...data, days: days.filter(d => d.date <= date), today: date };
  const cards = panelKeys(section, data);
  const has = (key: Metric) => metrics[key].grant === 'android' || data.grants.includes(metrics[key].grant);
  const allowed = cards.filter(has);
  const metric = selection && has(selection) ? selection :
    allowed.find(key => through.days.some(day => day[key] != null)) ?? allowed[0];
  const activityProps = { days, date, firstHour: layout.firstHour, lastHour: layout.lastHour };
  const workoutProps = { days, date, miles: !!layout.workoutMiles, renderWorkout };
  const edit = () => setEditing(true);
  const matches = exploring ? matchingMetrics(search) : [];
  function changeView(tab: Section, openLog = false) {
    setSection(tab);
    setJumpToLog(openLog);
    select(null);
    setExploring(false);
    setSearch('');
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
  const focus = (
    <fieldset className="metrics" aria-label="Key metrics. Select a metric to explore its trend.">
      {cards.map(key => {
        const config = metrics[key];
        const Icon = icons[key] ?? categoryIcons[config.grant];
        const { values } = seriesFor(through, 7, key);
        const value = values.at(-1) ?? null;
        const shared = allowed.includes(key);
        return (
          <button key={key} className="metric-card" type="button" data-metric={key} data-category={config.grant}
            aria-pressed={key === metric} aria-controls={shared ? 'trend' : undefined}
            disabled={!shared && !connect} aria-label={!shared ? `Grant access to ${config.label}` : undefined}
            onClick={() => shared ? explore(key) : connect?.()}>
            <span className="metric-name"><span className="tile"><Icon /></span>{config.label}{config.grant === 'android' && ' · Manual'}</span>
            <span className="metric-value">
              {shared ? (
                <>
                  {value === null ? <span>No reading</span> : <strong>{reading(key, value)}</strong>}
                  <MiniChart metric={key} values={values} />
                </>
              ) : <span><LockClosed16Regular /> Not shared</span>}
            </span>
          </button>
        );
      })}
    </fieldset>
  );
  return (
    <>
      <div className="dashboard-bar">
        <nav aria-label="Dashboard views">
          {(Object.keys(sections) as Section[]).map(tab => {
            const Icon = sectionIcons[tab];
            return (
              <button type="button" key={tab} aria-current={tab === section ? 'page' : undefined}
                onClick={() => changeView(tab)}><Icon />{sections[tab]}</button>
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
      <div className="overview-head">
        <div>
          <h1>{section === 'today' ? date === data.today ? 'Today’s overview' : 'Day overview' : sections[section]}</h1>
          <p>{dateLabel(date, { dateStyle: 'full' })} · {data.timeZone}</p>
        </div>
        {controls}
      </div>
      <div className="metric-head">
        <h2>{section === 'today' ? 'Focus metrics' : 'Key metrics'}</h2>
        <div>
          <Button appearance="subtle" aria-expanded={exploring} aria-controls="metric-library" onClick={() => setExploring(!exploring)}>
            {exploring ? 'Hide metrics' : 'All metrics'}
          </Button>
          <Button appearance="subtle" icon={<Settings20Regular />} onClick={edit}>Customize</Button>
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
                <strong>{has(key) ? reading(key, current?.[key]) : `Connect ${permissions[metrics[key].grant].name}`}</strong>
              </button>
            ))}
            {!matches.length && <p>No matching metrics</p>}
          </div>
        </div>
      )}
      <div className={section === 'today' && has(layout.primary) ? 'focus-group' : 'metrics-only'}>
        {section === 'today' && has(layout.primary) && <PrimaryGoal day={current} layout={layout} edit={edit} />}
        {focus}
      </div>
      <div className="dashboard-sections">
        {has('workoutCount') && hasWorkoutWidget(section, layout) && (
          <RecentWorkouts {...workoutProps} openLog={() => changeView('fitness', true)} />
        )}
        <LocalEstimates days={days} date={date} grants={data.grants} section={section} explore={explore} />
        {section === 'today' && <RecoveryPanel days={days} date={date} grants={data.grants} />}
        {section === 'today' && <PhoneReadings key={date} date={date} days={days} save={saveAndroid} preview={!connect} explore={explore} />}
        {section === 'fitness' && has('workoutCount') && (
          <ExercisePanel {...workoutProps} jumpToLog={jumpToLog} />
        )}
        {section === 'sleep' && has('sleepMinutes') && <SleepPanel days={days} date={date} />}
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
