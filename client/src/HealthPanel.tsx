import type { ReactNode } from 'react';
import { Button } from '@fluentui/react-components';
import {
  BowlSalad24Regular, DataLine24Regular, HeartPulse24Regular, LeafTwo24Regular,
  LockClosed24Regular, Pulse24Regular, WeatherMoon24Regular,
} from '@fluentui/react-icons';
import { dateLabel, kgPerPound, metrics, permissions, reading, readingSource, type Day, type Grant, type Metric } from './health.ts';
import { recoverySignals, wellnessSummary } from './wellness.ts';
import './wellness.css';

type PanelProps = { days: Day[]; date: string; grants: Grant[] };
type Summary = ReturnType<typeof wellnessSummary>;
const decimal = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });
const signed = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2, signDisplay: 'exceptZero' });
const whole = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0, signDisplay: 'exceptZero' });
const labels: Partial<Record<Metric, string>> = {
  restingBpm: 'Resting heart rate (RHR)', hrvMs: 'Heart rate variability (HRV)',
  oxygenPercent: 'Oxygen saturation (SpO₂)', skinTemperatureDelta: 'Skin temperature Δ',
  bmi: 'BMI', carbsGrams: 'Carbs',
};

function amount(metric: Metric, value: number | null, imperial = false) {
  if (value == null) return <span className="wellness-missing" title="No reading">—</span>;
  if (metric === 'restingBpm' || metric === 'hrvMs') return `${decimal.format(value)} ${metrics[metric].unit}`;
  if (metric === 'mindfulMinutes' && value > 0 && value < 1) return '<1 min';
  return reading(metric, value, imperial);
}

function difference(metric: Metric, value: number, imperial = false) {
  const unit = metrics[metric].unit;
  if (unit === 'time') return `${whole.format(value)} min`;
  if (unit === '%') return `${signed.format(value)} pts`;
  if (unit === 'kg' && imperial) return `${signed.format(value / kgPerPound)} lb`;
  return unit === 'BMI' ? signed.format(value) : `${signed.format(value)} ${unit}`;
}

function Heading({ icon, title, detail }: { icon: ReactNode; title: string; detail: string }) {
  return (
    <div className="wellness-heading">
      <span className="tile" aria-hidden="true">{icon}</span>
      <div><h2>{title}</h2><p>{detail}</p></div>
    </div>
  );
}

function BaselineNote({ date }: { date: string }) {
  return (
    <p>Local baseline = sum of daily readings ÷ days recorded in the previous 30 days.
      {' '}Missing readings and {date} are excluded. Change = {date} reading − baseline.</p>
  );
}

export function RecoveryPanel({ days, date, grants }: PanelProps) {
  const signals = recoverySignals(days, date, grants);
  if (!signals.length) return null;
  const label = dateLabel(date);
  return (
    <section className="wellness-card wellness-recovery">
      <Heading icon={<WeatherMoon24Regular />} title="Recovery signals" detail={`${label} · Local 30-day comparison`} />
      <dl className="wellness-signals">
        {signals.map(({ metric, value, average, change, count }) => (
          <div key={metric} data-metric={metric}>
            <dt>{metrics[metric].label}</dt>
            <dd>{amount(metric, value)}
              {change != null && <span className="wellness-change">{difference(metric, change)}</span>}
            </dd>
            <dd className="wellness-caption">{average == null ? 'No baseline yet'
              : <>Baseline: {amount(metric, average)} · {count} {count === 1 ? 'day' : 'days'}</>}</dd>
          </div>
        ))}
      </dl>
      <BaselineNote date={label} />
    </section>
  );
}

