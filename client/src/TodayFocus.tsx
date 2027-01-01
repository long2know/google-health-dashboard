import { useId } from 'react';
import {
  Add20Regular, DataTrending24Regular, HeartPulse24Regular, LockClosed16Regular, PersonRunning20Regular,
  Search20Regular, Steps24Regular, WeatherMoon24Regular,
} from '@fluentui/react-icons';
import { dateLabel, metrics, reading, readingSource, type Day, type HealthData, type Layout, type Metric } from './health.ts';
import { goalProgress, hasMetric, offsetDate, scoreBand } from './dashboard.ts';
import { activityWeek, weeklyZoneGoal } from './activity.ts';
import { useNavigation } from './navigation.tsx';
import { trendRoute } from './routes.ts';
import './today.css';

interface Props {
  data: HealthData;
  layout: Layout;
  cards: Metric[];
  selected?: Metric;
  explore: (key: Metric) => void;
  edit: () => void;
  connect?: (metric: Metric) => void;
}

function GoalRing({ label, detail, percent, click, action }: {
  label: string; detail: string; percent: number | null; click: () => void; action: string;
}) {
  const id = useId();
  const amount = percent == null ? '—' : `${percent.toLocaleString('en-US')}%`;
  return (
    <button className="today-ring" type="button" onClick={click} aria-label={`${action}: ${label}, ${amount}, ${detail}`}>
      <svg viewBox="0 0 200 200" aria-hidden="true">
        <defs>
          <path id={`${id}-top`} d="M45 100a55 55 0 0 1 110 0" />
          <path id={`${id}-bottom`} d="M43 100a57 57 0 0 0 114 0" />
        </defs>
        <circle cx="100" cy="100" r="82" stroke="var(--ring-base)" strokeWidth="32" fill="none" />
        {percent != null && percent > 0 && <circle cx="100" cy="100" r="82" stroke="var(--ring-fill)" fill="none"
          pathLength="100" strokeWidth="32" strokeLinecap="round" transform="rotate(90 100 100)"
          strokeDasharray={`${Math.min(100, percent)} 100`} />}
        <text textAnchor="middle" fontWeight="700" fontSize={label.length > 18 ? 11 : 14} fill="var(--ink)">
          <textPath href={`#${id}-top`} startOffset="50%">{label}</textPath>
        </text>
        <text x="100" y="112" textAnchor="middle" fontSize={amount.length > 5 ? 26 : 37} fontWeight="750" fill="var(--ink)">{amount}</text>
        <text textAnchor="middle" fontSize={detail.length > 17 ? 10 : 14} fontWeight="700" fill="var(--ring-fill)">
          <textPath href={`#${id}-bottom`} startOffset="50%">{detail}</textPath>
        </text>
      </svg>
    </button>
  );
}

function FocusPill({ metric, day, layout, selected, shared, connect }: {
  metric: Metric; day?: Day; layout: Layout; selected?: Metric; shared: boolean;
  connect: Props['connect'];
}) {
  const { link } = useNavigation();
  const config = metrics[metric];
  const value = shared ? day?.[metric] : null;
  const amount = shared ? reading(metric, value, layout.workoutMiles) : 'Not shared';
  const sleep = metric === 'mainSleepMinutes' || metric === 'sleepMinutes';
  const readiness = metric === 'estimatedReadiness' || metric === 'readiness';
  const goal = layout.primary === metric ? layout.target : sleep ? layout.sleepTarget : readiness ? 100 : null;
  const progress = goal ? goalProgress(value, goal) : null;
  const Icon = sleep ? WeatherMoon24Regular : metric === 'steps' ? Steps24Regular
    : config.grant === 'metrics' ? HeartPulse24Regular : DataTrending24Regular;
  const label = metric === 'estimatedReadiness' ? 'Readiness · est.' :
    config.label + readingSource(metric, day);
  const score = shared && metric === 'mainSleepMinutes' && day?.sleepScore != null ? `${day.sleepScore} · ${scoreBand('sleepScore', day.sleepScore)} · manual`
    : shared && metric === 'mainSleepMinutes' && day?.sleepIndex != null ? `Index ${day.sleepIndex} · local` : null;
  const content = (
    <>
      {progress != null && <i aria-hidden="true" style={{ width: `${Math.min(progress, 100)}%` }} />}
      <span className="focus-symbol">{shared ? <Icon /> : <LockClosed16Regular />}</span>
      <span>
        {!score && <span>{label}</span>}
        <strong>{amount}</strong>
        {score && <span>{score}</span>}
      </span>
    </>
  );
  return shared ? (
    <a {...link(trendRoute(metric), { scroll: 'trend' })} className="focus-pill" data-metric={metric}
      aria-current={metric === selected || undefined} aria-controls="trend"
      aria-label={score ? `${label}, ${amount}, ${score}` : undefined}>{content}</a>
  ) : <button type="button" className="focus-pill" data-metric={metric}
    disabled={!connect} onClick={() => connect?.(metric)}>{content}</button>;
}

