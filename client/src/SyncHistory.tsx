import { useState } from 'react';
import { Button, Checkbox } from '@fluentui/react-components';
import { CheckmarkCircle20Regular, ErrorCircle20Regular, Warning20Regular } from '@fluentui/react-icons';
import {
  connectionState, dateLabel, historyPercent, importStatus, syncLookbackInput,
  type Dashboard, type EndurainProgress, type HistoryProgress, type SyncRun,
} from './health.ts';
import { offsetDate } from './dashboard.ts';
import { errorText, type Api, type ImportRange } from './api.ts';
import { useNavigation } from './navigation.tsx';

const outcomes = {
  success: { label: 'Succeeded', Icon: CheckmarkCircle20Regular },
  partial: { label: 'Partial', Icon: Warning20Regular },
  failed: { label: 'Failed', Icon: ErrorCircle20Regular },
};

const duration = (ms: number) => ms < 1000 ? `${ms} ms` :
  ms < 60000 ? `${(ms / 1000).toFixed(1)} s` : `${Math.floor(ms / 60000)}m ${Math.floor(ms / 1000) % 60}s`;

export interface HistoryControls {
  progress: HistoryProgress | null;
  withingsProgress: Dashboard['withings'];
  endurainProgress?: EndurainProgress | null;
  busy: boolean;
  saveSyncSettings: (lookbackDays: number | null) => Promise<void>;
  sync: (options?: Parameters<Api['sync']>[0]) => void;
  syncSource: (source: 'endurain' | 'withings', range?: ImportRange) => void;
  runs: SyncRun[];
  stop: (job: SyncRun) => void;
  syncError: string | null;
}

const calendarDate = (date: string) => dateLabel(date, { dateStyle: 'medium' });
const interval = (from: string, through: string) => from === through ? calendarDate(from) : `${calendarDate(from)} – ${calendarDate(through)}`;
const metricName = (type: string) => type === 'exercise' ? 'Workouts' :
  type === 'daily-sleep-temperature-derivations' ? 'Skin temperature change' : type.replaceAll('-', ' ');
const timestamp = (at: string, timeZone: string) => new Date(at).toLocaleString('en-US', {
  timeZone, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
});
const earliest = '1970-01-01';
const providers = { google: 'Google Health', withings: 'Withings', endurain: 'Endurain' };
const actions = {
  scheduled: 'Scheduled sync', sync: 'Sync', import: 'Import', resume: 'Resume', restart: 'Full re-sync', workouts: 'Recheck workouts',
};
const states = {
  running: 'Running', stopping: 'Stopping', stopped: 'Stopped', interrupted: 'Interrupted',
  complete: 'Complete', paused: 'Paused', failed: 'Needs attention',
};

type HistoryProps = HistoryControls & { dashboard: Dashboard };

function SyncSettings({ dashboard, busy, saveSyncSettings }: HistoryProps) {
  const [draft, setDraft] = useState<string>();
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const { value, days, range } = syncLookbackInput(dashboard, draft);
  const inherited = dashboard.syncLookbackDays === null;
  const changed = draft !== undefined && days !== dashboard.syncLookbackDays;

  async function save(next: number | null) {
    if (busy || saving) return;
    setSaving(true);
    setError(null);
    try {
      if (next !== dashboard.syncLookbackDays) await saveSyncSettings(next);
      setDraft(undefined);
    } catch (cause) {
      setError(errorText(cause));
    } finally {
      setSaving(false);
    }
  }

  return (
    <form className="history-import" aria-label="Regular sync lookback" onSubmit={event => {
      event.preventDefault();
      if (changed && days !== undefined) void save(days);
    }}>
      <div className="history-heading">
        <h2>Regular sync lookback</h2>
        <output>{saving ? 'Saving…' : changed ? 'Not saved' : inherited ? 'Server default' : 'Saved for you'}</output>
      </div>
      <div className="history-actions">
        <label>Days back (0–30)
          <input type="number" required min={0} max={30} step={1} inputMode="numeric" value={value}
            disabled={busy || saving} aria-invalid={days === undefined} aria-describedby="lookback-help"
            onChange={event => { setDraft(event.target.value); setError(null); }} />
        </label>
        <Button type="submit" appearance="primary" disabled={busy || saving || !changed || days === undefined}>Save</Button>
        <Button type="button" disabled={busy || saving || (inherited && !changed)} onClick={() => save(null)}>
          Use server default ({dashboard.defaultSyncLookbackDays})
        </Button>
      </div>
      <p id="lookback-help" aria-live="polite">{range
        ? `Connected services recheck ${range}. Import start dates stay the same.`
        : <span className="error-text">Enter a whole number from 0 to 30.</span>}</p>
      {error && <p role="alert" className="error-text">{error}</p>}
    </form>
  );
}

