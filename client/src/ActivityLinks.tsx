import { useState, type FormEvent } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { Link20Regular, Open16Regular } from '@fluentui/react-icons';
import { errorText } from './api.ts';
import { activityLinks, type WorkoutEntry, type WorkoutLinks } from './exercise.ts';
import { dateLabel } from './health.ts';

interface LinkProps {
  workout: WorkoutEntry;
  endurainBase?: string | null;
  links?: WorkoutLinks;
  matched?: WorkoutLinks;
  preview: boolean;
  save: (id: string, links: WorkoutLinks) => Promise<void>;
}

export function ActivityLinks({ workout: { id, date }, endurainBase, links, matched, preview, save }: LinkProps) {
  const strava = links?.strava ?? matched?.strava;
  const endurain = links?.endurain ?? matched?.endurain;
  const [open, setOpen] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || !id) return;
    const form = new FormData(event.currentTarget);
    setSaving(true);
    setError(null);
    try {
      await save(id, activityLinks(String(form.get('strava')), String(form.get('endurain'))));
      setOpen(false);
    } catch (cause) {
      setError(errorText(cause));
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="workout-links">
      {strava && <a href={strava} target="_blank" rel="noopener noreferrer">View on Strava <Open16Regular /></a>}
      {endurain ? (
        <a href={endurain} target="_blank" rel="noopener noreferrer">View on Endurain <Open16Regular /></a>
      ) : endurainBase && (
        <a href={`${endurainBase}/activities?startDate=${date}&endDate=${date}`} target="_blank" rel="noopener noreferrer">
          Find {dateLabel(date)} on Endurain <Open16Regular />
        </a>
      )}
      {id && (
        <button type="button" onClick={() => { setError(null); setOpen(true); }}>
          <Link20Regular />{links ? 'Edit links' : matched ? 'Override links' : 'Link Strava or Endurain'}
        </button>
      )}
      <Dialog open={open} onOpenChange={(_, state) => { if (!saving) setOpen(state.open); }}>
        <DialogSurface className="connection-panel activity-link-editor">
          <form onSubmit={submit} autoComplete="off">
            <DialogBody>
              <DialogTitle>Link this workout</DialogTitle>
              <DialogContent className="panel-content">
                <p>Paste the matching activity from your browser. A saved link takes priority over automatic matching.
                  This never uploads your workout.</p>
                <label>Strava activity URL or ID
                  <input name="strava" defaultValue={links?.strava ?? ''} maxLength={1024} spellCheck={false}
                    placeholder="https://www.strava.com/activities/123" />
                </label>
                <label>Endurain activity URL
                  <input name="endurain" defaultValue={links?.endurain ?? ''} maxLength={512} spellCheck={false}
                    placeholder="https://fitness.example.org/activity/…" />
                </label>
                <p>Clear a field to remove that link. {preview ? 'Preview edits are temporary.' : 'Links are encrypted with your account data.'}</p>
                {error && <p className="error-text" role="alert">{error}</p>}
              </DialogContent>
              <DialogActions>
                <Button onClick={() => setOpen(false)} disabled={saving}>Cancel</Button>
                <Button type="submit" appearance="primary" disabled={saving}>{saving ? 'Saving…' : 'Save links'}</Button>
              </DialogActions>
            </DialogBody>
          </form>
        </DialogSurface>
      </Dialog>
    </div>
  );
}
