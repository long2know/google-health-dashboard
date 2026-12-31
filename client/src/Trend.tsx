import { useEffect, useId, useRef, useState } from 'react';
import { DataArea20Regular } from '@fluentui/react-icons';
import { dateLabel, isBodyMetric, isWithingsMetric, metrics, reading, segments, seriesFor, trendAxis } from './health.ts';
import { metricNotes } from './dashboard.ts';
import type { HealthData, Metric, Range, TrendSource } from './health.ts';

const fullDate = { month: 'short', day: 'numeric', year: 'numeric' } as const;

type Series = ReturnType<typeof seriesFor>;

function Plot({ metric, dates, values, miles }: Series & { metric: Metric; miles: boolean }) {
  const [active, setActive] = useState<number | null>(null);
  const [width, setWidth] = useState(640);
  const container = useRef<HTMLDivElement>(null);
  const fillId = useId();
  useEffect(() => {
    const observer = new ResizeObserver(([entry]) => {
      if (entry) setWidth(entry.contentRect.width);
    });
    observer.observe(container.current!);
    return () => observer.disconnect();
  }, []);

  const height = Math.round(Math.min(360, Math.max(208, width * .2)));
  const { min, max, ticks } = trendAxis(metric, values.filter(value => value !== null), miles);
  const interval = width / dates.length;
  const barWidth = Math.min(80, interval * .64);
  const x = (i: number) => (i + .5) * interval;
  const y = (v: number) => (max - v) / (max - min) * height;
  const annual = dates.length === 365;
  const labels = dates.length === 7 ? 7 : annual ? Math.max(2, Math.min(12, Math.round(width / 80)))
    : width < 420 ? 4 : width > 1100 ? 10 : 7;
  const tickFormat: Intl.DateTimeFormatOptions | undefined = annual ? { month: 'short', year: 'numeric' }
    : dates.length === 7 ? { weekday: 'short' } : undefined;
  const focus = active ?? dates.length - 1;
  const date = dateLabel(dates[focus]!, { weekday: 'short', ...fullDate });
  const value = reading(metric, values[focus], miles);

  return (
    <div className="graph">
      <div className="y-axis" aria-hidden="true">
        {ticks.map(tick => <span key={tick}>{tick}</span>)}
      </div>
      <div className="plot" ref={container}>
        <svg aria-hidden="true" width="100%" height={height} viewBox={`0 0 ${width} ${height}`}>
          {ticks.map((tick, i) => (
            <line key={tick} x2={width} transform={`translate(0, ${i * height / (ticks.length - 1)})`}
              stroke="var(--grid)" strokeDasharray={i < ticks.length - 1 ? '3 4' : ''} />
          ))}
          {metrics[metric].chart === 'bar' ? values.map((v, i) => v === null ? null : (
            <rect key={i} x={x(i) - barWidth / 2} y={Math.min(y(v), height - 2)}
              fill="currentColor" opacity={active === null || active === i ? 1 : .5}
              width={barWidth} height={Math.max(2, height - y(v))} rx={Math.min(barWidth / 2, 6)} />
          )) : (
            <>
              <linearGradient id={fillId} x2="0" y2="1">
                <stop stopColor="currentColor" stopOpacity=".2" />
                <stop offset="1" stopColor="currentColor" stopOpacity="0" />
              </linearGradient>
              {segments(values).map(line => {
                const start = line[0]!.index;
                const end = line.at(-1)!.index;
                const points = line.map(p => `${x(p.index)},${y(p.value)}`).join(' ');
                return (
                  <g key={start}>
                    <polygon points={`${x(start)},${height} ${points} ${x(end)},${height}`} fill={`url(#${fillId})`} />
                    <polyline points={points} fill="none" stroke="currentColor" strokeWidth="2.5" strokeLinejoin="round" />
                    {line.map(p => (line.length < 8 || p.index === active) && (
                      <circle key={p.index} cx={x(p.index)} cy={y(p.value)} r="4" fill="currentColor" stroke="var(--surface)" strokeWidth="1.5" />
                    ))}
                  </g>
                );
              })}
            </>
          )}
          {active !== null && <line transform={`translate(${x(active)},0)`} y2={height} stroke="currentColor" strokeDasharray="4 5" />}
        </svg>
        <div className="x-axis" aria-hidden="true">
          {Array.from({ length: labels }, (_, i) => {
            const index = Math.round(i * (dates.length - 1) / (labels - 1));
            return (
              <span key={index} style={{ left: `${100 * (index + .5) / dates.length}%` }}>
                {dateLabel(dates[index]!, tickFormat)}
              </span>
            );
          })}
        </div>
        <input type="range" className="day-picker" aria-label={`Explore daily ${metrics[metric].label.toLowerCase()}`}
          aria-valuetext={`${date}, ${value}`} min={0} max={dates.length - 1} value={focus}
          onChange={event => setActive(event.currentTarget.valueAsNumber)}
          onFocus={() => setActive(focus)} onBlur={() => setActive(null)}
          onPointerLeave={() => setActive(null)}
          onPointerMove={event => {
            const left = event.currentTarget.getBoundingClientRect().left;
            setActive(Math.min(dates.length - 1, Math.max(0, Math.floor((event.clientX - left) / interval))));
          }} />
        {active !== null && (
          <span aria-hidden="true" className="chart-tooltip" style={{ left: `clamp(72px, ${x(active)}px, 100% - 72px)` }}>
            {date}<strong>{value}</strong>
          </span>
        )}
      </div>
    </div>
  );
}

