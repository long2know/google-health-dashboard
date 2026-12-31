import { useId, useMemo, useState, type PointerEvent } from 'react';
import type { WorkoutSample } from './exercise.ts';
import { nearestWorkoutPoint, workoutPlots, type WorkoutHeart } from './workoutCharts.ts';
import './workoutCharts.css';

function ZoneDots({ zone, y }: { zone: WorkoutHeart['zones'][number]; y: string }) {
  return <line x2="100%" y1={y} y2={y} stroke={zone.color} strokeDasharray={zone.dash}
    strokeWidth="2.5" strokeLinecap="round" />;
}

export function WorkoutCharts({ samples, miles, heart, onFocus }: {
  samples: WorkoutSample[];
  miles: boolean;
  heart: WorkoutHeart;
  onFocus: (sample: WorkoutSample | null) => void;
}) {
  const id = useId();
  const [byDistance, setByDistance] = useState(false);
  const [cursor, setCursor] = useState<number | null>(null);
  const { plots, points, ticks, distance, canDistance, position } = useMemo(
    () => workoutPlots(samples, miles, byDistance, heart), [samples, miles, byDistance, heart]);
  if (!plots.length) return null;
  const active = cursor != null && points[cursor] ? cursor : null;

  function select(index: number | null) {
    setCursor(index);
    onFocus(index == null ? null : points[index]!.sample);
  }

  function pointTo(event: PointerEvent<HTMLInputElement>) {
    const target = event.currentTarget;
    if (event.type === 'pointerdown') {
      // The range's native drag assumes equally spaced samples. Keep its keyboard controls.
      event.preventDefault();
      target.focus({ preventScroll: true });
      target.setPointerCapture(event.pointerId);
    }
    const { left, width } = target.getBoundingClientRect();
    if (width) select(nearestWorkoutPoint(points, 100 * (event.clientX - left) / width));
  }

  return (
    <section className="workout-charts" aria-label="Workout charts">
      <div className="workout-charts-head">
        <h3>Workout charts</h3>
        {canDistance && (
          <fieldset className="range-switch" aria-label="Horizontal axis">
            {['Time', 'Distance'].map((label, i) => (
              <button type="button" key={label} aria-pressed={distance === (i === 1)}
                onClick={() => { select(null); setByDistance(i === 1); }}>{label}</button>
            ))}
          </fieldset>
        )}
      </div>
      <p id={id}>Hover, drag or use the arrow keys to compare readings. {distance
        ? 'Only samples with a recorded distance are shown.' : 'Time is measured from the start. Gaps indicate missing readings.'}</p>
      <div className="workout-chart-grid" onBlur={event => {
        if (!event.currentTarget.contains(event.relatedTarget)) select(null);
      }}>
        {plots.map((chart, i) => {
          const fill = `${id}-fill-${i}`;
          const { history } = chart;
          const axis = history?.axis;
          const stroke = axis ? `url(#${fill})` : 'currentColor';
          const index = active ?? chart.values.findIndex(v => v != null);
          const point = points[index]!;
          const x = `${point.x}%`;
          const value = chart.values[index];
          const zone = value == null ? null : axis?.zoneAt(value);
          const reading = value == null ? 'No reading' : `${chart.format(value)} ${chart.unit}${zone ? ` · ${zone.name}` : ''}`;
          const clock = history && !distance ? heart.clock(point.sample.seconds) : null;
          const location = clock ? `${clock} · ${position(point.sample)}` : position(point.sample);
          return (
            <figure key={chart.name} className={history ? 'workout-history' : undefined} style={{ color: chart.color }}>
              {history ? (
                <>
                  <figcaption><strong>{history.average}</strong><span>bpm (avg)</span><small>{chart.name}</small></figcaption>
                  <div className="workout-history-detail">
                    <p aria-hidden={active != null}>{history.statement || 'Zone times are unavailable for this workout.'}</p>
                    <p aria-hidden={active == null}>{location} · <b>{reading}</b></p>
                  </div>
                </>
              ) : (
                <>
                  <figcaption><strong>{chart.name}</strong><span>{chart.unit}</span></figcaption>
                  <p>{active == null ? chart.summary : <>{location} · <b>{reading}</b></>}</p>
                </>
              )}
              <div className="workout-chart-plot">
                <input type="range" min={0} max={points.length - 1} value={index}
                  aria-label={`Explore ${chart.name.toLowerCase()}`} aria-describedby={id}
                  aria-valuetext={`${location}, ${reading}`}
                  onFocus={() => select(index)} onChange={event => select(event.currentTarget.valueAsNumber)}
                  onKeyDown={event => { if (event.key === 'Escape') select(null); }}
                  onPointerMove={pointTo} onPointerDown={pointTo} onPointerCancel={() => select(null)}
                  onPointerLeave={event => { if (event.pointerType !== 'touch') select(null); }} />
                <svg width="100%" height="100%" aria-hidden="true">
                  {axis ? axis.guides.map(({ zone, bpm, labelY }) => (
                    <g key={zone.name}>
                      <ZoneDots zone={zone} y={`${chart.y(bpm)}%`} />
                      <text x="100%" dx="12" y={`${labelY}%`} dy=".35em">{bpm}</text>
                    </g>
                  )) : chart.ticks.map(tick => (
                    <g key={tick.y}>
                      <line x2="100%" y1={`${tick.y}%`} y2={`${tick.y}%`} stroke="var(--grid)"
                        strokeDasharray={tick.y === 100 ? undefined : '3 4'} />
                      <text x={history ? '100%' : '-8'} dx={history ? 12 : 0} y={`${tick.y}%`}
                        dy=".35em" textAnchor={history ? 'start' : 'end'}>{tick.label}</text>
                    </g>
                  ))}
                  {ticks.map(tick => (!history || ticks.length === 1 || tick.x === 0 || tick.x === 100) && (
                    <g key={tick.x}>
                      {history && <line x1={`${tick.x}%`} x2={`${tick.x}%`} y1="100%" y2="103%" stroke="var(--muted)" />}
                      <text x={`${tick.x}%`} y="100%" dy="1.8em" data-minor={tick.x === 25 || tick.x === 75}
                        textAnchor={tick.x === 0 ? 'start' : tick.x === 100 ? 'end' : 'middle'}>
                        {history ? tick.clock ?? tick.label : tick.label}
                      </text>
                    </g>
                  ))}
                  <svg viewBox="0 0 100 100" preserveAspectRatio="none" strokeLinecap="round" strokeLinejoin="round">
                    {axis && (
                      <linearGradient id={fill} gradientUnits="userSpaceOnUse" x1="0" y1="100" x2="0" y2="0">
                        {axis.stops.map(({ color, offset }, j) => <stop key={j} offset={`${offset}%`} stopColor={color} />)}
                      </linearGradient>
                    )}
                    {!history && (
                      <>
                        <linearGradient id={fill} x2="0" y2="1">
                          <stop stopColor="currentColor" stopOpacity=".23" />
                          <stop offset="1" stopColor="currentColor" stopOpacity=".03" />
                        </linearGradient>
                        <path d={chart.area} fill={`url(#${fill})`} />
                      </>
                    )}
                    <path d={chart.line} fill="none" stroke={stroke} strokeWidth="2" vectorEffect="non-scaling-stroke" />
                    <path d={chart.dots} stroke={stroke} strokeWidth="5" vectorEffect="non-scaling-stroke" />
                  </svg>
                  {active != null && (
                    <g>
                      <line x1={x} x2={x} y2="100%" stroke="var(--ink)" strokeDasharray="4 3" />
                      {value != null && <circle cx={x} cy={`${chart.y(value)}%`} r="4.5"
                        fill={zone?.color ?? (axis ? 'var(--muted)' : 'currentColor')} stroke="var(--surface)" strokeWidth="2" />}
                    </g>
                  )}
                </svg>
              </div>
              {axis && (
                <ul className="workout-history-legend" aria-label={`Heart rate zones · ${heart.source}`}>
                  {axis.bands.map(zone => (
                    <li key={zone.name} title={`${zone.range} bpm`}>
                      <svg aria-hidden="true" width="18" height="10"><ZoneDots zone={zone} y="50%" /></svg>
                      {zone.name}<span> {zone.range} bpm</span>
                    </li>
                  ))}
                </ul>
              )}
            </figure>
          );
        })}
      </div>
    </section>
  );
}
