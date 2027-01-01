import { useEffect, useId, useRef, useState } from 'react';
import { DataArea20Regular } from '@fluentui/react-icons';
import { bodyTrendWindows, comparisonSource, dateLabel, hasBodyTrend, isWithingsMetric, metrics, reading, segments,
  seriesFor, trendAxis, weeklyRate } from './health.ts';
import { metricNotes } from './dashboard.ts';
import { errorText } from './api.ts';
import type { BodyTrendDays, HealthData, Metric, TrendSource } from './health.ts';
import { useNavigation } from './navigation.tsx';

const fullDate = { month: 'short', day: 'numeric', year: 'numeric' } as const;

type Series = ReturnType<typeof seriesFor>;

function Plot({ metric, dates, values, trend, miles }: Series & { metric: Metric; miles: boolean }) {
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
  const overlay = trend?.lines.length ? trend : null;
  const scale = overlay ? [...values, ...overlay.values] : values;
  const { min, max, ticks } = trendAxis(metric, scale.filter(value => value !== null), miles);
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
  const mean = overlay?.values[focus];
  const trendValue = mean != null && overlay ? `${overlay.window}-day avg: ${reading(metric, mean, miles)}` : null;
  const tooltipBelow = overlay && y(Math.max(values[focus] ?? min, mean ?? min)) < height / 2;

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
                    {!overlay && <polygon points={`${x(start)},${height} ${points} ${x(end)},${height}`} fill={`url(#${fillId})`} />}
                    <polyline points={points} fill="none" stroke={overlay ? 'var(--observed)' : 'currentColor'}
                      strokeWidth={overlay ? 1.6 : 2.5} strokeLinejoin="round" />
                    {line.map(p => (line.length < 8 || p.index === active) && (
                      <circle key={p.index} cx={x(p.index)} cy={y(p.value)} r={overlay && p.index !== active ? 2.8 : 4}
                        fill={overlay ? 'var(--observed)' : 'currentColor'} stroke="var(--surface)" strokeWidth="1" />
                    ))}
                  </g>
                );
              })}
              {overlay?.lines.map(line => (
                <g key={line[0]!.index} className="moving-average">
                  <polyline points={line.map(p => `${x(p.index)},${y(p.value)}`).join(' ')} fill="none"
                    stroke="var(--distance)" strokeWidth="3" strokeLinejoin="round" strokeLinecap="round" />
                  {line.map(p => (line.length === 1 || p.index === active) && (
                    <circle key={p.index} cx={x(p.index)} cy={y(p.value)} r="4.5" fill="var(--distance)"
                      stroke="var(--surface)" strokeWidth="1.5" />
                  ))}
                </g>
              ))}
            </>
          )}
          {active !== null && <line transform={`translate(${x(active)},0)`} y2={height}
            stroke={overlay ? 'var(--distance)' : 'currentColor'} strokeDasharray="4 5" />}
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
          aria-valuetext={`${date}, ${value}${trendValue ? `, ${trendValue}` : ''}`} min={0} max={dates.length - 1} value={focus}
          onChange={event => setActive(event.currentTarget.valueAsNumber)}
          onFocus={() => setActive(focus)} onBlur={() => setActive(null)}
          onPointerLeave={() => setActive(null)}
          onPointerMove={event => {
            const left = event.currentTarget.getBoundingClientRect().left;
            setActive(Math.min(dates.length - 1, Math.max(0, Math.floor((event.clientX - left) / interval))));
          }} />
        {active !== null && (
          <span aria-hidden="true" className="chart-tooltip" style={{ left: `clamp(72px, ${x(active)}px, 100% - 72px)`,
            ...(tooltipBelow && { top: 'auto', bottom: 8 }) }}>
            {date}<strong>{value}</strong>{trendValue}
          </span>
        )}
      </div>
    </div>
  );
}

type ChangeSmoothing = (days: BodyTrendDays) => Promise<void>;

function Smoothing({ days, change }: { days: BodyTrendDays; change: ChangeSmoothing }) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function update(next: BodyTrendDays) {
    setSaving(true);
    setError(null);
    try { await change(next); }
    catch (cause) { setError(errorText(cause)); }
    finally { setSaving(false); }
  }
  return (
    <>
      <label>Smoothing
        <select value={days} disabled={saving} title="Saved for body composition charts and cards"
          onChange={event => update(Number(event.target.value) as BodyTrendDays)}>
          {bodyTrendWindows.map(n => <option key={n} value={n}>{n ? `${n} days` : 'Off'}</option>)}
        </select>
      </label>
      {error && <p role="alert" className="error-text">{error}</p>}
    </>
  );
}

export function Trend({ data, metric, changeSmoothing }: { data: HealthData; metric: Metric; changeSmoothing: ChangeSmoothing }) {
  const { route, navigate } = useNavigation();
  const selected = route.metric === metric ? route.range : undefined;
  const body = hasBodyTrend(metric);
  const ranges = ([7, 30, 90, 365] as const).filter(days => days <= (data.calendarDays ?? data.historyDays ?? 90));
  const range = selected && ranges.includes(selected) ? selected : body && ranges.includes(30) ? 30 : 7;
  const compare = comparisonSource(data, metric);
  const source = compare && route.metric === metric && (route.source === 'withings' || route.source === compare)
    ? route.source : 'daily';
  const series = seriesFor(data, range, metric, source);
  const { trend } = series;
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
            <button type="button" key={days} aria-pressed={range === days}
              onClick={() => navigate({ metric, range: days, library: undefined })}>
              {days} days
            </button>
          ))}
        </fieldset>
      </div>
      {(compare || body) && (
        <div className="trend-controls">
          {compare && <label>Source
            <select value={source} onChange={event => navigate({
              metric, source: event.target.value as TrendSource, library: undefined,
            })}>
              <option value="daily">Reconciled</option>
              <option value="withings">Withings only</option>
              <option value={compare}>{compare === 'google' ? 'Google Health only' : 'Manual only'}</option>
            </select>
          </label>}
          {body && <Smoothing days={trend?.window ?? 0} change={changeSmoothing} />}
        </div>
      )}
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
            {trend ? 'Period average' : 'Daily average'} <strong>{reading(metric, series.average, miles)}</strong>
            <span>{series.count} of {range} days recorded</span>
            {trend?.weeklyChange != null && <span title="Change between the first and last averages in the latest continuous trend">
              Trend over {trend.elapsed} days <strong>{weeklyRate(metric, trend.weeklyChange, miles)}</strong>
            </span>}
          </p>
          {trend && (trend.lines.length ? (
            <div className="trend-legend">
              <span>Daily reading</span>
              <span>Trailing {trend.window}-day average</span>
            </div>
          ) : <p className="metric-note">The moving average needs two recorded days within {trend.window} days.</p>)}
          <Plot key={`${metric}-${range}-${source}`} metric={metric} miles={miles} {...series} />
          <div className="plot-caption">
            <span>Explore daily values by touch, pointer or arrow keys.</span>
            {!!trend?.lines.length && <span>Only recorded days count. The line is not a forecast.</span>}
            {series.count < range && <span>Gaps indicate missing readings.</span>}
          </div>
        </>
      )}
    </section>
  );
}
