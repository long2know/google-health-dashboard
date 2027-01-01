import { useState } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { ArrowDown20Regular, ArrowUp20Regular, Dismiss20Regular } from '@fluentui/react-icons';
import { errorText } from './api.ts';
import { endurainBaseUrl } from './exercise.ts';
import { goalInput, goals, hasMetric, hasWorkoutWidget, initialLayout, matchingMetrics, missingGrant, panelKeys, sections, setWorkoutWidget } from './dashboard.ts';
import { isBodyMetric, isWithingsMetric, metrics, permissions, type HealthData, type Layout, type Metric, type Section } from './health.ts';

interface EditorProps {
  data: HealthData;
  section: Section;
  close: () => void;
  saveLayout: (value: Layout) => Promise<void>;
  connect?: () => void;
}

export function WidgetEditor({ open, ...props }: EditorProps & { open: boolean }) {
  const [saving, setSaving] = useState(false);
  return (
    <Dialog open={open} onOpenChange={(_, event) => { if (!event.open && !saving) props.close(); }}>
      <DialogSurface className="connection-panel widget-editor">
        <EditorForm {...props} saving={saving} setSaving={setSaving} />
      </DialogSurface>
    </Dialog>
  );
}

function EditorForm({ data, section, close, saveLayout, connect, saving, setSaving }: EditorProps & {
  saving: boolean; setSaving: (value: boolean) => void;
}) {
  const [layout, setLayout] = useState(data.layout ?? initialLayout(data.grants));
  const [selected, setSelected] = useState(() => panelKeys(section, data));
  const [query, setQuery] = useState('');
  const [error, setError] = useState<string | null>(null);
  const matches = matchingMetrics(query);
  const goal = goalInput(layout);
  const shared = (key: Metric) => hasMetric(key, data.grants, data);

  function move(index: number, delta: number) {
    const next = selected.slice();
    const [moved] = next.splice(index, 1);
    next.splice(index + delta, 0, moved!);
    setSelected(next);
  }
  function toggle(key: Metric) {
    setSelected(selected.includes(key) ? selected.filter(k => k !== key) : [...selected, key]);
  }
  async function save() {
    if (!selected.length || saving) return;
    setSaving(true);
    setError(null);
    try {
      await saveLayout({ ...layout, endurainBaseUrl: endurainBaseUrl(layout.endurainBaseUrl), panels: { ...layout.panels, [section]: selected } });
      close();
    } catch (cause) {
      setError(errorText(cause));
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={event => { event.preventDefault(); void save(); }}>
      <DialogBody>
        <DialogTitle action={<Button appearance="subtle" aria-label="Close" icon={<Dismiss20Regular />} disabled={saving} onClick={close} />}>
          Customize {sections[section]}
        </DialogTitle>
        <DialogContent className="panel-content">
          <p>Choose and arrange your key metrics. {section === 'today' && 'The first three appear beside the ring. '}
            {connect ? 'Your layout and goals are saved to your account, not Google.' : 'Preview changes end when you exit.'}</p>
          {section !== 'fitness' && (
            <label className="widget-workouts">
              <input type="checkbox" checked={hasWorkoutWidget(section, layout)}
                onChange={event => setLayout(setWorkoutWidget(layout, section, event.target.checked))} />
              <strong>Recent workouts</strong>
              <small>Show the latest 3 sessions with expandable details on {sections[section]}.
                {!shared('workoutCount') && ' Needs Activity access.'}
              </small>
            </label>
          )}
          <div className="workout-preferences">
            <label>Measurement units
              <select value={layout.workoutMiles ? 'imperial' : 'metric'}
                onChange={event => setLayout({ ...layout, workoutMiles: event.target.value === 'imperial' })}>
                <option value="metric">Metric (km, m, kg)</option>
                <option value="imperial">Imperial (mi, ft, lb)</option>
              </select>
            </label>
            {shared('workoutCount') && <>
              <label><input type="checkbox" checked={layout.previewRoutes ?? false}
                onChange={event => setLayout({ ...layout, previewRoutes: event.target.checked })} />
                Load maps on recent workout cards</label>
              <p>Reads the GPS track and workout measurements for recent cards when you visit this view.</p>
              <label><input type="checkbox" checked={layout.workoutStreets ?? false}
                onChange={event => setLayout({ ...layout, workoutStreets: event.target.checked })} />
                Show streets on workout maps by default</label>
              <p>Loading streets shares the visible map area, your IP address and this site's origin with OpenStreetMap.</p>
            </>}
          </div>
          {shared('workoutCount') && !data.endurainUrl && !data.strava && (
            <details className="widget-settings">
              <summary>Find workouts on Endurain</summary>
              <label className="endurain-address">Endurain web address (optional)
                <input inputMode="url" placeholder="https://fitness.example.org" autoComplete="off" spellCheck={false}
                  maxLength={512} value={layout.endurainBaseUrl ?? ''}
                  onChange={event => setLayout({ ...layout, endurainBaseUrl: event.target.value })} />
              </label>
              <p>Show a shortcut to that day’s activities. For automatic matching and charts, connect an API key under Account → Profile.</p>
            </details>
          )}
          <details className="widget-settings">
            <summary>Primary goal, activity hours &amp; measurements</summary>
            <div className="widget-fields">
              <label>Primary goal
                <select value={layout.primary} onChange={e => {
                  const next = goals.find(g => g.metric === e.target.value)!;
                  setLayout({ ...layout, primary: next.metric, target: next.value });
                }}>
                  {goals.map(g => <option key={g.metric} value={g.metric} disabled={!shared(g.metric)}>{metrics[g.metric].label}</option>)}
                </select>
              </label>
              <label>Daily target ({goal.unit})
                {/* Only edits convert back to meters; changing units just refreshes the displayed value. */}
                <input key={`${layout.primary}:${goal.unit}`} type="number" required min={goal.min} max={goal.max}
                  step={goal.step} defaultValue={goal.value || ''}
                  onChange={e => setLayout({ ...layout, target: goal.toTarget(Number(e.target.value)) })} />
              </label>
              <label>Active hours from
                <select value={layout.firstHour} onChange={e => setLayout({ ...layout, firstHour: Number(e.target.value) })}>
                  {Array.from({ length: layout.lastHour }, (_, i) => <option key={i} value={i}>{i}:00</option>)}
                </select>
              </label>
              <label>Until
                <select value={layout.lastHour} onChange={e => setLayout({ ...layout, lastHour: Number(e.target.value) })}>
                  {Array.from({ length: 24 - layout.firstHour }, (_, i) => layout.firstHour + i + 1)
                    .map(hour => <option key={hour} value={hour}>{hour}:00</option>)}
                </select>
              </label>
              <label>Nightly sleep goal (minutes)
                <input type="number" required min={1} max={1440} value={layout.sleepTarget || ''}
                  onChange={e => setLayout({ ...layout, sleepTarget: Number(e.target.value) })} />
              </label>
              <label>Weekly cardio goal (optional)
                <input type="number" min={1} max={100000} placeholder="Four-week baseline" value={layout.weeklyCardioTarget ?? ''}
                  onChange={e => setLayout({ ...layout, weeklyCardioTarget: e.target.value ? Number(e.target.value) : null })} />
              </label>
              <label>Food goal (kcal, optional)
                <input type="number" min={1} max={100000} value={layout.foodTarget ?? ''}
                  onChange={e => setLayout({ ...layout, foodTarget: e.target.value ? Number(e.target.value) : null })} />
              </label>
              <label>Height for BMI (cm, optional)
                <input type="number" min={1} max={300} step="0.1" placeholder="From Google" value={layout.heightCm ?? ''}
                  onChange={e => setLayout({ ...layout, heightCm: e.target.value ? Number(e.target.value) : null })} />
              </label>
            </div>
          </details>
          <div className="widget-columns">
            <div>
              <h3>Key metrics · {selected.length}</h3>
              <ol className="widget-order">
                {selected.map((key, index) => (
                  <li key={key}>
                    <span>{metrics[key].label}</span>
                    <Button size="small" appearance="subtle" icon={<ArrowUp20Regular />}
                      aria-label={`Move ${metrics[key].label} up`} disabled={index === 0} onClick={() => move(index, -1)} />
                    <Button size="small" appearance="subtle" icon={<ArrowDown20Regular />}
                      aria-label={`Move ${metrics[key].label} down`} disabled={index === selected.length - 1} onClick={() => move(index, 1)} />
                    <Button size="small" appearance="subtle" icon={<Dismiss20Regular />}
                      aria-label={`Remove ${metrics[key].label}`} onClick={() => toggle(key)} />
                  </li>
                ))}
              </ol>
              {!selected.length && <p>Choose at least one metric.</p>}
              <Button appearance="transparent" onClick={() => setSelected(panelKeys(section, { ...data, layout: null }))}>Restore default metrics</Button>
            </div>
            <div>
              <input type="search" aria-label="Search all metrics" placeholder="Search all metrics" value={query}
                onChange={event => setQuery(event.target.value)} />
              <div className="widget-list">
                {matches.map(key => (
                  <label key={key}>
                    <input type="checkbox" checked={selected.includes(key)} onChange={() => toggle(key)} />
                    <span>{metrics[key].label}
                      {isBodyMetric(key) || key === 'bmi' ? <small>Withings or Google Health</small>
                        : isWithingsMetric(key) ? <small>Withings or manual</small>
                        : metrics[key].grant === 'withings' ? <small>{shared(key) ? 'Withings' : 'Connect Withings in Profile'}</small>
                        : metrics[key].grant === 'android' ? <small>Manual · From Android</small>
                        : !shared(key) && <small>Needs {permissions[missingGrant(key, data.grants)!].name} access</small>}
                    </span>
                  </label>
                ))}
                {!matches.length && <p>No matching metrics</p>}
              </div>
            </div>
          </div>
          {error && <p role="alert" className="error-text">{error}</p>}
        </DialogContent>
        <DialogActions>
          <Button onClick={close} disabled={saving}>Cancel</Button>
          <Button type="submit" appearance="primary" disabled={saving || !selected.length}>{saving ? 'Saving…' : 'Save dashboard'}</Button>
        </DialogActions>
      </DialogBody>
    </form>
  );
}