function HistoryHeading({ name, status }: { name: string; status: ReturnType<typeof importStatus> }) {
  return (
    <div className="history-heading">
      <h2>{name} history</h2>
      <output data-state={status}>{status}</output>
    </div>
  );
}

function ActiveRun({ run, zone, stop }: { run?: SyncRun; zone: string; stop: HistoryControls['stop'] }) {
  if (!run) return null;
  if (run.outcome === 'stopped') return <p>Saved progress kept. Automatic sync is paused until you resume or sync again.</p>;
  if (run.outcome === 'interrupted') return <p>The server stopped before this import finished. Resume from the last saved batch.</p>;
  if (run.outcome !== 'running' && run.outcome !== 'stopping') return null;
  return (
    <div className="history-actions">
      <Button disabled={run.outcome === 'stopping'} onClick={() => stop(run)}>Stop {providers[run.source]}</Button>
      <span>{actions[run.action]} started {timestamp(run.startedAt, zone)}</span>
    </div>
  );
}

function SourceImport({ provider, dashboard, withingsProgress, endurainProgress, busy, syncSource, runs, stop }: HistoryProps & { provider: 'withings' | 'endurain' }) {
  const withings = provider === 'withings' ? withingsProgress ?? dashboard.withings : null;
  const endurain = provider === 'endurain' ? dashboard.endurain : null;
  const source = withings ?? (endurain && (endurainProgress ?? endurain));
  const [selection, setSelection] = useState<string>();
  const [follow, setFollow] = useState<boolean>();
  if (!source || (withings && !withings.connected)) return null;
  const label = withings ? 'Withings' : 'Endurain';
  const google = dashboard.historyDays ?? 90;
  const saved = source.historyDays ?? google;
  const match = follow ?? source.followsGoogle ?? true;
  const start = offsetDate(dashboard.today, 1 - saved);
  const date = match ? offsetDate(dashboard.today, 1 - google) : selection ?? start;
  const range: ImportRange | undefined = match ? (source.followsGoogle ? undefined : { historyDays: 0 })
    : source.followsGoogle || date !== start ? { historyFrom: date } : undefined;
  const checked = source.checkedDays ?? 0;
  const active = withings ? dashboard.withingsRunning : dashboard.endurainRunning;
  const run = runs.find(item => item.source === provider);
  const pending = !!(endurainProgress ?? endurain)?.pending && !!endurain;
  const status = importStatus(active, !!(source.error || withings?.reconnectRequired),
    checked, pending ? 0 : saved, pending || !!source.lastSyncedAt, run);
  return (
    <section className="history-import" aria-label={`${label} history`}>
      <HistoryHeading name={label} status={status} />
      {withings && <p>Weight, body composition, blood pressure and heart measurements</p>}
      {withings?.coreOnly && <p>Withings only accepted the core measurements. Advanced readings may need a different API plan.</p>}
      {endurain && <p>{endurain.imported.toLocaleString()} imported · {endurain.matched.toLocaleString()} matched
        {pending && ' · More history pending'}</p>}
      <progress aria-label={`${label} history checked`} value={checked} max={saved} />
      <p aria-live="polite">{checked.toLocaleString()} of {saved.toLocaleString()} days checked
        {!!checked && source.from && source.through && ` · ${interval(source.from, source.through)}`}
        {status === 'Complete' && source.lastSyncedAt && ` · Last synced ${timestamp(source.lastSyncedAt, dashboard.timeZone)}`}</p>
      <ActiveRun run={run} zone={dashboard.timeZone} stop={stop} />
      {(!withings || withings.configured && !withings.reconnectRequired) && <>
        {!active && <div className="history-actions">
          {(checked < saved || pending || status === 'Stopped' || status === 'Interrupted') &&
            <Button appearance="primary" disabled={busy} onClick={() => syncSource(provider,
              checked < saved || pending ? { resumeHistory: true } : undefined)}>Resume {label}</Button>}
          <Button disabled={busy} onClick={() => syncSource(provider, { restartHistory: true })}>Re-sync {label}</Button>
        </div>}
        <Checkbox label={`Use Google Health start date for ${label}`} checked={match} disabled={busy || active}
          onChange={(_, data) => setFollow(!!data.checked)} />
        <div className="history-actions">
          <label>{label} import start
            <input type="date" min={earliest} max={dashboard.today} value={date} disabled={busy || active || match}
              onChange={e => setSelection(e.target.value)} />
          </label>
          <Button appearance="primary" disabled={busy || active || date < earliest || date > dashboard.today}
            onClick={() => syncSource(provider, range)}>
            {active ? `Syncing ${label}…` : `Sync ${label}`}
          </Button>
        </div>
        <p>Only {label} will sync. Changing the start date keeps previously imported records.</p>
      </>}
      {!active && (source.error || run?.reason) && <p className="error-text">{source.error ?? run?.reason}</p>}
    </section>
  );
}

