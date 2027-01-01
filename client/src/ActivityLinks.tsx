import { useId, useMemo, useState, type FormEvent } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { Link20Regular, Open16Regular } from '@fluentui/react-icons';
import { errorText } from './api.ts';
import {
  activityLinks, isStandaloneImport, nearbyEndurain, nearbyStrava, workoutSource, workoutSourceLabels,
  type WorkoutEntry, type WorkoutLinks,
} from './exercise.ts';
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

export function ActivityShortcuts({ links: { strava, endurain }, compactLabel, showStravaLabel }: {
  links: WorkoutLinks; compactLabel?: string; showStravaLabel?: boolean;
}) {
  return (
    <>
      {strava && <a href={strava} target="_blank" rel="noopener noreferrer"
        aria-label={compactLabel && `View on Strava: ${compactLabel}`}>
        {(!compactLabel || showStravaLabel) && 'View on '}Strava <Open16Regular />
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
  const nearby = useMemo(() => open ? ([
    { source: 'endurain', choices: nearbyEndurain(days, workout) },
    { source: 'strava', choices: nearbyStrava(days, workout) },
  ] as const).filter(group => group.choices.length) : [], [days, open, workout]);

  function edit() {
    setDraft({ strava: links?.strava ?? '', endurain: links?.endurain ?? '', separate: !!links?.separate });
    setError(null);
    setOpen(true);
  }

  function selectActivity(choice?: WorkoutLinks) {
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
        <Link20Regular />{links ? 'Edit links' : shortcuts.endurain || shortcuts.strava ? 'Override links' : 'Link Strava or Endurain'}
      </button>
      <Dialog open={open} onOpenChange={(_, state) => { if (!saving) setOpen(state.open); }}>
        <DialogSurface className="connection-panel activity-link-editor">
          <form onSubmit={submit} autoComplete="off">
            <DialogBody>
              <DialogTitle>Link this workout</DialogTitle>
              <DialogContent className="panel-content">
                <p><strong>{workout.stravaName ?? workoutTitle(workout)} · {dateLabel(workout.date)} · {workoutClock(workout.startMinute)}</strong><br />
                  {nearby.length > 0 ? 'Choose a nearby activity or paste a link.' : 'Paste a link to the matching activity.'}
                  {' '}Saved links override automatic matches. This never uploads your workout.</p>
                {nearby.map(({ source, choices }) => (
                  <label key={source}>Nearby {workoutSourceLabels[source]} activity
                    <select disabled={saving} value={choices.find(row => row.url === draft[source])?.url ?? ''}
                      onChange={event => selectActivity(choices.find(row => row.url === event.currentTarget.value))}>
                      <option value="">Choose an unmatched activity</option>
                      {choices.map(({ workout: w, date, url }) => (
                        <option key={url} value={url}>{[
                          dateLabel(date), workoutClock(w.startMinute), w.endurainName ?? w.stravaName ?? workoutTitle(w),
                          workoutDistance(w.distanceMeters, miles), elapsedLabel(w.activeSeconds ?? w.elapsedSeconds),
                        ].filter(Boolean).join(' · ')}</option>
                      ))}
                    </select>
                  </label>
                ))}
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
                  <p id={separateHint}>Don’t match this Google workout to Endurain or Strava. Saved links remain shortcuts.
                    Uncheck and save to allow matching again.</p>
                </div>
                <p>Clear a field to remove its saved link. {preview ? 'Preview edits are temporary.' : 'Links are encrypted with your account data.'}</p>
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
  const source = workoutSource(workout);
  const editable = id && !isStandaloneImport(source);
  const lookup = source !== 'strava' && !shortcuts.endurain && endurainBase;
  if (!editable && !shortcuts.strava && !shortcuts.endurain && !lookup) return null;
  return (
    <div className="workout-links">
      <ActivityShortcuts links={shortcuts} />
      {lookup && (
        <a href={`${lookup}/activities?startDate=${date}&endDate=${date}`} target="_blank" rel="noopener noreferrer">
          Find {dateLabel(date)} on Endurain <Open16Regular />
        </a>
      )}
      {editable && <LinkEditor {...props} />}
    </div>
  );
}
