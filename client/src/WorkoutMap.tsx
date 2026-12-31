import { useCallback, useId, useMemo, useState } from 'react';
import { fitRoute, samplePosition, visibleTiles } from './routeMap.ts';
import type { WorkoutSample } from './exercise.ts';
import './workoutMap.css';

export function WorkoutMap({ segments, highlight, miles = false, defaultStreets = false }: {
  segments: [number, number][][]; highlight?: WorkoutSample | null; miles?: boolean; defaultStreets?: boolean;
}) {
  const disclosure = useId();
  const [width, setWidth] = useState(0);
  const [layer, setLayer] = useState<{ segments: typeof segments; enabled: boolean; failed?: boolean }>();
  const streets = width > 0 && (layer?.segments === segments ? layer.enabled : defaultStreets);
  const height = Math.round(Math.min(400, Math.max(228, width * .48)));
  const map = useMemo(() => fitRoute(segments, width || 640, height, miles), [segments, width, height, miles]);
  const measure = useCallback((node: HTMLDivElement | null) => {
    if (!node) return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry?.contentRect.width) setWidth(entry.contentRect.width);
    });
    observer.observe(node);
    return () => observer.disconnect();
  }, []);

  if (!map) return <p>No route points available.</p>;
  const marker = samplePosition(map, highlight);
  const flagSide = map.start[0] > map.finish[0] ? -1 : 1;
  return (
    <figure className="workout-map">
      <figcaption>
        <strong>Route</strong>
        <span className="route-start">Start</span>
        <span className="route-finish">Finish</span>
        {map.gaps > 0 && <span>{map.gaps} recording gap{map.gaps === 1 ? '' : 's'}</span>}
        <span className="route-scale">
          <b aria-hidden="true">N ↑</b>
          <i style={{ width: map.scale.width }} />{map.scale.label}
        </span>
      </figcaption>
      <div className="route-view" ref={measure}>
        {streets && visibleTiles(map).map(tile => (
          <img key={tile.key} alt="" referrerPolicy="origin" loading="lazy" src={tile.src}
            width={map.size} height={map.size} style={{ left: tile.left, top: tile.top }}
            onError={() => setLayer({ segments, enabled: false, failed: true })} />
        ))}
        <svg role="img" aria-label="Workout route, north up. A circle marks the start and a flag marks the finish."
          width="100%" height={height}>
          <g fill="none" strokeLinecap="round" strokeLinejoin="round">
            <path d={map.path} stroke="var(--surface)" strokeWidth="8" />
            <path d={map.path} stroke="var(--activity)" strokeWidth="4" />
          </g>
          <g transform={`translate(${map.finish}) scale(${flagSide} 1)`} strokeLinejoin="round">
            <path d="M0 0V-25H14V-13H0" fill="var(--surface)" stroke="var(--surface)" strokeWidth="5" />
            <path d="M0 0V-25H14V-13H0" fill="none" stroke="var(--ink)" strokeWidth="2" />
            <path d="M0-25h7v6H0zM7-19h7v6H7z" fill="var(--ink)" />
          </g>
          <g transform={`translate(${map.start})`}>
            <circle r="7" fill="var(--teal)" stroke="var(--surface)" strokeWidth="2.5" />
            <circle r="2.5" fill="var(--surface)" />
          </g>
          {marker && <circle cx={marker.x} cy={marker.y} r="7" fill="var(--heart)" stroke="var(--surface)" strokeWidth="3" />}
        </svg>
        {streets && (
          <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener" referrerPolicy="origin">
            © OpenStreetMap contributors
          </a>
        )}
      </div>
      <div className="route-controls">
        <p id={disclosure} aria-live="polite">
          {layer?.segments === segments && layer.failed && <b>Streets unavailable. Showing the route only. </b>}
          Showing streets shares this map area and your IP address with OpenStreetMap.
        </p>
        <button type="button" aria-describedby={disclosure}
          onClick={() => setLayer({ segments, enabled: !streets })}>
          {streets ? 'Hide streets' : 'Show streets'}
        </button>
      </div>
    </figure>
  );
}