function GoogleImport(props: HistoryProps) {
  const { dashboard, progress, busy, sync, syncError, runs, stop } = props;
  const run = runs.find(item => item.source === 'google');
  const saved = dashboard.historyDays ?? 90;
  const start = offsetDate(dashboard.today, 1 - saved);
  const [selection, setSelection] = useState<string>();
  const date = selection ?? start;
  const checked = progress ?? dashboard.historyProgress;
  const active = !!dashboard.googleRunning;
  const allowed = connectionState(dashboard).canSync;
  const incomplete = !checked || checked.checked < checked.total;
  const activity = dashboard.grants.includes('activity');
  const current = active && checked?.current;
  const unavailable = !active && dashboard.grants.includes('metrics')
    ? dashboard.days.filter(day => day.skinTemperatureUnavailable && day.date >= start && day.date <= dashboard.today) : [];
  const last = dashboard.syncHistory?.find(attempt => !run || attempt.runId === run.id);
  const issue = last?.issues[0];
  const error = syncError ?? run?.reason ?? dashboard.syncError;
  const status = importStatus(active, !!error || dashboard.reconnectRequired || !!dashboard.partialSync,
    checked?.checked ?? 0, checked?.total ?? 0, !!last, run);
  return (
    <section className="history-import" aria-label="Google Health history">
      <HistoryHeading name="Google Health" status={status} />
      <p><strong>{interval(start, dashboard.today)}</strong> · All imported history is kept.</p>
      {checked && <>
        <progress aria-label="History checked" value={checked.checked} max={checked.total} />
        <p aria-live="polite"><strong>{historyPercent(checked)}%</strong> · {checked.checked.toLocaleString()} of {checked.total.toLocaleString()} checks
          {incomplete && ` · ${(checked.total - checked.checked).toLocaleString()} left`}</p>
        {active && <p>{current ? <><strong>Checking {interval(current.from, current.through)}</strong>
          {' · '}{current.streams.length ? current.streams.map(metricName).join(', ') : 'Recent metrics'}</>
          : 'Google Health sync in progress…'}</p>}
        {status === 'Complete' && <p>All {checked.streams} metrics checked through {calendarDate(dashboard.today)}.
          {dashboard.lastSyncedAt && ` Last synced ${timestamp(dashboard.lastSyncedAt, dashboard.timeZone)}.`}</p>}
        {!active && incomplete && last?.newChecks != null && <p>Last pass: {last.newChecks.toLocaleString()} new checks.</p>}
      </>}
      {unavailable.length > 0 && <p>Google had no usable skin temperature change for{' '}
        {unavailable.slice(0, 3).map(day => calendarDate(day.date)).join('; ')}
        {unavailable.length > 3 && ` and ${unavailable.length - 3} more dates`}.
        {' '}Previously saved readings were kept; otherwise the chart shows a gap.</p>}
      {!active && issue && status === 'Needs attention' && <p>{metricName(issue.operation)}
        {issue.from && issue.through && ` · ${interval(issue.from, issue.through)}`} · <code>{issue.reason}</code></p>}
      {!active && error && <p role="alert" className="error-text">{error}</p>}
      <ActiveRun run={run} zone={dashboard.timeZone} stop={stop} />
      {allowed && !active && <div className="history-actions">
        {(incomplete || status === 'Stopped' || status === 'Interrupted') &&
          <Button appearance="primary" disabled={busy} onClick={() => sync({ resumeHistory: true })}>Resume import</Button>}
        <Button disabled={busy} onClick={() => sync({ restartHistory: true })}>Re-sync Google Health</Button>
      </div>}
      {checked && <details className="metric-progress">
        <summary>{checked.completeStreams} of {checked.streams} metrics complete</summary>
        <p>One check covers one metric on one date, even if there was no reading.</p>
        {checked.metrics?.map(metric => <div key={metric.type}>
          <span>{metricName(metric.type)}</span>
          <span>{metric.checkedDays.toLocaleString()} / {saved.toLocaleString()} days</span>
        </div>)}
      </details>}
      {allowed && <>
        <div className="history-actions">
          <label>Google Health import start
            <input type="date" min={earliest} max={dashboard.today} value={date} disabled={active || busy}
              onChange={e => setSelection(e.target.value)} />
          </label>
          <Button disabled={active || busy || date === start || date < earliest || date > dashboard.today}
            onClick={() => sync({ historyFrom: date })}>Apply date and sync</Button>
        </div>
        <p>Choose any start date through today. A later start doesn’t delete older readings.</p>
        {(activity || dashboard.endurainUrl) && <div className="history-actions">
          <Button disabled={active || busy} onClick={() => sync({ recheckWorkouts: true })}>Recheck workouts</Button>
          {activity && <span>{checked?.workoutDays.toLocaleString() ?? 0} of {saved.toLocaleString()} days checked</span>}
        </div>}
      </>}
    </section>
  );
}