export function Trend({ data, metric }: { data: HealthData; metric: Metric }) {
  const [selected, setRange] = useState<Range>(7);
  const [choice, setChoice] = useState<{ metric: Metric; source: TrendSource }>();
  const ranges = ([7, 30, 90, 365] as const).filter(days => days <= (data.calendarDays ?? data.historyDays ?? 90));
  const range = ranges.includes(selected) ? selected : 90;
  const compare = data.withings?.connected && (isWithingsMetric(metric) || (isBodyMetric(metric) && data.grants.includes('metrics')));
  const source = compare && choice?.metric === metric ? choice.source : 'daily';
  const series = seriesFor(data, range, metric, source);
  const miles = data.layout?.workoutMiles ?? false;
  const start = series.dates[0]!;
  const crossesYear = start.slice(0, 4) !== data.today.slice(0, 4);
  return (
    <section id="trend" className="trend" data-metric={metric} data-category={metrics[metric].grant} aria-labelledby="trend-title">
      <div className="trend-head">
        <div>
          <h2 id="trend-title">{metrics[metric].label} trend</h2>
          <p>{dateLabel(start, crossesYear ? fullDate : undefined)} – {dateLabel(data.today, fullDate)}</p>
        </div>
        <fieldset className="range-switch" aria-label="Chart range">
          {ranges.map(days => (
            <button type="button" key={days} aria-pressed={range === days} onClick={() => setRange(days)}>
              {days} days
            </button>
          ))}
        </fieldset>
      </div>
      {compare && <label className="trend-source">Source
        <select value={source} onChange={event => setChoice({ metric, source: event.target.value as TrendSource })}>
          <option value="daily">Reconciled</option>
          <option value="withings">Withings only</option>
          {isBodyMetric(metric) ? <option value="google">Google Health only</option> : <option value="manual">Manual only</option>}
        </select>
      </label>}
      {source === 'daily' && metricNotes[metric] && <p className="metric-note">{metricNotes[metric]}</p>}
      {metrics[metric].grant === 'withings' && <p className="metric-note">Latest available Withings reading per day.</p>}
      {source === 'daily' && metrics[metric].grant === 'android' && <p className="metric-note">{isWithingsMetric(metric)
        ? 'The latest Withings reading each day, unless you enter a value in Today → From Android. Blood pressure uses paired readings.'
        : 'Manual values from Today → From Android. Not calculated or synced by this app.'}</p>}
      {series.average === null ? (
        <div className="no-data">
          <DataArea20Regular />
          <strong>No readings in these {range} days</strong>
          <p>{source !== 'daily' ? 'Try another source or a longer period.'
            : isWithingsMetric(metric) ? 'Connect Withings in Profile or enter a value under Today → From Android.'
            : metrics[metric].grant === 'android' ? 'Enter a value under Today → From Android.'
            : 'Try another period or sync after your device records data.'}</p>
        </div>
      ) : (
        <>
          <p className="trend-summary">
            Daily average <strong>{reading(metric, series.average, miles)}</strong>
            <span>{series.count} of {range} days recorded</span>
          </p>
          <Plot key={`${metric}-${range}-${source}`} metric={metric} miles={miles} {...series} />
          <div className="plot-caption">
            <span>Explore daily values by touch, pointer or arrow keys.</span>
            {series.count < range && <span>Gaps indicate missing readings.</span>}
          </div>
        </>
      )}
    </section>
  );
}
