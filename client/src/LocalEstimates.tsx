import { dateLabel, metrics, reading, type Day, type Grant, type Metric, type Section } from './health.ts';
import { metricNotes, offsetDate } from './dashboard.ts';
import { loadBand, loadBands } from './estimates.ts';

interface Props {
  section: Section;
  days: Day[];
  date: string;
  grants: Grant[];
  explore: (metric: Metric) => void;
}

export function LocalEstimates({ section, days, date, grants, explore }: Props) {
  const day = days.find(row => row.date === date);
  if (!day || section === 'health') return null;
  const keys: Metric[] = [];
  const sleep = grants.includes('sleep');
  const heart = grants.includes('metrics');
  const load = grants.includes('activity') && heart;
  if (section === 'today' && sleep && heart) keys.push('estimatedReadiness');
  if (sleep && section !== 'fitness') keys.push('sleepIndex', 'weekSleepGap');
  if (load && section !== 'sleep') keys.push('estimatedCardioLoad');
  if (load && section === 'fitness') keys.push('estimatedWorkoutLoad', 'weeklyLoadReference', 'loadRatio');
  if (!keys.length) return null;
  const monday = offsetDate(date, -((new Date(`${date}T00:00:00Z`).getUTCDay() + 6) % 7));
  const loads = days.filter(row => row.date >= monday && row.date <= date).flatMap(row => row.estimatedCardioLoad ?? []);
  const total = loads.reduce((sum, value) => sum + value, 0);
  const weekly = day.weeklyLoadReference;
  const ratio = day.loadRatio;
  return (
    <section className="phone-values local-estimates" aria-label="Automatic estimates">
      <h2>Automatic estimates</h2>
      <p>Calculated here from Google Health readings. These are not Google’s scores or training advice.</p>
      <div className="phone-cards">
        {keys.map(key => (
          <button key={key} type="button" onClick={() => explore(key)}>
            <span>{metrics[key].label}</span>
            <strong>{day[key] == null ? '—' : reading(key, day[key])}</strong>
            {day[key] == null ? <span>{key === 'estimatedCardioLoad' || key === 'estimatedWorkoutLoad'
              ? 'Needs minute readings' : 'Needs more history'}</span>
              : key === 'loadRatio' && ratio != null ? <span>{ratio > 100 ? 'Above' : ratio < 100 ? 'Below' : 'At'} your baseline</span>
              : (key === 'estimatedReadiness' || key === 'sleepIndex') && <span>out of 100</span>}
          </button>
        ))}
      </div>
      {section === 'fitness' && ratio != null && day.loadRatioDate && (
        <div className="load-range">
          <strong>Training load · {reading('loadRatio', ratio)} of baseline</strong>
          <div aria-hidden="true">
            {loadBands.map((start, i) => <span key={start} data-current={i === loadBand(ratio)}>
              {start}{loadBands[i + 1] != null ? `–${loadBands[i + 1]}` : '+'}%
            </span>)}
          </div>
          <p>Seven days through {dateLabel(day.loadRatioDate)}, compared with the four weeks before them.</p>
        </div>
      )}
      {section === 'fitness' && loads.length > 0 && (
        <p>Since Monday, {dateLabel(monday)}: <strong>{Math.floor(total)}</strong> load · {loads.length} {loads.length === 1 ? 'day' : 'days'} with readings
          {weekly != null && weekly >= 1 && ` · ${Math.round(100 * Math.floor(total) / Math.floor(weekly))}% of weekly baseline`}
          {day.estimatedWorkoutLoad != null && day.estimatedCardioLoad != null &&
            ` · ${Math.max(0, Math.round(day.estimatedCardioLoad - day.estimatedWorkoutLoad))} outside workouts on ${dateLabel(date)}`}
        </p>
      )}
      <details>
        <summary>How these estimates work</summary>
        {keys.map(key => <p key={key}><strong>{metrics[key].label}:</strong> {metricNotes[key]}</p>)}
        {keys.includes('estimatedCardioLoad') && day.loadObservedMinutes != null && <p>
          {day.loadObservedMinutes} minutes of heart rate recorded{day.loadMaxBpm && ` · ${Math.round(day.loadMaxBpm)} bpm maximum used for the estimate`}.
        </p>}
      </details>
    </section>
  );
}