export function HistoryImport(props: HistoryProps) {
  const { runs, dashboard } = props;
  const { route, navigate, link } = useNavigation();
  const { strava } = dashboard;
  return (
    <>
      <SyncSettings key={dashboard.userName} {...props} />
      {strava && <section className="history-import" aria-label="Strava imports">
        <div className="history-heading">
          <h2>Strava imports</h2>
          <output>{strava.receiving ? 'Delivery enabled' : 'Files only'}</output>
        </div>
        <p>{strava.imported.toLocaleString()} imported · {strava.matched.toLocaleString()} matched to Google
          {strava.lastImportedAt && ` · Last received ${timestamp(strava.lastImportedAt, dashboard.timeZone)}`}</p>
        <p>Sync now and scheduled syncs don’t fetch Strava workouts.
          {' '}<a {...link({ panel: 'profile' }, { modal: true })}>Import a file or manage delivery in Profile</a>.</p>
      </section>}
      <p>Resume continues missing dates. Re-sync reads the saved range again and updates records in place, without duplicates.</p>
      {!!runs.length && <details className="import-log" open={!!route.imports} onToggle={event => {
        const open = event.currentTarget.open;
        if (open !== !!route.imports) navigate({ imports: open }, { replace: true });
      }}>
        <summary>Recent imports · {runs.filter(run => run.outcome === 'running' || run.outcome === 'stopping').length} active</summary>
        <ol className="sync-history">
          {runs.map(run => <li key={run.id}>
            <div className="attempt">
              <strong>{providers[run.source]} · {actions[run.action]}</strong>
              <span>{states[run.outcome]}</span>
            </div>
            <p>{interval(run.from, run.through)}
              {!!run.total && ` · ${run.checked?.toLocaleString()} / ${run.total.toLocaleString()} ${run.source === 'google' && run.action !== 'workouts' ? 'checks' : 'days'}`}</p>
            <p className="attempt-detail">Started {timestamp(run.startedAt, dashboard.timeZone)}
              {run.finishedAt && ` · Ended ${timestamp(run.finishedAt, dashboard.timeZone)}`}</p>
            {run.reason && <p className="error-text">{run.reason}</p>}
          </li>)}
        </ol>
      </details>}
      <GoogleImport {...props} />
      <SourceImport {...props} provider="withings" />
      <SourceImport {...props} provider="endurain" />
    </>
  );
}

