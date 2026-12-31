import { useState } from 'react';
import { Button, Link } from '@fluentui/react-components';
import { HeartPulse24Regular } from '@fluentui/react-icons';
import { errorText, type Api } from './api.ts';
import { dateLabel, type Dashboard, type Day } from './health.ts';
import { withingsReadings, type WithingsSeries } from './withings.ts';
import './wellness.css';
import './withings.css';

interface ProfileProps {
  dashboard: Dashboard;
  api: Api;
  changed: (dashboard: Dashboard) => void;
}

export function WithingsProfile({ dashboard, api, changed }: ProfileProps) {
  const [pending, setPending] = useState<'connect' | 'disconnect' | null>(null);
  const [error, setError] = useState<string | null>(null);
  if (!dashboard.withings) return null;
  const { configured, connected, reconnectRequired, lastSyncedAt, from, redirectUri } = dashboard.withings;
  const linked = connected || reconnectRequired;
  const status = !configured ? 'Not configured' : reconnectRequired ? 'Reconnect required'
    : connected ? 'Connected' : 'Not connected';

  async function update(action: 'connect' | 'disconnect') {
    if (pending) return;
    setPending(action);
    setError(null);
    try {
      if (action === 'connect') window.location.assign(await api.connectWithings());
      else changed(await api.disconnectWithings());
    } catch (cause) {
      setError(errorText(cause));
    } finally { setPending(null); }
  }

  return (
    <section className="withings-profile">
      <div>
        <h2>Withings</h2>
        <p aria-live="polite">{status}
          {lastSyncedAt ? <> · Last synced <time dateTime={lastSyncedAt}>{new Date(lastSyncedAt).toLocaleString('en-US', {
            timeZone: dashboard.timeZone, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
          })}</time></> : linked && ' · Not synced yet'}
          {from && <> · History from <time dateTime={from}>{dateLabel(from, { dateStyle: 'medium' })}</time></>}
        </p>
      </div>
      <p>Sync blood pressure, bone mass and body water mass from Withings to the Health tab.</p>
      {linked && <p>Disconnecting or switching accounts removes the previous readings from this dashboard, not from Withings.</p>}
      {!configured ? (
        <ol className="setup-guide">
          <li>Register this callback URL in your <Link href="https://developer.withings.com/dashboard/" target="_blank"
            rel="noopener noreferrer">Withings application</Link>:<code>{redirectUri}</code></li>
          <li>Ask the dashboard operator to set these environment variables on the server:
            <code>HEALTH_DASHBOARD_WITHINGS_CLIENT_ID</code>
            <code>HEALTH_DASHBOARD_WITHINGS_CLIENT_SECRET</code>
          </li>
        </ol>
      ) : <details className="setup-guide"><summary>Withings callback URL</summary><code>{redirectUri}</code></details>}
      {(error || dashboard.withings.error) && <p className="error-text" role="alert">{error || dashboard.withings.error}</p>}
      {(configured || linked) && (
        <div className="withings-actions">
          {configured && <Button type="button" appearance="primary" disabled={!!pending} onClick={() => update('connect')}>
            {pending === 'connect' ? 'Connecting…' : linked ? 'Reconnect Withings' : 'Connect Withings'}
          </Button>}
          {linked && <Button type="button" disabled={!!pending} onClick={() => update('disconnect')}>
            {pending === 'disconnect' ? 'Disconnecting…' : 'Disconnect Withings'}
          </Button>}
        </div>
      )}
    </section>
  );
}

function Readings({ rows, dated = false }: { rows: WithingsSeries['selected']; dated?: boolean }) {
  // The timestamp already carries the dashboard's local time and offset.
  return (
    <ul>
      {rows.map(({ date, at, value }, i) => (
        <li key={`${at}-${i}`}>
          <strong>{value}</strong>
          <time dateTime={at}>{dated && `${dateLabel(date)} · `}{at.slice(11, 19)}</time>
        </li>
      ))}
    </ul>
  );
}

function Measure({ title, series, date }: { title: string; series: WithingsSeries; date: string }) {
  const { selected, history } = series;
  return (
    <section className="withings-measure">
      <h3>{title}</h3>
      {selected.length ? <Readings rows={selected} /> : <p>No reading on {dateLabel(date)}</p>}
      {history.length > 0 && (
        <div className="withings-history">
          <p>Previous 30 days</p>
          <Readings rows={history.slice(0, 3)} dated />
          {history.length > 3 && (
            <details>
              <summary>{history.length - 3} older {history.length === 4 ? 'reading' : 'readings'}</summary>
              <Readings rows={history.slice(3)} dated />
            </details>
          )}
        </div>
      )}
    </section>
  );
}

export function WithingsPanel({ days, date }: { days: Day[]; date: string }) {
  const { pressure, boneMass, bodyWater } = withingsReadings(days, date);
  const hasReadings = [pressure, boneMass, bodyWater].some(series => series.selected.length || series.history.length);
  return (
    <section className="wellness-card withings-panel">
      <div className="wellness-heading">
        <span className="tile" aria-hidden="true"><HeartPulse24Regular /></span>
        <div><h2>Withings readings</h2><p><time dateTime={date}>{dateLabel(date, { dateStyle: 'medium' })}</time></p></div>
      </div>
      {hasReadings ? (
        <>
          <div className="withings-measures">
            <Measure title="Blood pressure" series={pressure} date={date} />
            <Measure title="Bone mass" series={boneMass} date={date} />
            <Measure title="Body water mass" series={bodyWater} date={date} />
          </div>
          <p>Blood pressure shows systolic/diastolic (mmHg). Body water mass (kg) is separate from fluid intake (mL).</p>
        </>
      ) : <p>No blood pressure, bone mass or body water readings for this date or the previous 30 days.</p>}
    </section>
  );
}
