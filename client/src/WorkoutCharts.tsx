import { useId, useMemo, useState, type PointerEvent } from 'react';
import type { WorkoutSample } from './exercise.ts';
import { nearestWorkoutPoint, workoutPlots } from './workoutCharts.ts';
import './workoutCharts.css';

export function WorkoutCharts({ samples, miles, onFocus }: {
  samples: WorkoutSample[];
  miles: boolean;
  onFocus: (sample: WorkoutSample | null) => void;
}) {
  const id = useId();
  const [byDistance, setByDistance] = useState(false);
  const [cursor, setCursor] = useState<number | null>(null);
  const { plots, points, ticks, distance, canDistance, position } = useMemo(
    () => workoutPlots(samples, miles, byDistance), [samples, miles, byDistance]);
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
          const index = active ?? chart.values.findIndex(v => v != null);
          const point = points[index]!;
          const x = `${point.x}%`;
          const value = chart.values[index];
          const reading = value == null ? 'No reading' : `${chart.format(value)} ${chart.unit}`;
          const location = position(point.sample);
          return (
            <figure key={chart.name} style={{ color: chart.color }}>
              <figcaption><strong>{chart.name}</strong><span>{chart.unit}</span></figcaption>
              <p>{active == null ? chart.summary : <>{location} · <b>{reading}</b></>}</p>
              <div className="workout-chart-plot">
                <input type="range" min={0} max={points.length - 1} value={index}
                  aria-label={`Explore ${chart.name.toLowerCase()}`} aria-describedby={id}
                  aria-valuetext={`${location}, ${reading}`}
                  onFocus={() => select(index)} onChange={event => select(event.currentTarget.valueAsNumber)}
                  onKeyDown={event => { if (event.key === 'Escape') select(null); }}
                  onPointerMove={pointTo} onPointerDown={pointTo} onPointerCancel={() => select(null)}
                  onPointerLeave={event => { if (event.pointerType !== 'touch') select(null); }} />
                <svg width="100%" height="100%" aria-hidden="true">
                  {chart.ticks.map(tick => (
                    <g key={tick.y}>
                      <line x2="100%" y1={`${tick.y}%`} y2={`${tick.y}%`} stroke="var(--grid)"
                        strokeDasharray={tick.y === 100 ? undefined : '3 4'} />
                      <text x="-8" y={`${tick.y}%`} dy=".35em" textAnchor="end">{tick.label}</text>
                    </g>
                  ))}
                  {ticks.map(tick => (
                    <text key={tick.x} x={`${tick.x}%`} y="100%" dy="1.8em"
                      data-minor={tick.x === 25 || tick.x === 75}
                      textAnchor={tick.x === 0 ? 'start' : tick.x === 100 ? 'end' : 'middle'}>{tick.label}</text>
                  ))}
                  <svg viewBox="0 0 100 100" preserveAspectRatio="none" strokeLinecap="round" strokeLinejoin="round">
                    <linearGradient id={fill} x2="0" y2="1">
                      <stop stopColor="currentColor" stopOpacity=".23" />
                      <stop offset="1" stopColor="currentColor" stopOpacity=".03" />
                    </linearGradient>
                    <path d={chart.area} fill={`url(#${fill})`} />
                    <path d={chart.line} fill="none" stroke="currentColor" strokeWidth="2" vectorEffect="non-scaling-stroke" />
                    <path d={chart.dots} stroke="currentColor" strokeWidth="5" vectorEffect="non-scaling-stroke" />
                  </svg>
                  {active != null && (
                    <g>
                      <line x1={x} x2={x} y2="100%" stroke="var(--ink)" strokeDasharray="4 3" />
                      {value != null && <circle cx={x} cy={`${chart.y(value)}%`} r="4.5"
                        fill="currentColor" stroke="var(--surface)" strokeWidth="2" />}
                    </g>
                  )}
                </svg>
              </div>
            </figure>
          );
        })}
      </div>
    </section>
  );
}
