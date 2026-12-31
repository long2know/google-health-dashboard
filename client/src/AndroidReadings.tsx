import { useState, type FormEvent } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { Phone20Regular } from '@fluentui/react-icons';
import { errorText } from './api.ts';
import { offsetDate, scoreBand } from './dashboard.ts';
import { androidMetrics, dateLabel, kgPerPound, reading, type AndroidKey, type AndroidReadings, type Day } from './health.ts';

const groups: [string, AndroidKey[]][] = [
  ['Recovery & sleep', ['readiness', 'sleepScore', 'sleepNeedMinutes', 'sleepDebtMinutes']],
  ['Fitness', ['cardioLoad', 'workoutLoad', 'weeklyLoadMin', 'weeklyLoadMax', 'cyclingCadence']],
  ['Health', ['bodyResponses', 'systolic', 'diastolic', 'waistCm', 'bodyWaterKg', 'boneMassKg']],
  ['Withings app · not synced', ['heartAge', 'cardioEfficiency', 'cardioResponsiveness']],
];
const keys = Object.keys(androidMetrics) as AndroidKey[];
const massInput = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2, useGrouping: false });

interface Props {
  open: boolean;
  setOpen: (open: boolean) => void;
  days: Day[];
  date: string;
  imperial?: boolean;
  preview: boolean;
  save: (entry: AndroidReadings) => Promise<void>;
  explore: (key: AndroidKey) => void;
}

export function PhoneReadings({ days, date, imperial, preview, save, explore, open, setOpen }: Props) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const day = days.find(row => row.date === date);
  const entered = keys.filter(key => day?.manual?.[key] != null);
  const weekday = new Date(`${date}T00:00:00Z`).getUTCDay();
  const monday = offsetDate(date, -((weekday + 6) % 7));
  const week = days.filter(row => row.date >= monday && row.date <= date);
  const loads = week.flatMap(row => row.cardioLoad ?? []);
  const target = week.filter(row => row.weeklyLoadMin != null && row.weeklyLoadMax != null).at(-1);

  function field(key: AndroidKey) {
    const { label, unit } = androidMetrics[key];
    const saved = day?.manual?.[key];
    if (unit !== 'kg') return { label, unit, value: saved, step: unit === 'score' ? 'any' : unit === 'cm' ? .1 : 1 };
    const scale = imperial ? kgPerPound : 1;
    const value = saved == null ? undefined : Number(massInput.format(saved / scale));
    return {
      label, unit: imperial ? 'lb' : 'kg', value, step: .01, max: 1000 / scale,
      // Keep the original precision when the displayed mass was not edited.
      toKg: (entered: number) => saved != null && entered === value ? saved : entered * scale,
    };
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const values: AndroidReadings['values'] = {};
    for (const key of keys) {
      const raw = data.get(key);
      if (!raw) continue;
      const value = Number(raw);
      values[key] = field(key).toKg?.(value) ?? value;
    }
    if ((values.systolic == null) !== (values.diastolic == null)) {
      setError('Enter both blood pressure numbers or leave both empty.');
      return;
    }
    if (values.weeklyLoadMin != null && values.weeklyLoadMax != null && values.weeklyLoadMin > values.weeklyLoadMax) {
      setError('Weekly minimum cannot exceed the maximum.');
      return;
    }
    if (values.workoutLoad != null && values.cardioLoad != null && values.workoutLoad > values.cardioLoad) {
      setError('Workout load cannot exceed total cardio load.');
      return;
    }
    setSaving(true);
    try {
      await save({ date, values });
      setOpen(false);
    } catch (cause) {
      setError(errorText(cause));
    } finally { setSaving(false); }
  }

  return (
    <section className="phone-values">
      <div className="metric-head">
        <h2><Phone20Regular /> From Android</h2>
        <Button onClick={() => { setError(null); setOpen(true); }}>{entered.length ? 'Edit values' : 'Add values'}</Button>
      </div>
      <p>Optional · Enter your phone’s exact scores for comparison. This does not change the automatic estimates.</p>
      {entered.length > 0 && (
        <div className="phone-cards">
          {entered.map(key => {
            const value = day![key]!;
            const band = scoreBand(key, value);
            return <button type="button" key={key} onClick={() => explore(key)}>
              <span>{androidMetrics[key].label}</span>
              <strong>{reading(key, value, imperial)}</strong>{band && <span>{band}</span>}
            </button>;
          })}
        </div>
      )}
      {loads.length > 0 && <p>Cardio load since Monday: <strong>{loads.reduce((a, b) => a + b, 0).toLocaleString()}</strong>
        {target && ` · Target ${target.weeklyLoadMin}–${target.weeklyLoadMax}`} · {loads.length} of {week.length} days entered</p>}
      {day?.cardioLoad != null && day.workoutLoad != null &&
        <p>Outside workouts: <strong>{(day.cardioLoad - day.workoutLoad).toLocaleString()}</strong> load</p>}
      <Dialog open={open} onOpenChange={(_, d) => { if (!saving) { setError(null); setOpen(d.open); } }}>
        <DialogSurface className="connection-panel setup-panel">
          <form onSubmit={submit}>
            <DialogBody>
              <DialogTitle>From Android · {dateLabel(date)}</DialogTitle>
              <DialogContent className="panel-content">
                <p>Enter only readings shown in your phone app. Blank fields remove previous values for this date.
                  {' '}{preview ? 'Preview edits are temporary.' : 'Saved encrypted on this server, never written to Google.'}</p>
                {groups.map(([label, list]) => (
                  <fieldset className="widget-settings" key={label}>
                    <legend>{label}</legend>
                    <div className="widget-fields">
                      {list.map(key => {
                        const { label, unit, value, step, max } = field(key);
                        const score = key === 'sleepScore' || key === 'readiness' || unit === 'score';
                        return <label key={key}>{label}{score ? ' (0–100)' : unit === 'count' ? '' : ` (${unit === 'time' ? 'min' : unit})`}
                          <input key={unit} name={key} type="number" min={unit === 'mmHg' || unit === 'years' ? 1 : 0}
                            max={score ? 100 : unit === 'years' ? 150 : unit === 'mmHg' ? 500 : key === 'sleepNeedMinutes' ? 1440 :
                              key === 'sleepDebtMinutes' ? 43200 : key.toLowerCase().includes('load') ? 100000 : max ?? 1000}
                            step={step} defaultValue={value ?? ''} />
                        </label>;
                      })}
                    </div>
                  </fieldset>
                ))}
                {error && <p className="error-text" role="alert">{error}</p>}
              </DialogContent>
              <DialogActions>
                <Button onClick={() => { setError(null); setOpen(false); }} disabled={saving}>Cancel</Button>
                <Button type="submit" appearance="primary" disabled={saving}>Save values</Button>
              </DialogActions>
            </DialogBody>
          </form>
        </DialogSurface>
      </Dialog>
    </section>
  );
}
