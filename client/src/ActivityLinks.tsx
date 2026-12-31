import { useId, useMemo, useState, type FormEvent } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { Link20Regular, Open16Regular } from '@fluentui/react-icons';
import { errorText } from './api.ts';
import { activityLinks, nearbyEndurain, workoutSource, type WorkoutEntry, type WorkoutLinks } from './exercise.ts';
import { dateLabel, type Day } from './health.ts';
import { workoutClock } from './workoutCharts.ts';
import { elapsedLabel, workoutDistance, workoutTitle } from './workoutFormat.ts';

interface LinkProps {
  workout: WorkoutEntry;
  days: Day[];
  miles: boolean;
  endurainBase?: string | null;
  links?: WorkoutLinks;
  shortcuts: WorkoutLinks;
  preview: boolean;
  save: (id: string, links: WorkoutLinks) => Promise<void>;
}

export function ActivityShortcuts({ links: { strava, endurain }, compactLabel }: { links: WorkoutLinks; compactLabel?: string }) {
  return (
    <>
      {strava && <a href={strava} target="_blank" rel="noopener noreferrer"
        aria-label={compactLabel && `View on Strava: ${compactLabel}`}>
        {!compactLabel && 'View on '}Strava <Open16Regular />
      </a>}
      {endurain && <a href={endurain} target="_blank" rel="noopener noreferrer"
        aria-label={compactLabel && `View on Endurain: ${compactLabel}`}>
        {!compactLabel && 'View on '}Endurain <Open16Regular />
      </a>}
    </>
  );
}

function LinkEditor({ workout, days, miles, links, shortcuts, preview, save }: LinkProps) {
  const { id } = workout;
  const separateHint = useId();
  const [open, setOpen] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [draft, setDraft] = useState({ strava: '', endurain: '', separate: false });
  const nearby = useMemo(() => open ? nearbyEndurain(days, workout) : [], [days, open, workout]);

  function edit() {
    setDraft({ strava: links?.strava ?? '', endurain: links?.endurain ?? '', separate: !!links?.separate });
    setError(null);
    setOpen(true);
  }

  function selectActivity(url: string) {
    const choice = nearby.find(row => row.endurain === url);
    setDraft({ strava: choice?.strava ?? '', endurain: choice?.endurain ?? '', separate: false });
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || !id) return;
    setSaving(true);
    setError(null);
    try {
      await save(id, activityLinks(draft.strava, draft.endurain, draft.separate));
      setOpen(false);
    } catch (cause) {
      setError(errorText(cause));
    } finally {
      setSaving(false);
    }
  }

  return (
    <>
      <button type="button" aria-haspopup="dialog" onClick={edit}>
        <Link20Regular />{links ? 'Edit links' : shortcuts.endurain ? 'Override links' : 'Link Strava or Endurain'}
      </button>
      <Dialog open={open} onOpenChange={(_, state) => { if (!saving) setOpen(state.open); }}>
        <DialogSurface className="connection-panel activity-link-editor">
          <form onSubmit={submit} autoComplete="off">
            <DialogBody>
              <DialogTitle>Link this workout</DialogTitle>
              <DialogContent className="panel-content">
                <p><strong>{workoutTitle(workout)} · {dateLabel(workout.date)} · {workoutClock(workout.startMinute)}</strong><br />
                  {nearby.length > 0 ? 'Choose a nearby activity or paste a link.' : 'Paste a link to the matching activity.'}
                  {' '}Saved links override automatic matches. This never uploads your workout.</p>
                {nearby.length > 0 && (
                  <label>Nearby Endurain activity
                    <select disabled={saving} value={nearby.find(row => row.endurain === draft.endurain)?.endurain ?? ''}
                      onChange={event => selectActivity(event.currentTarget.value)}>
                      <option value="">Choose an unmatched activity</option>
                      {nearby.map(({ workout: w, date, endurain }) => (
                        <option key={endurain} value={endurain}>{[
                          dateLabel(date), workoutClock(w.startMinute), w.endurainName ?? workoutTitle(w),
                          workoutDistance(w.distanceMeters, miles), elapsedLabel(w.activeSeconds ?? w.elapsedSeconds),
                        ].filter(Boolean).join(' · ')}</option>
                      ))}
                    </select>
                  </label>
                )}
                <label>Strava activity URL or ID
                  <input name="strava" value={draft.strava} maxLength={1024} spellCheck={false} disabled={saving}
                    onChange={event => setDraft({ ...draft, strava: event.currentTarget.value })}
                    placeholder="https://www.strava.com/activities/123" />
                </label>
                <label>Endurain activity URL
                  <input name="endurain" value={draft.endurain} maxLength={512} spellCheck={false} disabled={saving}
                    onChange={event => setDraft({ ...draft, endurain: event.currentTarget.value })}
                    placeholder="https://fitness.example.org/activity/…" />
                </label>
                <div>
                  <label className="activity-separate">
                    <input type="checkbox" name="separate" checked={draft.separate} disabled={saving} aria-describedby={separateHint}
                      onChange={event => setDraft({ ...draft, separate: event.currentTarget.checked })} />
                    Keep separate
                  </label>
                  <p id={separateHint}>Don’t match this Google workout to Endurain. Saved links remain shortcuts.
                    Uncheck and save to allow matching again.</p>
                </div>
                <p>Clear a field to remove that link. {preview ? 'Preview edits are temporary.' : 'Links are encrypted with your account data.'}</p>
                {error && <p className="error-text" role="alert">{error}</p>}
              </DialogContent>
              <DialogActions>
                <Button type="button" onClick={() => setOpen(false)} disabled={saving}>Cancel</Button>
                <Button type="submit" appearance="primary" disabled={saving}>{saving ? 'Saving…' : 'Save links'}</Button>
              </DialogActions>
            </DialogBody>
          </form>
        </DialogSurface>
      </Dialog>
    </>
  );
}

export function ActivityLinks(props: LinkProps) {
  const { workout, endurainBase, shortcuts } = props;
  const { date, id } = workout;
  const editable = id && workoutSource(workout) !== 'endurain';
  if (!editable && !shortcuts.strava && !shortcuts.endurain && !endurainBase) return null;
  return (
    <div className="workout-links">
      <ActivityShortcuts links={shortcuts} />
      {!shortcuts.endurain && endurainBase && (
        <a href={`${endurainBase}/activities?startDate=${date}&endDate=${date}`} target="_blank" rel="noopener noreferrer">
          Find {dateLabel(date)} on Endurain <Open16Regular />
        </a>
      )}
      {editable && <LinkEditor {...props} />}
    </div>
  );
}
