import { useState } from 'react';
import { Checkbox } from '@fluentui/react-components';
import { CheckmarkCircle20Regular, ErrorCircle20Regular, Warning20Regular } from '@fluentui/react-icons';
import type { Dashboard } from './health.ts';

const outcomes = {
  success: { label: 'Succeeded', Icon: CheckmarkCircle20Regular },
  partial: { label: 'Partial', Icon: Warning20Regular },
  failed: { label: 'Failed', Icon: ErrorCircle20Regular },
};

const duration = (ms: number) => ms < 1000 ? `${ms} ms` :
  ms < 60000 ? `${(ms / 1000).toFixed(1)} s` : `${Math.floor(ms / 60000)}m ${Math.floor(ms / 1000) % 60}s`;

export function SyncHistory({ dashboard }: { dashboard: Dashboard }) {
  const [issuesOnly, setIssuesOnly] = useState(false);
  const history = dashboard.syncHistory ?? [];
  if (!history.length) {
    return dashboard.syncRunning ? <output>Sync in progress…</output> : <p>No sync attempts recorded yet. Use <strong>Sync now</strong> to start one.</p>;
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
      {dashboard.syncRunning && <output>Sync in progress. This list will update when it finishes.</output>}
      {visible.length === 0 && <output>No issues in recent syncs.</output>}
      <ol className="sync-history">
        {visible.map(({ at, trigger, outcome, durationMs, issues, windowDays, retries, completedStreams }, i) => {
          const { label, Icon } = outcomes[outcome];
          return (
            <li key={`${at}-${i}`} data-outcome={outcome}>
              <div className="attempt">
                <strong><Icon />{label}</strong>
                <time dateTime={at}>{time.format(new Date(at))}</time>
                <span title={`${durationMs.toLocaleString()} ms`}>{trigger === 'scheduled' ? 'Scheduled' : 'On demand'} · {duration(durationMs)}</span>
              </div>
              {(windowDays != null || !!retries) && <p className="attempt-detail">
                {[windowDays && `${windowDays} days`, completedStreams != null && `${completedStreams} streams updated`,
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
