import { useState } from 'react';
import { Button, Checkbox } from '@fluentui/react-components';
import { CheckmarkCircle20Regular, ErrorCircle20Regular, Warning20Regular } from '@fluentui/react-icons';
import { connectionState, dateLabel, type Dashboard, type EndurainProgress, type HistoryProgress } from './health.ts';
import { offsetDate } from './dashboard.ts';
import type { Api } from './api.ts';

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
  sync: (options?: Parameters<Api['sync']>[0]) => void;
  syncSource: (source: 'endurain' | 'withings', historyDays: number) => void;
  syncError: string | null;
}

const historyOptions = [365, 730, 1825, 3650, 7300];
const calendarDate = (date: string) => dateLabel(date, { dateStyle: 'medium' });

type HistoryProps = HistoryControls & { dashboard: Dashboard };

function SourceImport({ provider, dashboard, withingsProgress, endurainProgress, busy, syncSource }: HistoryProps & { provider: 'withings' | 'endurain' }) {
  const withings = provider === 'withings' ? withingsProgress ?? dashboard.withings : null;
  const endurain = provider === 'endurain' ? dashboard.endurain : null;
  const source = withings ?? (endurain && (endurainProgress ?? endurain));
  const [selection, setSelection] = useState<number>();
  if (!source || (withings && !withings.connected)) return null;
  const label = withings ? 'Withings' : 'Endurain';
  const google = dashboard.historyDays ?? 90;
  const saved = source.historyDays ?? google;
  const selected = selection ?? (source.followsGoogle ? 0 : saved);
  const days = selected || google;
  const checked = source.checkedDays ?? 0;
  const active = withings ? dashboard.withingsRunning : dashboard.endurainRunning;
  return (
    <section className="history-import" aria-label={`${label} history`}>
      <h2>{label} history</h2>
      {withings && <p>Weight, body composition, blood pressure and heart measurements</p>}
      {withings?.coreOnly && <p>Withings only accepted the core measurements. Advanced readings may need a different API plan.</p>}
      {endurain && <p>{endurain.imported.toLocaleString()} imported · {endurain.matched.toLocaleString()} matched
        {(endurainProgress ?? endurain).pending && ' · More history pending'}</p>}
      <progress aria-label={`${label} history checked`} value={checked} max={saved} />
      <p aria-live="polite">{checked.toLocaleString()} of {saved.toLocaleString()} days checked
        {!!checked && source.from && source.through && ` · ${calendarDate(source.from)} – ${calendarDate(source.through)}`}</p>
      {(!withings || withings.configured && !withings.reconnectRequired) && <>
        <div className="history-actions">
          <label>{label} range
            <select disabled={busy || active} value={selected} onChange={e => setSelection(Number(e.target.value))}>
              <option value={0}>Match Google Health ({google.toLocaleString()} days)</option>
              {[...new Set([90, ...historyOptions, saved])].sort((a, b) => a - b).map(n =>
                <option key={n} value={n}>{n.toLocaleString()} days · {calendarDate(offsetDate(dashboard.today, 1 - n))}</option>)}
            </select>
          </label>
          <Button appearance="primary" disabled={busy || active} onClick={() => syncSource(provider, selected)}>
            {active ? `Syncing ${label}…` : `Sync ${label}`}
          </Button>
        </div>
        <p>Only {label} will sync. {days < saved
          ? `This removes local ${label} records before ${calendarDate(offsetDate(dashboard.today, 1 - days))}.`
          : 'Choose a different range without changing Google history.'}</p>
      </>}
      {source.error && <p className="error-text">{source.error}</p>}
    </section>
  );
}

