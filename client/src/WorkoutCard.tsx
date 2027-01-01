import { useEffect, useMemo, useState } from 'react';
import { Button, Dialog, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import {
  ChevronRight20Regular, Dismiss20Regular, Dumbbell24Regular, Map16Regular,
  Run24Regular, Sport24Regular, Steps24Regular, SwimmingPool24Regular, VehicleBicycle24Regular,
} from '@fluentui/react-icons';
import type { Api } from './api.ts';
import { ActivityLinks, ActivityShortcuts } from './ActivityLinks.tsx';
import { Measurements } from './ExercisePanel.tsx';
import { dateLabel, type HealthData } from './health.ts';
import { useNavigation } from './navigation.tsx';
import {
  isStandaloneImport, workoutById, workoutKey, workoutShortcuts, workoutSource, workoutSourceLabels,
  type EndurainActivity, type WorkoutEntry, type WorkoutLinks, type WorkoutSample,
} from './exercise.ts';
import { altitudeLabel, elapsedLabel, speedLabel, workoutDistance, workoutHighlights, workoutTitle } from './workoutFormat.ts';
import { hasEndurainDetail, loadWorkoutDetail, sampleWorkoutDetail, type WorkoutDetail } from './workoutDetail.ts';
import { hasWorkoutCharts, workoutClock, workoutHeart, type WorkoutHeart } from './workoutCharts.ts';
import { WorkoutCharts } from './WorkoutCharts.tsx';
import { WorkoutMap } from './WorkoutMap.tsx';
import './workoutTools.css';

interface WorkoutProps {
  api?: Api;
  data: HealthData;
  reconnect: () => void;
  saveLinks: (id: string, links: WorkoutLinks) => Promise<void>;
}

interface DetailRequest {
  controller: AbortController;
  result: Promise<WorkoutDetail>;
  readers: number;
}

// An open map preview and the dialog share the same read, only while in use on this dashboard.
const activeDetails = new WeakMap<HealthData['days'], Map<string, DetailRequest>>();

function readDetail(days: HealthData['days'], api: Api, id: string, key: string, endurain: boolean,
  receive: (detail: WorkoutDetail) => void) {
  const requests = activeDetails.get(days) ?? new Map<string, DetailRequest>();
  let request = requests.get(key);
  if (!request) {
    const controller = new AbortController();
    const result = loadWorkoutDetail(api, id, endurain, controller.signal)
      .catch(() => ({ samples: [], segments: [], notice: 'Could not load this workout.' }));
    request = { controller, result, readers: 0 };
    requests.set(key, request);
    activeDetails.set(days, requests);
  }
  request.readers++;
  let active = true;
  request.result.then(detail => { if (active) receive(detail); });
  return () => {
    active = false;
    if (--request.readers === 0) {
      request.controller.abort();
      requests.delete(key);
    }
  };
}

function Highlights({ rows, compact }: { rows: ReturnType<typeof workoutHighlights>; compact?: boolean }) {
  if (compact) return (
    <span className="workout-row-stats">
      {rows.map(([label, value, color]) => <span key={label}>
        <span>{label}</span>
        <b style={{ color: value != null ? `var(--${color})` : undefined }}>{value ?? '—'}</b>
      </span>)}
    </span>
  );
  return (
    <dl className="workout-highlights">
      {rows.map(([label, value, color]) => <div key={label}>
        <dt>{label}</dt><dd style={{ color: `var(--${color})` }}>{value ?? '—'}</dd>
      </div>)}
    </dl>
  );
}

function RecordedMetrics({ activity: a, miles }: { activity: EndurainActivity; miles: boolean }) {
  const rows = [
    ['Elevation gain', a.elevationGainMeters == null ? null : altitudeLabel(a.elevationGainMeters, miles)],
    ['Elevation loss', a.elevationLossMeters == null ? null : altitudeLabel(a.elevationLossMeters, miles)],
    ['Average speed', a.averageSpeedMps == null ? null : speedLabel(a.averageSpeedMps * 3.6, miles)],
    ['Max speed', a.maxSpeedMps == null ? null : speedLabel(a.maxSpeedMps * 3.6, miles)],
    ['Average cadence', a.averageCadence == null ? null : `${a.averageCadence} /min`],
    ['Max cadence', a.maxCadence == null ? null : `${a.maxCadence} /min`],
    ['Average power', a.averagePowerWatts == null ? null : `${a.averagePowerWatts} W`],
    ['Max power', a.maxPowerWatts == null ? null : `${a.maxPowerWatts} W`],
  ].filter(([, value]) => value != null);
  if (!rows.length) return null;
  return (
    <dl className="exercise-stats recorded-metrics">
      {rows.map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}
    </dl>
  );
}

function WorkoutZones({ heart }: { heart: WorkoutHeart }) {
  const { zones, source } = heart;
  if (zones.every(z => z.seconds == null)) return null;
  const total = zones.reduce((sum, zone) => sum + (zone.seconds ?? 0), 0);
  return (
    <section className="workout-zones">
      <h3>Heart rate zones · {source}</h3>
      <p>Recorded time, without intensity weighting.</p>
      <dl>
        {zones.map(({ name, seconds, range, color }) => {
          const percent = seconds != null && total > 0 ? 100 * seconds / total : null;
          return (
            <div key={name}>
              <dt>{name}{range && <small>{range} bpm</small>}</dt>
              <dd>
                <span aria-hidden="true"><i style={{ width: `${percent ?? 0}%`, background: color }} /></span>
                {elapsedLabel(seconds) ?? '—'}{percent != null && ` · ${Math.round(percent)}%`}
              </dd>
            </div>
          );
        })}
      </dl>
    </section>
  );
}

function Trace({ detail, heart, miles, streets }: { detail: WorkoutDetail; heart: WorkoutHeart; miles: boolean; streets: boolean }) {
  const [highlight, setHighlight] = useState<WorkoutSample | null>(null);
  const charts = hasWorkoutCharts(detail.samples);
  return (
    <div className="workout-trace" data-paired={charts && !!detail.segments.length}>
      {detail.segments.length > 0 && <WorkoutMap segments={detail.segments} miles={miles} highlight={highlight} defaultStreets={streets} />}
      {charts ? <WorkoutCharts samples={detail.samples} heart={heart} miles={miles} onFocus={setHighlight} />
        : <p>No recorded chart samples for this workout.</p>}
    </div>
  );
}

export function WorkoutCard({ compact, ...props }: WorkoutProps & { workout: WorkoutEntry; compact: boolean }) {
  return <WorkoutContent {...props} mode={compact ? 'row' : 'card'} />;
}

export function WorkoutDialog(props: WorkoutProps) {
  const { route, navigate } = useNavigation();
  const { days, today } = props.data;
  const workout = useMemo(() => workoutById(days, today, route.workout), [days, today, route.workout]);
  useEffect(() => {
    if (route.workout && !workout) {
      navigate({ workout: undefined }, { replace: true, scroll: route.workouts?.all || route.workouts?.day ? 'workouts' : 'none' });
    }
  }, [route, workout, navigate]);
  if (!workout || route.panel) return null;
  return <WorkoutContent key={route.workout} {...props} workout={workout} mode="dialog" />;
}

function WorkoutContent({ workout: w, data, api, mode, saveLinks, reconnect }: WorkoutProps & {
  workout: WorkoutEntry; mode: 'row' | 'card' | 'dialog';
}) {
  const { link, close } = useNavigation();
  const [showMap, setShowMap] = useState<boolean>();
  const [googleOnly, setGoogleOnly] = useState(false);
  const [loaded, setLoaded] = useState<{ key: string; days: HealthData['days']; detail: WorkoutDetail }>();
  const { days } = data;
  const compact = mode === 'row';
  const id = w.id;
  const source = workoutSource(w);
  const standalone = isStandaloneImport(source);
  const summaryOnly = source === 'strava';
  const links = id && !standalone ? data.workoutLinks?.[id] : undefined;
  const endurain = hasEndurainDetail(w, !!data.endurainUrl, links);
  const miles = !!data.layout?.workoutMiles;
  const streets = !!data.layout?.workoutStreets;
  const canMap = !!id && !summaryOnly && (endurain || data.grants.includes('location'));
  const preview = mode === 'card' && canMap && (showMap ?? (!!data.layout?.previewRoutes && w.hasGps === true));
  const preferEndurain = endurain && !googleOnly;
  const key = id && !summaryOnly && (preview || mode === 'dialog')
    ? JSON.stringify([id, source, preferEndurain, data.endurainUrl, links, w.sourceLinks, w.startTime, data.grants]) : undefined;
  const sample = useMemo(() => !api && key ? sampleWorkoutDetail(w) : undefined, [api, key, w]);
  const detail = sample ?? (loaded && loaded.key === key && loaded.days === days ? loaded.detail : undefined);
  const activity = detail?.endurain;
  const shortcuts = workoutShortcuts(w, links, activity?.links);
  const title = activity?.name ?? (googleOnly ? null : w.endurainName) ?? w.stravaName ?? workoutTitle(w);
  const time = `${String(Math.floor(w.startMinute / 60)).padStart(2, '0')}:${String(w.startMinute % 60).padStart(2, '0')}`;
  const when = `${dateLabel(w.date, { day: 'numeric', month: 'short', year: 'numeric' })} · ${time}`;

  useEffect(() => {
    if (!key || !id || !api) return;
    return readDetail(days, api, id, key, preferEndurain, detail => setLoaded({ key, days, detail }));
  }, [api, days, id, key, preferEndurain]);

  const badgeSource = source === 'google' && activity ? 'both' : source;
  const badge = (
    <span className="exercise-source" data-source={badgeSource}>
      {workoutSourceLabels[badgeSource]}
    </span>
  );
  const highlights = <Highlights compact={compact} rows={workoutHighlights(w, miles, googleOnly ? w.averageBpm ?? null : activity?.averageBpm ?? undefined,
    detail?.maxBpm ?? (googleOnly ? null : w.maxBpm))} />;
  const loading = <output>Loading workout…</output>;
  const noMap = <p>{w.hasGps === false ? 'No GPS recorded' : 'No GPS track available for this workout.'}</p>;

  if (mode === 'dialog') {
    const dismiss = () => close({ workout: undefined });
    const heart = standalone ? { ...workoutHeart(w, undefined, activity), source: workoutSourceLabels[source] }
      : workoutHeart(w, days.find(day => day.date === w.date)?.heartZones, activity);
    const match = standalone ? null : links?.separate ? 'Kept separate' : w.match === 'automatic' ? 'Matched automatically'
      : w.match === 'strava' ? 'Matched via Strava' : w.match === 'link' ? 'Matched by saved link' : null;
    return (
      <Dialog open onOpenChange={(_, event) => { if (!event.open) dismiss(); }}>
        <DialogSurface className="connection-panel workout-dialog">
          <DialogBody>
            <DialogTitle action={<Button appearance="subtle" aria-label="Close workout" icon={<Dismiss20Regular />} onClick={dismiss} />}>
              {title}
            </DialogTitle>
            <DialogContent className="workout-body">
              <p className="workout-attribution">
                <time dateTime={`${w.date}T${time}`}>{when}{activity?.location && ` · ${activity.location}`}</time>
                {badge}{match && <span>{match}</span>}
              </p>
              {highlights}
              <div className="workout-tools">
                <ActivityLinks workout={w} days={days} miles={miles} links={links} shortcuts={shortcuts} preview={!api} save={saveLinks}
                  endurainBase={data.strava ? null : data.endurainUrl ?? data.layout?.endurainBaseUrl} />
                {endurain && !standalone && id && (
                  <button type="button" className="workout-source" onClick={() => setGoogleOnly(!googleOnly)}>
                    {googleOnly ? 'Look up in Endurain' : 'Use Google Health only'}
                  </button>
                )}
              </div>
              {!summaryOnly && (!id ? <p>Choose Sync now to refresh the workout ID and load charts.</p> : !detail ? loading : (
                <>
                  {detail.notice && <p className="workout-notice" role="alert">{detail.notice}</p>}
                  <h3>{detail.googleFallback ? 'Endurain summary · Google Health charts'
                    : activity || standalone ? 'Endurain activity' : api ? 'Google Health activity' : 'Sample activity'}</h3>
                  {activity && <RecordedMetrics activity={activity} miles={miles} />}
                  {!detail.segments.length && (api && !standalone && !data.grants.includes('location') && w.hasGps !== false
                    ? <div className="route-access"><button type="button" onClick={reconnect}>Enable maps</button>
                      <p>To see Google GPS tracks, reconnect with Workout routes and Activity.</p></div> : noMap)}
                  <Trace key={key} detail={detail} heart={heart} miles={miles} streets={streets} />
                </>
              ))}
              <WorkoutZones heart={heart} />
              <h3>{workoutSourceLabels[source]} summary</h3>
              <Measurements workout={w} miles={miles} />
            </DialogContent>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    );
  }

  const details = link({ workout: workoutKey(w) }, { modal: true });
  const start = workoutClock(w.startMinute);
  const Icon = w.isRun ? Run24Regular : w.type.includes('WALK') ? Steps24Regular
    : /BIK|CYCL/.test(w.type) ? VehicleBicycle24Regular : w.type.includes('SWIM') ? SwimmingPool24Regular
    : /STRENGTH|WEIGHT/.test(w.type) ? Dumbbell24Regular : Sport24Regular;
  const quickLinks = (shortcuts.endurain || shortcuts.strava) && (
    <div className="workout-links workout-shortcuts">
      <ActivityShortcuts links={shortcuts} compactLabel={`${title} · ${when}`}
        showStravaLabel={summaryOnly || source === 'google-strava'} />
    </div>
  );
  const heading = (
    <a className="workout-heading" aria-haspopup="dialog" {...details}>
      <span className="exercise-icon" data-run={w.isRun}><Icon /></span>
      <span className="exercise-activity">
        {compact && <time dateTime={`${w.date}T${time}`}>{dateLabel(w.date, { weekday: 'short', month: 'short', day: 'numeric' })}
          <span className="workout-start"> · {start}</span>
        </time>}
        <strong>{title}{!summaryOnly && w.hasGps && <span className="exercise-gps"><Map16Regular /> GPS</span>}</strong>
        {!compact && <time dateTime={`${w.date}T${time}`}>{when}{activity?.location && ` · ${activity.location}`}</time>}
        {badge}
      </span>
      {compact && <>
        <span className="exercise-brief">
          {[start, elapsedLabel(w.activeSeconds ?? w.elapsedSeconds), workoutDistance(w.distanceMeters, miles)].filter(Boolean).join(' · ')}
        </span>
        {highlights}
      </>}
      <ChevronRight20Regular />
    </a>
  );

  if (compact) return <div className="workout-row">{heading}{quickLinks}</div>;
  return (
    <article className="workout-card">
      {heading}
      {highlights}
      {preview && (!detail ? loading : detail.segments.length
        ? <WorkoutMap key={String(streets)} segments={detail.segments} miles={miles} defaultStreets={streets} /> : noMap)}
      <div className="workout-actions">
        <a aria-haspopup="dialog" {...details}>{summaryOnly ? 'View summary' : 'View details'}</a>
        {canMap && w.hasGps !== false && (
          <button type="button" aria-expanded={preview}
            onClick={() => { if (preview) setLoaded(undefined); setShowMap(!preview); }}>
            {preview ? 'Hide route' : w.hasGps ? 'Show route' : 'Check for route'}
          </button>
        )}
        {quickLinks}
      </div>
    </article>
  );
}
