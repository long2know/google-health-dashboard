import { LockClosed16Regular } from '@fluentui/react-icons';
import { metrics, readingSource, segments, type HealthData, type Metric, type Section } from './health.ts';
import { metricTileData } from './metricTile.ts';
import { useNavigation } from './navigation.tsx';
import { trendRoute } from './routes.ts';
import './metricTile.css';

type Tile = NonNullable<ReturnType<typeof metricTileData>>;

function TilePlot({ tile }: { tile: Tile }) {
  const { values, bar, range, target, zones, trend } = tile;
  const readings = values.filter(v => v != null);
  if (!readings.length) {
    return <span className="metric-tile-empty">{values.length === 24 && 'No hourly readings'}</span>;
  }

  const bands = range ? [range] : zones;
  const scale = [...readings, ...bands.flatMap(b => [b.low, b.high])];
  if (trend) scale.push(...trend.values.filter(value => value !== null));
  if (target != null) scale.push(target);
  const min = bar ? 0 : Math.min(...scale);
  const max = Math.max(...scale);
  const x = (i: number) => (i + .5) * 100 / values.length;
  const y = (v: number) => bar ? 100 - 94 * v / (max || 1) : max === min ? 50 : 10 + 80 * (max - v) / (max - min);

  return (
    <svg className="metric-tile-plot" width="100%" height="100%">
      {range && (
        <rect y={`${y(range.high)}%`} width="100%" height={`${Math.max(2, y(range.low) - y(range.high))}%`}
          rx="4" fill="currentColor" opacity=".15" />
      )}
      {zones.map(zone => (
        <g key={zone.label} data-zone={zone.label}>
          <rect y={`${y(zone.high)}%`} width="100%" height={`${y(zone.low) - y(zone.high)}%`}
            fill="currentColor" opacity=".12" />
          <line x2="100%" y1={`${y(zone.low)}%`} y2={`${y(zone.low)}%`} stroke="currentColor"
            strokeDasharray="1 5" strokeLinecap="round" strokeWidth="1.5" />
        </g>
      ))}
      {target != null && (
        <line x2="100%" y1={`${y(target)}%`} y2={`${y(target)}%`} stroke="currentColor" strokeDasharray="3 3" />
      )}
      {bar ? values.map((v, i) => v != null && (
        <rect key={i} x={`${x(i) - 5.5}%`} y={`${Math.min(96, y(v))}%`} width="11%"
          height={`${Math.max(4, 100 - y(v))}%`} rx="10" fill="currentColor"
          opacity={i === values.length - 1 || (target != null && v >= target) ? 1 : .76} />
      )) : (
        <>
          <svg viewBox="0 0 100 100" preserveAspectRatio="none">
            {segments(values).map(line => line.length > 1 && (
              <polyline key={line[0]!.index} points={line.map(p => `${x(p.index)},${y(p.value)}`).join(' ')}
                fill="none" stroke={trend ? 'var(--observed)' : 'currentColor'} strokeWidth={trend ? 1.2 : 2}
                strokeLinejoin="round" strokeLinecap="round"
                vectorEffect="non-scaling-stroke" />
            ))}
          </svg>
          {values.map((v, i) => {
            if (v == null || (values.length === 90 && (values[i - 1] != null || values[i + 1] != null))) return null;
            return <circle key={i} cx={`${x(i)}%`} cy={`${y(v)}%`} fill={trend ? 'var(--observed)' : 'currentColor'} r={values.length === 7 ? 3.8 : 1.6}
              stroke={values.length === 7 ? 'var(--surface)' : 'none'} strokeWidth="1.3" />;
          })}
          {trend && <svg className="moving-average" viewBox="0 0 100 100" preserveAspectRatio="none">
            {trend.lines.map(line => line.length > 1 && (
              <polyline key={line[0]!.index} points={line.map(p => `${x(p.index)},${y(p.value)}`).join(' ')}
                fill="none" stroke="var(--distance)" strokeWidth="2" strokeLinejoin="round" strokeLinecap="round"
                vectorEffect="non-scaling-stroke" />
            ))}
          </svg>}
        </>
      )}
    </svg>
  );
}

function TileContent({ tile }: { tile: Tile }) {
  const { amount } = tile;
  return (
    <>
      <strong className="metric-tile-amount" data-compact={!amount || amount.length > 12}>
        {amount ? amount.split(/([a-z°%/]+)/i).map((part, i) => i % 2 ? <small key={i}>{part}</small> : part) : 'No reading'}
      </strong>
      <span className="metric-tile-chart" data-period={tile.values.length} aria-hidden="true">
        <TilePlot tile={tile} />
        <span className="metric-tile-axis">
          {tile.axis.map((tick, i) => <span key={i} data-active={tile.values.length === 7 ? i === tile.active : i === tile.axis.length - 1}>{tick}</span>)}
        </span>
      </span>
      <span className="metric-tile-summary">
        <span className="metric-tile-chip">{tile.chip}</span>
        {tile.caption && <small>{tile.caption}</small>}
      </span>
    </>
  );
}

export function MetricTile({ metric, data, section, shared, selected, onClick, disabled }: {
  metric: Metric;
  data: HealthData;
  section: Section;
  shared: boolean;
  selected: boolean;
  onClick: () => void;
  disabled: boolean;
}) {
  const { link } = useNavigation();
  const config = metrics[metric];
  const tile = shared ? metricTileData(metric, data) : null;
  const props = { className: 'metric-tile', 'data-metric': metric, 'data-category': config.grant, 'data-view': section };
  const content = (
    <span className="metric-tile-content">
      <span className="metric-tile-label">{tile?.label ?? config.label}{readingSource(metric, data.days.at(-1))}</span>
      {tile ? <TileContent tile={tile} /> : <span className="metric-tile-locked"><LockClosed16Regular /> Not shared</span>}
    </span>
  );
  return tile ? (
    <a {...props} {...link(trendRoute(metric), { scroll: 'trend' })} data-personal={!!tile.range}
      aria-current={selected || undefined} aria-controls="trend" title={tile.detail}>{content}</a>
  ) : (
    <button {...props} type="button" aria-label={`Grant access to ${config.label}`}
      disabled={disabled} onClick={onClick}>{content}</button>
  );
}
