import { useState, type ReactNode } from 'react';
import {
  HeartPulse24Regular, LockClosed16Regular, Map24Regular, Pulse24Regular,
  Steps24Regular, Timer24Regular, WeatherMoon24Regular,
} from '@fluentui/react-icons';
import { dateLabel, metricKeys, metrics, reading, segments, seriesFor } from './health.ts';
import type { HealthData, Metric } from './health.ts';
import { Trend } from './Trend.tsx';

const icons = {
  steps: Steps24Regular,
  distanceMeters: Map24Regular,
  activeZoneMinutes: Timer24Regular,
  sleepMinutes: WeatherMoon24Regular,
  restingBpm: HeartPulse24Regular,
  hrvMs: Pulse24Regular,
};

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

export function Overview({ data, controls }: { data: HealthData; controls?: ReactNode }) {
  const [selection, select] = useState<Metric | null>(null);
  const allowed = metricKeys.filter(key => data.grants.includes(metrics[key].grant));
  const metric = selection && allowed.includes(selection) ? selection : allowed[0];
  return (
    <>
      <div className="overview-head">
        <div>
          <h1>Today’s overview</h1>
          <p>{dateLabel(data.today, { dateStyle: 'full' })} · {data.timeZone}</p>
        </div>
        {controls}
      </div>
      <fieldset className="metrics" aria-label="Today’s readings. Select a metric to explore its trend.">
        {metricKeys.map(key => {
          const Icon = icons[key];
          const { values } = seriesFor(data, 7, key);
          const current = values.at(-1) ?? null;
          const shared = allowed.includes(key);
          return (
            <button key={key} className="metric-card" type="button" data-metric={key} disabled={!shared}
              aria-pressed={key === metric} aria-controls={metric ? 'trend' : undefined}
              onClick={() => {
                select(key);
                const chart = document.getElementById('trend');
                if (chart && chart.getBoundingClientRect().top > window.innerHeight - 200) {
                  chart.scrollIntoView({ block: 'nearest' });
                }
              }}>
              <span className="metric-name"><span className="tile"><Icon /></span>{metrics[key].label}</span>
              <span className="metric-value">
                {shared ? (
                  <>
                    {current === null ? <span>No reading</span> : <strong>{reading(key, current)}</strong>}
                    <MiniChart metric={key} values={values} />
                  </>
                ) : <span><LockClosed16Regular /> Not shared</span>}
              </span>
            </button>
          );
        })}
      </fieldset>
      {metric && <Trend data={data} metric={metric} />}
    </>
  );
}