function GoogleImport(props: HistoryProps) {
  const { dashboard, progress, busy, sync, syncError } = props;
  const saved = dashboard.historyDays ?? 90;
  const [selection, setSelection] = useState(0);
  const choices = historyOptions.filter(days => days > saved);
  const days = selection > saved ? selection : choices[0];
  const checked = progress ?? dashboard.historyProgress;
  const active = !!dashboard.googleRunning;
  const allowed = connectionState(dashboard).canSync;
  const incomplete = !checked || checked.checked < checked.total;
  const activity = dashboard.grants.includes('activity');
  const percent = checked ? Math.floor(100 * checked.checked / checked.total) : 0;
  return (
    <section className="history-import" aria-label="Google Health history">
      <h2>Google Health history</h2>
      <p>Keep the last <strong>{saved.toLocaleString()} days</strong> on this server, starting {calendarDate(offsetDate(dashboard.today, 1 - saved))}.</p>
      {checked && <>
        <progress aria-label="History checked" value={checked.checked} max={checked.total} />
        <p aria-live="polite">Google Health: {percent}% checked · {checked.completeStreams} of {checked.streams} metrics up to date
          {activity && ` · Workouts checked for ${checked.workoutDays.toLocaleString()} days`}</p>
      </>}
      {activity && dashboard.exerciseFrom && !active && <p>Google workout check: {calendarDate(dashboard.exerciseFrom)} – {calendarDate(dashboard.exerciseThrough ?? dashboard.today)}.
        {' '}Dates without a workout count as checked.</p>}
      {allowed && days && (
        <div className="history-actions">
          <label>Extend history to
            <select disabled={active || busy} value={days} onChange={e => setSelection(Number(e.target.value))}>
              {choices.map(n => <option key={n} value={n}>{n.toLocaleString()} days · {calendarDate(offsetDate(dashboard.today, 1 - n))}</option>)}
            </select>
          </label>
          <Button appearance="primary" disabled={active || busy} onClick={() => sync({ historyDays: days })}>Import older history</Button>
        </div>
      )}
      <p>Sync now checks recent changes and fills gaps, starting with workouts. Large imports can take several syncs.
        {' '}Rechecking workouts also looks for older edits or deletions.</p>
      {allowed && <div className="history-actions">
        {incomplete && <Button disabled={active || busy} onClick={() => sync()}>Resume import</Button>}
        {(activity || dashboard.endurainUrl) && <Button disabled={active || busy} onClick={() => sync({ recheckWorkouts: true })}>Recheck workouts</Button>}
      </div>}
      {syncError && <p role="alert" className="error-text">{syncError}</p>}
    </section>
  );
}

export function HistoryImport(props: HistoryProps) {
  return (
    <>
      <GoogleImport {...props} />
      <SourceImport {...props} provider="withings" />
      <SourceImport {...props} provider="endurain" />
    </>
  );
}

export function SyncHistory({ dashboard }: { dashboard: Dashboard }) {
  const [issuesOnly, setIssuesOnly] = useState(false);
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
        <Checkbox label="Issues only" checked={issuesOnly} onChange={(_, data) => setIssuesOnly(!!data.checked)} />
      </div>
      {dashboard.googleRunning && <output>Google Health sync in progress. This list will update when it finishes.</output>}
      {visible.length === 0 && <output>No issues in recent syncs.</output>}
      <ol className="sync-history">
        {visible.map(({ at, trigger, outcome, durationMs, issues, windowDays, retries, completedStreams, historyDaysRead }, i) => {
          const { label, Icon } = outcomes[outcome];
          return (
            <li key={`${at}-${i}`} data-outcome={outcome}>
              <div className="attempt">
                <strong><Icon />{label}</strong>
                <time dateTime={at}>{time.format(new Date(at))}</time>
                <span title={`${durationMs.toLocaleString()} ms`}>{trigger === 'scheduled' ? 'Scheduled' : 'On demand'} · {duration(durationMs)}</span>
              </div>
              {(windowDays != null || !!retries) && <p className="attempt-detail">
                {[windowDays && `${windowDays} days`, historyDaysRead && `${historyDaysRead} older days checked`,
                  completedStreams != null && `${completedStreams} streams updated`,
                  retries && `${retries} ${retries === 1 ? 'retry' : 'retries'}`].filter(Boolean).join(' · ')}
              </p>}
              {issues.map(({ operation, status, reason }, j) => (
                <div key={`${operation}-${j}`} className="sync-issue">
                  {operation} · {status != null && `HTTP ${status} · `}<code>{reason}</code>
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
