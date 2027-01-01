import { useLayoutEffect, useMemo, type ReactNode } from 'react';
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
import { useNavigation } from './navigation.tsx';
import { routeCorrections, trendRoute } from './routes.ts';

const sectionIcons = { today: Home20Regular, fitness: PersonRunning20Regular, sleep: WeatherMoon20Regular, health: HeartPulse20Regular };

export function DashboardTabs() {
  const { route, link } = useNavigation();
  return (
    <nav aria-label="Dashboard views">
      {(Object.keys(sections) as Section[]).map(tab => {
        const Icon = sectionIcons[tab];
        return (
          <a key={tab} aria-current={!route.profile && tab === route.section ? 'page' : undefined}
            {...link({ section: tab }, { scroll: 'top' })}><span><Icon /></span>{sections[tab]}</a>
        );
      })}
    </nav>
  );
}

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
  saveLayout: (value: Layout) => Promise<void>;
  saveAndroid: (value: AndroidReadings) => Promise<void>;
}

export function Overview({ data, api, controls, renderWorkout, connect, openProfile, saveLayout, saveAndroid }: OverviewProps) {
  const { route, navigate, link, close } = useNavigation();
  useLayoutEffect(() => {
    const correction = routeCorrections(route, data);
    if (correction) navigate(correction, { replace: true });
  }, [route, data, navigate]);
  const { section, metric: selection, library: exploring = false, query: search = '' } = route;
  const anchor = route.date ?? null;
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
    earliest: !connect ? earliest : data.strava ? undefined : coveredFrom ?? undefined,
  };
  const edit = () => navigate({ panel: 'customize' }, { modal: true });
  const log = () => navigate({ panel: 'log' }, { modal: true });
  const closePanel = () => close({ panel: undefined });
  const matches = exploring ? matchingMetrics(search) : [];
  const tiles = section === 'today' ? cards.slice(3) : cards;
  function library() {
    navigate({ library: true }, { scroll: 'library' });
  }
  function explore(key: Metric, day?: string) {
    navigate(trendRoute(key, day), { scroll: 'trend' });
  }
  return (
    <>
      <div className="dashboard-bar">
        <DashboardTabs />
        <div className="date-picker">
          <Button icon={<ChevronLeft20Regular />} aria-label="Previous day" disabled={date === earliest}
            onClick={() => navigate({ date: offsetDate(date, -1) })} />
          <input type="date" aria-label="Dashboard date" min={earliest} max={data.today} value={date}
            onChange={event => {
              const next = event.target.value;
              if (next >= earliest && next <= data.today) navigate({ date: next });
            }} />
          <Button icon={<ChevronRight20Regular />} aria-label="Next day" disabled={date === data.today}
            onClick={() => navigate({ date: offsetDate(date, 1) })} />
          <Button appearance="subtle" icon={<CalendarLtr20Regular />} aria-label="Jump to today"
            title="Jump to today" onClick={() => navigate({ date: undefined })} />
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
          <Button appearance="subtle" aria-expanded={exploring} aria-controls="metric-library"
            onClick={() => exploring ? navigate({ library: undefined }) : library()}>
            {exploring ? 'Hide metrics' : 'All metrics'}
          </Button>
          <Button as="a" {...link({ panel: 'customize' }, { modal: true })} className="edit-widgets"
            appearance="subtle" icon={<Edit20Regular />}>Customize</Button>
        </div>
      </div>
      {exploring && (
        <div id="metric-library" className="metric-library">
          <input type="search" aria-label="Find a metric" value={search} maxLength={80}
            onChange={e => navigate({ query: e.target.value }, { replace: true })}
            placeholder="Find a metric, like steps or oxygen" />
          <div>
            {matches.map(key => has(key) ? (
              <a key={key} {...link(trendRoute(key), { scroll: 'trend' })}>
                <span>{metrics[key].label}{readingSource(key, current)}</span>
                <strong>{reading(key, current[key], layout.workoutMiles)}</strong>
              </a>
            ) : (
              <button key={key} type="button" disabled={!connect} onClick={() => connectMetric(key)}>
                <span>{metrics[key].label}</span>
                <strong>Connect {permissions[missingGrant(key, data.grants)!].name}</strong>
              </button>
            ))}
            {!matches.length && <p>No matching metrics</p>}
          </div>
        </div>
      )}
      {section === 'today' && (
        <div className="today-overview">
          <TodayFocus data={through} layout={layout} cards={cards} selected={metric} explore={explore} edit={edit}
            connect={connect && connectMetric} />
          {has('steps') && date === data.today && <StepLeaderboard data={data} api={api} />}
          {has('steps') && <WeekHighlights data={through} explore={explore} />}
        </div>
      )}
      {tiles.length > 0 && (
        <fieldset className="metrics" data-view={section} aria-label="Key metrics. Select a metric to explore its trend.">
          {tiles.map(key => (
            <MetricTile key={key} metric={key} data={charts} section={section} shared={has(key)} selected={key === metric}
              disabled={!has(key) && !connect} onClick={() => connectMetric(key)} />
          ))}
        </fieldset>
      )}
      <div className="dashboard-sections">
        {section === 'today' && has('sleepMinutes') && current?.sleepSession && (
          <SleepTracked days={days} date={date} sleepTarget={layout.sleepTarget} />
        )}
        {has('workoutCount') && hasWorkoutWidget(section, layout) && (
          <RecentWorkouts {...workoutProps} />
        )}
        <LocalEstimates days={days} date={date} grants={data.grants} section={section} explore={explore} />
        {section === 'today' && <RecoveryPanel days={days} date={date} grants={data.grants} />}
        {section === 'today' && <PhoneReadings key={date} date={date} days={days} save={saveAndroid}
          open={route.panel === 'log'} setOpen={open => open ? log() : closePanel()} preview={!connect} explore={explore} imperial={layout.workoutMiles} />}
        {section === 'fitness' && has('workoutCount') && (
          <>
            {api && (
              <div className="workout-history">
                <p>{data.strava
                  ? `Strava: ${data.strava.imported.toLocaleString()} imported · ${data.strava.matched.toLocaleString()} matched to Google · ${(data.strava.imported - data.strava.matched).toLocaleString()} standalone`
                  : data.endurain
                  ? `Endurain: ${data.endurain.imported.toLocaleString()} imported · ${data.endurain.matched.toLocaleString()} matched to Google · ${(data.endurain.imported - data.endurain.matched).toLocaleString()} standalone`
                  : data.exerciseFrom && data.exerciseFrom <= date
                  ? `Google workouts checked ${dateLabel(data.exerciseFrom, { dateStyle: 'medium' })} – ${dateLabel(data.exerciseThrough ?? data.today, { dateStyle: 'medium' })}.`
                  : 'Missing workouts? Check syncs or import older history.'}</p>
                <Button as="a" {...link({ panel: 'history' }, { modal: true })} appearance="subtle"
                  icon={<History20Regular />}>Manage history</Button>
              </div>
            )}
            <ExercisePanel {...workoutProps} />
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
      <WidgetEditor open={route.panel === 'customize'} close={closePanel} data={data} section={section}
        saveLayout={saveLayout} connect={connect} />
    </>
  );
}