function Vitals({ rows, date }: { rows: NonNullable<Summary['vitals']>; date: string }) {
  return (
    <section className="wellness-card wellness-vitals">
      <Heading icon={<HeartPulse24Regular />} title="Vitals" detail="30-day personal comparison · Calculated locally" />
      <table className="wellness-table">
        <thead><tr><th scope="col">Vital</th><th scope="col">{date}</th>
          <th scope="col">Baseline</th><th scope="col">Change</th></tr></thead>
        <tbody>
          {rows.map(({ metric, value, average, change, count }) => {
            const skin = metric === 'skinTemperatureDelta';
            const format = (n: number | null) => n == null ? '—' : (skin ? signed : decimal).format(n);
            return (
              <tr key={metric}>
                <th scope="row">{labels[metric] ?? metrics[metric].label}
                  <small>{skin ? '°C' : metrics[metric].unit}</small></th>
                <td data-label={date}><strong>{format(value)}</strong></td>
                <td data-label="Baseline">{format(average)}<small>{count}/30 days</small></td>
                <td data-label="Change">{change == null ? '—' : <span className="wellness-change">
                  {metric === 'oxygenPercent' ? difference(metric, change) : signed.format(change)}
                </span>}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
      <div>
        <BaselineNote date={date} />
        <p>Skin temperature Δ = nightly skin temperature − Google Health’s baseline.
          {' '}It may be unavailable during calibration.</p>
      </div>
    </section>
  );
}

function BodyTrends({ rows, date, imperial, days }: { rows: NonNullable<Summary['body']>; date: string; imperial?: boolean; days: Day[] }) {
  return (
    <section className="wellness-card wellness-body">
      <Heading icon={<DataLine24Regular />} title="Body trends" detail={`Latest readings in the 30 days through ${date}`} />
      <dl className="wellness-measures">
        {rows.map(({ metric, latest, since, change }) => (
          <div key={metric}>
            <dt>{labels[metric] ?? metrics[metric].label}{latest && readingSource(metric, days.find(d => d.date === latest.date))}
              {latest && <time dateTime={latest.date}>{dateLabel(latest.date)}</time>}
            </dt>
            <dd>{amount(metric, latest?.value ?? null, imperial)}</dd>
            <dd className="wellness-caption">{since && change != null
              ? <><strong>{difference(metric, change, imperial)}</strong> since {dateLabel(since)}</>
              : latest ? 'One reading' : 'No readings'}</dd>
          </div>
        ))}
      </dl>
      <p>BMI uses weight and height in metric units regardless of display units. Lean mass uses Withings fat-free
        mass or a calculation from weight and body fat within the same source.</p>
    </section>
  );
}

function Food({ food, date }: { food: NonNullable<Summary['food']>; date: string }) {
  const { consumed, target, remaining, water, energy, macros, fiber } = food;
  const split = macros.every(m => m.percent != null);
  return (
    <section className="wellness-card wellness-food">
      <Heading icon={<BowlSalad24Regular />} title="Food & water" detail={`Daily totals · ${date}`} />
      <dl className="wellness-facts">
        <div><dt>Total consumed</dt><dd>{amount('foodCalories', consumed)}</dd></div>
        {target != null && (
          <div>
            <dt>{remaining != null && remaining < 0 ? 'Over target' : 'Remaining'}</dt>
            <dd>{amount('foodCalories', remaining == null ? null : Math.abs(remaining))}</dd>
            <dd className="wellness-caption">Target: {reading('foodCalories', target)}</dd>
          </div>
        )}
        <div><dt>Water</dt><dd>{amount('waterMl', water)}</dd></div>
      </dl>
      {energy && (
        <dl className="wellness-energy">
          <div><dt>Total energy burned</dt><dd>{amount('totalCalories', energy.burned)}</dd></div>
          <div><dt>Net energy (consumed − burned)</dt>
            <dd>{energy.net == null ? '—' : `${whole.format(energy.net)} kcal`}</dd></div>
        </dl>
      )}
      {food.meals.length > 0 && (
        <details className="meal-totals">
          <summary>Energy by meal</summary>
          <dl className="wellness-energy">
            {food.meals.map(([meal, kcal]) => <div key={meal}><dt>{meal}</dt><dd>{reading('foodCalories', kcal)}</dd></div>)}
          </dl>
        </details>
      )}
      <div className="wellness-macros">
        <h3>Macronutrients &amp; fiber</h3>
        {split && (
          <div className="wellness-split" aria-hidden="true">
            {macros.map(({ metric, percent }) => (
              <span key={metric} data-nutrient={metric} style={{ width: `${percent}%` }} />
            ))}
          </div>
        )}
        <dl>
          {macros.map(({ metric, grams, percent }) => (
            <div key={metric} data-nutrient={metric}>
              <dt>{labels[metric] ?? metrics[metric].label}</dt>
              <dd>{amount(metric, grams)}</dd>
              {percent != null && <dd className="wellness-caption">{decimal.format(percent)}%</dd>}
            </div>
          ))}
          <div><dt>Fiber</dt><dd>{amount('fiberGrams', fiber)}</dd></div>
        </dl>
        <p>{split ? 'Estimated energy split: 4 kcal/g for carbs and protein, 9 kcal/g for fat. Fiber is not counted again.'
          : 'Energy shares need all three macros and a nonzero total.'}</p>
      </div>
    </section>
  );
}

function Mindfulness({ data, date }: { data: NonNullable<Summary['mindfulness']>; date: string }) {
  return (
    <section className="wellness-card wellness-mind">
      <Heading icon={<LeafTwo24Regular />} title="Mindfulness" detail={`30 days through ${date} · Pauses excluded`} />
      <dl className="wellness-facts">
        <div><dt>{date}</dt><dd>{amount('mindfulMinutes', data.value)}</dd></div>
        <div><dt>30-day total</dt><dd>{amount('mindfulMinutes', data.total)}</dd></div>
        <div><dt>Days with practice</dt><dd>{data.days ?? '—'}</dd></div>
      </dl>
    </section>
  );
}

function HeartRecords({ records, date }: { records: Summary['records']; date: string }) {
  return (
    <section className="wellness-card wellness-records">
      <Heading icon={<Pulse24Regular />} title="Heart records" detail={`Counts through ${date} · A dash means no synced record`} />
      <table className="wellness-table">
        <thead><tr><th scope="col">Record</th><th scope="col">{date}</th><th scope="col">30 days</th></tr></thead>
        <tbody>
          {records.map(({ metric, value, total }) => (
            <tr key={metric}>
              <th scope="row">{metrics[metric].label}</th>
              <td>{amount(metric, value)}</td><td><strong>{amount(metric, total)}</strong></td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}

export function HealthPanel({ days, date, grants, foodTarget, connect, imperial }: PanelProps & {
  foodTarget: number | null; connect: () => void; imperial?: boolean;
}) {
  const { vitals, body, food, mindfulness, records } = wellnessSummary(days, date, grants, foodTarget);
  const label = dateLabel(date);
  const categories: Grant[] = ['metrics', 'nutrition', 'mindfulness', 'ecg', 'rhythm'];
  if (food) categories.push('activity');
  const missing = categories.filter(grant => !grants.includes(grant));
  return (
    <div className="wellness-panels">
      {(vitals || body) && (
        <div className="wellness-pair">
          {vitals && <Vitals rows={vitals} date={label} />}
          {body && <BodyTrends rows={body} date={label} imperial={imperial} days={days} />}
        </div>
      )}
      {(food || mindfulness || records.length > 0) && (
        <div className="wellness-pair">
          {food && <Food food={food} date={label} />}
          {(mindfulness || records.length > 0) && (
            <div className="wellness-stack">
              {mindfulness && <Mindfulness data={mindfulness} date={label} />}
              {records.length > 0 && <HeartRecords records={records} date={label} />}
            </div>
          )}
        </div>
      )}
      {missing.length > 0 && (
        <aside className="wellness-access">
          <LockClosed24Regular aria-hidden="true" />
          <p><strong>Not shared:</strong> {missing.map(key => permissions[key].name).join(', ')}</p>
          <Button type="button" onClick={connect}>Review permissions</Button>
        </aside>
      )}
    </div>
  );
}
