import { useState } from 'react';
import { Button, Link } from '@fluentui/react-components';
import { DataTrending20Regular, HeartPulse24Regular } from '@fluentui/react-icons';
import { errorText, type Api } from './api.ts';
import { dateLabel, metrics, type Dashboard, type Day, type Metric } from './health.ts';
import { withingsReadings, type WithingsSeries } from './withings.ts';
import { useNavigation } from './navigation.tsx';
import './wellness.css';
import './withings.css';

interface ProfileProps {
  dashboard: Dashboard;
  api: Api;
  changed: (dashboard: Dashboard) => void;
}

export function WithingsProfile({ dashboard, api, changed }: ProfileProps) {
  const { remember } = useNavigation();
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
      if (action === 'connect') {
        const destination = await api.connectWithings();
        remember('withings');
        window.location.assign(destination);
      } else changed(await api.disconnectWithings());
    } catch (cause) {
      setError(errorText(cause));
    } finally { setPending(null); }
  }

  return (
    <section className="profile-card withings-profile">
      <div>
        <h2>Withings</h2>
        <p aria-live="polite">{status}
          {lastSyncedAt ? <> · Last synced <time dateTime={lastSyncedAt}>{new Date(lastSyncedAt).toLocaleString('en-US', {
            timeZone: dashboard.timeZone, month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', timeZoneName: 'short',
          })}</time></> : linked && ' · Not synced yet'}
          {from && <> · History from <time dateTime={from}>{dateLabel(from, { dateStyle: 'medium' })}</time></>}
        </p>
      </div>
      <p>Sync individual weigh-ins, body composition, blood pressure and other measurements to Health.
        {' '}Availability depends on the device, region and Withings API plan.</p>
      {dashboard.withings.coreOnly && <p>Withings only accepted the core measurements on the last import.</p>}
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
      {rows.map(({ date, at, value, source, calculated }, i) => (
        <li key={`${at}-${i}`}>
          <strong>{value}</strong>
          <time dateTime={at}>{dated && `${dateLabel(date)} · `}{at.slice(11, 19)}</time>
          {(source || calculated) && <small>{[source, calculated && 'Calculated'].filter(Boolean).join(' · ')}</small>}
        </li>
      ))}
    </ul>
  );
}

type Explore = (metric: Metric) => void;

function Measure({ metric, series, date, explore }: { metric: Metric; series: WithingsSeries; date: string; explore: Explore }) {
  const { selected, history } = series;
  if (!selected.length && !history.length) return null;
  const pressure = metric === 'systolic';
  const older = selected.length ? history : history.slice(1);
  return (
    <section className="withings-measure">
      <div className="withings-heading">
        <h3>{pressure ? 'Blood pressure' : metrics[metric].label}</h3>
        <div className="withings-trends">
          {(pressure ? ['systolic', 'diastolic'] as const : [metric]).map(key => (
            <Button key={key} type="button" size="small" appearance="subtle" icon={<DataTrending20Regular />}
              aria-label={`${metrics[key].label} trend`} title={`${metrics[key].label} trend`} onClick={() => explore(key)}>
              {pressure && (key === 'systolic' ? 'SYS' : 'DIA')}
            </Button>
          ))}
        </div>
      </div>
      {selected.length ? <Readings rows={selected} /> : <>
        <p>Last reading before {dateLabel(date)}</p>
        <Readings rows={history.slice(0, 1)} dated />
      </>}
      {older.length > 0 && (
        <details className="withings-history">
          <summary>{older.length} earlier {older.length === 1 ? 'reading' : 'readings'} · 30 days</summary>
          <Readings rows={older} dated />
        </details>
      )}
    </section>
  );
}

function BodyRegions({ groups }: { groups: ReturnType<typeof withingsReadings>['segments'] }) {
  const { route, navigate } = useNavigation();
  const selected = groups.find(group => group.at === route.scan) ?? groups[0];
  if (!selected) return null;
  const regions = new Map<string, typeof selected.readings>();
  for (const row of selected.readings) {
    const rows = regions.get(row.region) ?? [];
    rows.push(row);
    regions.set(row.region, rows);
  }
  return (
    <section className="withings-regions">
      <h3>Body composition by region</h3>
      <label>Scan
        <select value={selected.at} onChange={event => navigate({ scan: event.target.value })}>
          {groups.map((group, i) => (
            <option key={i} value={group.at}>
              {dateLabel(group.date, { dateStyle: 'medium' })} · {group.at.slice(11, 19)}
            </option>
          ))}
        </select>
        {selected.source && <span>{selected.source}</span>}
      </label>
      <div className="withings-measures">
        {[...regions].map(([region, rows]) => (
          <section key={region} className="withings-measure">
            <h4>{region}</h4>
            <dl>
              {rows.map(({ metric, value }, i) => <div key={i}><dt>{metrics[metric].label}</dt><dd>{value}</dd></div>)}
            </dl>
          </section>
        ))}
      </div>
    </section>
  );
}

export function WithingsPanel({ days, date, imperial, explore }: { days: Day[]; date: string; imperial?: boolean; explore: Explore }) {
  const { pressure, weight, boneMass, bodyWater, details, segments } = withingsReadings(days, date, imperial);
  const hasReadings = [pressure, weight, boneMass, bodyWater].some(series => series.selected.length || series.history.length)
    || details.length > 0 || segments.length > 0;
  const props = { date, explore };
  return (
    <section className="wellness-card withings-panel">
      <div className="wellness-heading">
        <span className="tile" aria-hidden="true"><HeartPulse24Regular /></span>
        <div><h2>Withings readings</h2><p><time dateTime={date}>{dateLabel(date, { dateStyle: 'medium' })}</time></p></div>
      </div>
      {hasReadings ? (
        <>
          <div className="withings-measures">
            <Measure metric="weightKg" series={weight} {...props} />
            <Measure metric="systolic" series={pressure} {...props} />
            <Measure metric="boneMassKg" series={boneMass} {...props} />
            <Measure metric="bodyWaterKg" series={bodyWater} {...props} />
            {details.map(({ key, series }) => <Measure key={key} metric={key} series={series} {...props} />)}
          </div>
          <BodyRegions key={date} groups={segments} />
          <p>Calculated percentages use mass and weight from the same weigh-in.
            {' '}Body water ({imperial ? 'lb' : 'kg'}) is separate from fluid intake.
            {' '}Nerve readings can differ from the app’s monthly result.</p>
        </>
      ) : <p>No Withings readings for this date or the previous 30 days.</p>}
      <p>Some measurements require Withings’ Advanced Biomarkers plan. Heart age, cardio efficiency and cardio
        responsiveness can be logged under Today → From Android.</p>
    </section>
  );
}