export function SyncHistory({ dashboard }: { dashboard: Dashboard }) {
  const { route, navigate } = useNavigation();
  const issuesOnly = !!route.issues;
  const history = dashboard.syncHistory ?? [];
  if (!history.length) {
    return dashboard.googleRunning ? <output>Google Health sync in progress…</output> : <p>No Google Health sync attempts recorded yet. Use <strong>Sync now</strong> to start one.</p>;
  }
  const visible = issuesOnly ? history.filter(entry => entry.outcome !== 'success') : history;
  const time = new Intl.DateTimeFormat('en-US', {
    timeZone: dashboard.timeZone, month: 'short', day: 'numeric',
    hour: 'numeric', minute: '2-digit', second: '2-digit',
  });
  return (
    <>
      <h2>Google Health sync attempts</h2>
      <div className="sync-counts">
        {Object.entries(outcomes).map(([outcome, { label, Icon }]) => (
          <div key={outcome} data-outcome={outcome}>
            <strong><Icon />{history.filter(entry => entry.outcome === outcome).length}</strong>
            {label}
          </div>
        ))}
      </div>
      <div className="history-options">
        <span>Last {history.length} {history.length === 1 ? 'attempt' : 'attempts'} · {dashboard.timeZone}</span>
        <Checkbox label="Issues only" checked={issuesOnly} onChange={(_, data) =>
          navigate({ issues: !!data.checked }, { replace: true })} />
      </div>
      {dashboard.googleRunning && <output>Google Health sync in progress. This list will update when it finishes.</output>}
      {visible.length === 0 && <output>No issues in recent syncs.</output>}
      <ol className="sync-history">
        {visible.map(({ at, trigger, outcome, durationMs, issues, windowDays, retries, completedStreams, historyDaysRead, newChecks }, i) => {
          const { label, Icon } = outcomes[outcome];
          return (
            <li key={`${at}-${i}`} data-outcome={outcome}>
              <div className="attempt">
                <strong><Icon />{label}</strong>
                <time dateTime={at}>{time.format(new Date(at))}</time>
                <span title={`${durationMs.toLocaleString()} ms`}>{trigger === 'scheduled' ? 'Scheduled' : 'On demand'} · {duration(durationMs)}</span>
              </div>
              {(windowDays != null || !!retries) && <p className="attempt-detail">
                {[windowDays === 0 ? 'Resumed history' : windowDays && `${windowDays} days`, historyDaysRead && `${historyDaysRead} older days checked`,
                  newChecks != null && `${newChecks.toLocaleString()} new ${newChecks === 1 ? 'check' : 'checks'}`,
                  completedStreams != null && `${completedStreams} streams updated`,
                  retries && `${retries} ${retries === 1 ? 'retry' : 'retries'}`].filter(Boolean).join(' · ')}
              </p>}
              {issues.map(({ operation, status, reason, from, through }, j) => (
                <div key={`${operation}-${j}`} className="sync-issue">
                  {operation} · {status != null && `HTTP ${status} · `}<code>{reason}</code>
                  {from && through && ` · ${interval(from, through)}`}
                  {reason === 'SYNC_DEADLINE' && ' · Overall time limit, not a single metric'}
                </div>
              ))}
            </li>
          );
        })}
      </ol>
    </>
  );
}