export function TodayFocus({ data, layout, cards, selected, explore, edit, connect }: Props) {
  const { route, navigate, link } = useNavigation();
  const day = data.days.at(-1);
  const activity = data.grants.includes('activity');
  const primary = layout.primary;
  const choices = [];
  if (hasMetric('weeklyCardio', data.grants) && day?.weekGoal && day.weekLoad != null) {
    choices.push({ key: 'weeklyCardio' as const, label: 'Est. weekly cardio', detail: `${day.weekLoad} of ${day.weekGoal}`,
      percent: goalProgress(day.weekLoad, day.weekGoal), action: 'Explore', click: () => explore('weeklyCardio') });
  }
  if (hasMetric(primary, data.grants, data)) {
    const value = day?.[primary];
    const amount = value == null ? '—' : reading(primary, value, layout.workoutMiles);
    choices.push({ key: primary, label: metrics[primary].label,
      detail: `${amount} of ${reading(primary, layout.target, layout.workoutMiles)}`,
      percent: goalProgress(value, layout.target), action: 'Edit primary goal', click: edit });
  }
  if (activity && primary !== 'activeZoneMinutes') {
    const earned = activityWeek(data.days, data.today).activeZoneMinutes.total;
    choices.push({ key: 'activeZoneMinutes' as const, label: '7-day zone minutes',
      detail: `${earned == null ? '—' : Math.round(earned)} of ${weeklyZoneGoal}`, percent: goalProgress(earned, weeklyZoneGoal),
      action: 'Explore', click: () => explore('activeZoneMinutes') });
  }
  const active = choices.find(item => item.key === route.ring) ?? choices[0];
  return (
    <section className="today-focus" aria-label="Focus metrics">
      <div className="focus-summary">
        {active && <GoalRing label={active.label} detail={active.detail} percent={active.percent} action={active.action} click={active.click} />}
        <div className="focus-stack">
          {cards.slice(0, 3).map(metric => (
            <FocusPill key={metric} metric={metric} day={day} layout={layout} selected={selected}
              shared={hasMetric(metric, data.grants, data)} connect={connect} />
          ))}
        </div>
      </div>
      {choices.length > 1 && (
        <fieldset className="goal-switch" aria-label="Goal ring">
          {choices.map(choice => <button type="button" key={choice.key} title={choice.label} aria-label={choice.label}
            aria-pressed={active === choice} onClick={() => navigate({ ring: choice.key })} />)}
        </fieldset>
      )}
      <div className="today-actions">
        <a {...link({ panel: 'log' }, { modal: true })}><Add20Regular />Log</a>
        {hasMetric('workoutCount', data.grants, data) && <a {...link({ section: 'fitness', workouts: { all: true } }, { scroll: 'workouts' })}>
          <PersonRunning20Regular />Workouts</a>}
        <a {...link({ library: true }, { scroll: 'library' })}><Search20Regular />Data</a>
      </div>
    </section>
  );
}

export function WeekHighlights({ data, explore }: { data: HealthData; explore: (key: Metric, date: string) => void }) {
  const { route, navigate } = useNavigation();
  const showLoad = hasMetric('estimatedCardioLoad', data.grants);
  const load = showLoad && route.highlights === 'load';
  const key = showLoad && load ? 'estimatedCardioLoad' : 'steps';
  const start = offsetDate(data.today, -((new Date(data.today).getUTCDay() + 6) % 7));
  const days = data.days.filter(day => day.date >= start && day.date <= data.today && day[key] != null);
  const leaders = days.sort((a, b) => b[key]! - a[key]!).slice(0, 3);
  return (
    <section className="weekly-highlights">
      <div className="week-heading">
        <h2>This week’s best days</h2>
        {showLoad && (
          <fieldset aria-label="Compare this week">
            <button type="button" aria-pressed={!load} onClick={() => navigate({ highlights: undefined })}>Steps</button>
            <button type="button" aria-pressed={load} onClick={() => navigate({ highlights: 'load' })}>Est. cardio load</button>
          </fieldset>
        )}
      </div>
      <ol>
        {leaders.map((day, i) => (
          <li key={day.date}>
            <button type="button" onClick={() => explore(key, day.date)}>
              <span>{i + 1}</span>
              <span>{dateLabel(day.date, { weekday: 'short', month: 'short', day: 'numeric' })}</span>
              <strong>{reading(key, day[key])}</strong>
            </button>
          </li>
        ))}
      </ol>
      {!leaders.length && <p>No readings yet this week.</p>}
    </section>
  );
}
