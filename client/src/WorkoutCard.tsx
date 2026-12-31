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
import {
  workoutPace, workoutShortcuts, workoutSource, type EndurainActivity, type WorkoutEntry, type WorkoutLinks, type WorkoutSample,
} from './exercise.ts';
import { altitudeLabel, elapsedLabel, paceLabel, speedLabel, workoutDistance, workoutTitle } from './workoutFormat.ts';
import { hasEndurainDetail, loadWorkoutDetail, sampleWorkoutDetail, type WorkoutDetail } from './workoutDetail.ts';
import { hasWorkoutCharts, workoutClock, workoutHeart, type WorkoutHeart } from './workoutCharts.ts';
import { WorkoutCharts } from './WorkoutCharts.tsx';
import { WorkoutMap } from './WorkoutMap.tsx';
import './workoutTools.css';

interface Props {
  workout: WorkoutEntry;
  compact: boolean;
  api?: Api;
  data: HealthData;
  reconnect: () => void;
  saveLinks: (id: string, links: WorkoutLinks) => Promise<void>;
}

function Highlights({ workout: w, detail, miles }: { workout: WorkoutEntry; detail?: WorkoutDetail; miles: boolean }) {
  const pace = workoutPace(w);
  const pulse = detail?.endurain?.averageBpm ?? w.averageBpm;
  const peak = detail?.maxBpm;
  const rows = [
    ['Distance', workoutDistance(w.distanceMeters, miles), 'activity'],
    ['Time', elapsedLabel(w.activeSeconds ?? w.elapsedSeconds), 'ink'],
    ['Avg pace', paceLabel(pace, miles), 'distance'],
    ['Avg heart rate', pulse == null ? null : `${Math.round(pulse)} bpm`, 'heart'],
    peak != null ? ['Max heart rate', `${Math.round(peak)} bpm`, 'heart']
      : w.elevationGainMeters != null ? ['Elevation gain', altitudeLabel(w.elevationGainMeters, miles), 'teal']
      : ['Steps', w.steps?.toLocaleString('en-US'), 'teal'],
    ['Calories', w.calories == null ? null : `${Math.round(w.calories)} kcal`, 'zone'],
  ];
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

export function WorkoutCard({ workout: w, data, api, compact, saveLinks, reconnect }: Props) {
  const [open, setOpen] = useState(false);
  const [showMap, setShowMap] = useState<boolean>();
  const [googleOnly, setGoogleOnly] = useState(false);
  const [loaded, setLoaded] = useState<{ key: string; detail: WorkoutDetail }>();
  const id = w.id;
  const source = workoutSource(w);
  const standalone = source === 'endurain';
  const links = id && !standalone ? data.workoutLinks?.[id] : undefined;
  const endurain = hasEndurainDetail(w, !!data.endurainUrl, links);
  const miles = !!data.layout?.workoutMiles;
  const streets = !!data.layout?.workoutStreets;
  const canMap = !!id && (endurain || data.grants.includes('location'));
  const preview = !compact && canMap && (showMap ?? (!!data.layout?.previewRoutes && w.hasGps === true));
  const requested = preview || open;
  const preferEndurain = endurain && !googleOnly;
  const key = JSON.stringify([id, source, preferEndurain, data.endurainUrl, links, w.sourceLinks, w.startTime, data.grants]);
  const sample = useMemo(() => !api && requested ? sampleWorkoutDetail(w) : undefined, [api, requested, w]);
  const detail = sample ?? (requested && loaded?.key === key ? loaded.detail : undefined);
  const activity = detail?.endurain;
  const shortcuts = workoutShortcuts(w, links, activity?.links);
  const heart = !open ? null : standalone ? { ...workoutHeart(w, undefined, activity), source: 'Endurain' }
    : workoutHeart(w, data.days.find(day => day.date === w.date)?.heartZones, activity);
  const title = activity?.name ?? (googleOnly ? null : w.endurainName) ?? workoutTitle(w);
  const time = `${String(Math.floor(w.startMinute / 60)).padStart(2, '0')}:${String(w.startMinute % 60).padStart(2, '0')}`;
  const when = `${dateLabel(w.date, { day: 'numeric', month: 'short', year: 'numeric' })} · ${time}`;
  const Icon = w.isRun ? Run24Regular : w.type.includes('WALK') ? Steps24Regular
    : /BIK|CYCL/.test(w.type) ? VehicleBicycle24Regular : w.type.includes('SWIM') ? SwimmingPool24Regular
    : /STRENGTH|WEIGHT/.test(w.type) ? Dumbbell24Regular : Sport24Regular;

  useEffect(() => {
    if (!requested || !id || !api) return;
    const controller = new AbortController();
    loadWorkoutDetail(api, id, preferEndurain, controller.signal).then(detail => {
      if (!controller.signal.aborted) setLoaded({ key, detail });
    }).catch(() => {
      if (!controller.signal.aborted) setLoaded({ key, detail: { samples: [], segments: [], notice: 'Could not load this workout.' } });
    });
    return () => controller.abort();
  }, [api, id, key, preferEndurain, requested]);

  function close() {
    setOpen(false);
    setGoogleOnly(false);
    if (!preview) setLoaded(undefined);
  }

  const paired = source === 'both' || (!standalone && !!activity);
  const badge = (
    <span className="exercise-source" data-source={paired ? 'both' : source}>
      {paired ? 'Google Health + Endurain' : standalone ? 'Endurain' : 'Google Health'}
    </span>
  );
  const match = links?.separate ? 'Kept separate' : w.match === 'automatic' ? 'Matched automatically'
    : w.match === 'strava' ? 'Matched via Strava' : w.match === 'link' ? 'Matched by saved link' : null;
  const quickLinks = (shortcuts.endurain || shortcuts.strava) && (
    <div className="workout-links workout-shortcuts">
      <ActivityShortcuts links={shortcuts} compactLabel={`${title} · ${when}`} />
    </div>
  );
  const heading = (
    <button type="button" className="workout-heading" aria-haspopup="dialog" onClick={() => setOpen(true)}>
      <span className="exercise-icon" data-run={w.isRun}><Icon /></span>
      <span className="exercise-activity">
        {compact && <time dateTime={`${w.date}T${time}`}>{dateLabel(w.date, { weekday: 'short', month: 'short', day: 'numeric' })}</time>}
        <strong>{title}{w.hasGps && <span className="exercise-gps"><Map16Regular /> GPS</span>}</strong>
        {!compact && <time dateTime={`${w.date}T${time}`}>{when}{activity?.location && ` · ${activity.location}`}</time>}
        {badge}
      </span>
      {compact && <span className="exercise-brief">
        {[workoutClock(w.startMinute), elapsedLabel(w.activeSeconds ?? w.elapsedSeconds), workoutDistance(w.distanceMeters, miles)]
          .filter(Boolean).join(' · ')}
      </span>}
      <ChevronRight20Regular />
    </button>
  );
  const highlights = <Highlights workout={w} detail={detail} miles={miles} />;
  const loading = <output>Loading workout…</output>;
  const noMap = <p>{w.hasGps === false ? 'No GPS recorded' : 'No GPS track available for this workout.'}</p>;

  return (
    <>
      {compact ? <div className="workout-row">{heading}{quickLinks}</div> : (
        <article className="workout-card">
          {heading}
          {highlights}
          {preview && (!detail ? loading : detail.segments.length
            ? <WorkoutMap key={String(streets)} segments={detail.segments} miles={miles} defaultStreets={streets} /> : noMap)}
          <div className="workout-actions">
            <button type="button" aria-haspopup="dialog" onClick={() => setOpen(true)}>View details</button>
            {canMap && w.hasGps !== false && (
              <button type="button" aria-expanded={preview}
                onClick={() => { if (preview) setLoaded(undefined); setShowMap(!preview); }}>
                {preview ? 'Hide route' : w.hasGps ? 'Show route' : 'Check for route'}
              </button>
            )}
            {quickLinks}
          </div>
        </article>
      )}
      {heart && (
        <Dialog open onOpenChange={(_, event) => { if (!event.open) close(); }}>
          <DialogSurface className="connection-panel workout-dialog">
            <DialogBody>
              <DialogTitle action={<Button appearance="subtle" aria-label="Close workout" icon={<Dismiss20Regular />} onClick={close} />}>
                {title}
              </DialogTitle>
              <DialogContent className="workout-body">
                <p className="workout-attribution">
                  <time dateTime={`${w.date}T${time}`}>{when}{activity?.location && ` · ${activity.location}`}</time>
                  {badge}{match && <span>{match}</span>}
                </p>
                {highlights}
                <div className="workout-tools">
                  <ActivityLinks workout={w} days={data.days} miles={miles} links={links} shortcuts={shortcuts} preview={!api} save={saveLinks}
                    endurainBase={data.endurainUrl ?? data.layout?.endurainBaseUrl} />
                  {endurain && !standalone && id && (
                    <button type="button" className="workout-source" onClick={() => setGoogleOnly(!googleOnly)}>
                      {googleOnly ? 'Look up in Endurain' : 'Use Google Health only'}
                    </button>
                  )}
                </div>
                {!id ? <p>Choose Sync now to refresh the workout ID and load charts.</p> : !detail ? loading : (
                  <>
                    {detail.notice && <p className="workout-notice" role="alert">{detail.notice}</p>}
                    <h3>{detail.googleFallback ? 'Endurain summary · Google Health charts'
                      : activity || standalone ? 'Endurain activity' : api ? 'Google Health activity' : 'Sample activity'}</h3>
                    {activity && <RecordedMetrics activity={activity} miles={miles} />}
                    {!detail.segments.length && (api && !standalone && !data.grants.includes('location') && w.hasGps !== false
                      ? <div className="route-access"><button type="button" onClick={() => { close(); reconnect(); }}>Enable maps</button>
                        <p>To see Google GPS tracks, reconnect with Workout routes and Activity.</p></div> : noMap)}
                    <Trace key={key} detail={detail} heart={heart} miles={miles} streets={streets} />
                  </>
                )}
                <WorkoutZones heart={heart} />
                <h3>{standalone ? 'Endurain' : 'Google Health'} summary</h3>
                <Measurements workout={w} miles={miles} />
              </DialogContent>
            </DialogBody>
          </DialogSurface>
        </Dialog>
      )}
    </>
  );
}
