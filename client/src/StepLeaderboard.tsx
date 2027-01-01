import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle } from '@fluentui/react-components';
import { ArrowSync20Regular, LockClosed16Regular } from '@fluentui/react-icons';
import { errorText, type Api } from './api.ts';
import { dateLabel, reading, type HealthData } from './health.ts';
import { useNavigation } from './navigation.tsx';
import { boardChange, boardRows, localLeaderboard, type BoardChange, type Leaderboard } from './leaderboard.ts';
import './leaderboard.css';

const periods = [['week', 'This week'], ['lastWeek', 'Last week'], ['last7', 'Past 7 days']] as const;
const actions = { create: 'Create board', join: 'Join board', invite: 'Invite code', rename: 'Rename', leave: 'Leave board' };
type Panel = BoardChange['action'] | 'invite';

function BoardDialog({ panel, api, board, close, saved }: {
  panel: Panel; api: Api; board: Leaderboard; close: () => void; saved: (board: Leaderboard) => void;
}) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState('');
  const sharing = panel === 'create' || panel === 'join';

  async function copy() {
    if (!board.code) return;
    try {
      await navigator.clipboard.writeText(board.code);
      setNotice('Invite code copied.');
    } catch {
      setNotice('Couldn’t copy automatically. Select the code and copy it manually.');
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || panel === 'invite') return;
    const form = new FormData(event.currentTarget);
    if (sharing && !form.has('share')) {
      setError('Confirm what you want to share with board members.');
      return;
    }
    setError(null);
    setSaving(true);
    try {
      const change = boardChange(panel, String(form.get('nickname') ?? ''), String(form.get('code') ?? ''));
      saved(await api.updateLeaderboard(change));
    } catch (cause) {
      setError(errorText(cause));
    } finally {
      setSaving(false);
    }
  }

  return (
    <Dialog open onOpenChange={(_, state) => { if (!state.open && !saving) close(); }}>
      <DialogSurface className="connection-panel board-dialog">
        <form method="post" autoComplete="off" onSubmit={submit}>
          <DialogBody>
            <DialogTitle>{panel === 'rename' ? 'Change nickname' : actions[panel]}</DialogTitle>
            <DialogContent className="panel-content">
              {panel === 'invite' && (
                <>
                  <p>Send this code privately to friends. Each person signs in to this dashboard, grants Activity access and chooses Today → Join board.</p>
                  <input aria-label="Invite code" value={board.code ?? ''} readOnly onFocus={event => event.target.select()} />
                  <output>{notice}</output>
                </>
              )}
              {panel === 'leave' && (
                <p>Stop sharing your nickname and steps with this board? You’ll need an active invite code to rejoin.</p>
              )}
              {(sharing || panel === 'rename') && (
                <label>Nickname
                  <input name="nickname" required maxLength={32} defaultValue={board.name ?? ''} spellCheck={false}
                    placeholder="1–32 characters, not an email" />
                </label>
              )}
              {panel === 'join' && (
                <label>Invite code
                  <input name="code" required autoCapitalize="none" spellCheck={false} placeholder="24-character code" />
                </label>
              )}
              {sharing && (
                <>
                  <p>This board is separate from Google Health friends. Anyone on this dashboard with the invite code can join. Your email stays private.
                    Leave the board at any time to stop sharing.</p>
                  <label className="board-consent">
                    <input name="share" type="checkbox" required />
                    Share my nickname, step totals and number of days recorded for this week, last week and
                    the past 7 days with members of this board.
                  </label>
                </>
              )}
              {error && <p className="error-text" role="alert">{error}</p>}
            </DialogContent>
            <DialogActions>
              <Button type="button" onClick={close} disabled={saving}>{panel === 'invite' ? 'Done' : 'Cancel'}</Button>
              {panel === 'invite' ? <Button type="button" appearance="primary" onClick={copy}>Copy code</Button> : (
                <Button type="submit" appearance="primary" disabled={saving} className={panel === 'leave' ? 'delete-button' : undefined}>
                  {saving ? 'Saving…' : panel === 'rename' ? 'Save nickname' : actions[panel]}
                </Button>
              )}
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}

export function StepLeaderboard({ api, data }: { api?: Api; data: HealthData }) {
  const heading = useId();
  const { route, navigate, close } = useNavigation();
  const period = route.leaderboard ?? 'week';
  const [expanded, setExpanded] = useState(false);
  const closePanel = () => close({ panel: undefined });
  const [loaded, setLoaded] = useState<Leaderboard>();
  const [refresh, setRefresh] = useState(0);
  const [loading, setLoading] = useState(!!api);
  const [error, setError] = useState<string | null>(null);
  const request = useRef<AbortController | null>(null);

  useEffect(() => {
    if (!api) return;
    const controller = new AbortController();
    request.current = controller;
    api.stepLeaderboard(controller.signal).then(board => {
      if (controller.signal.aborted) return;
      setLoaded(board);
      setError(null);
    }).catch(cause => {
      if (controller.signal.aborted) return;
      setLoaded(undefined);
      setError(errorText(cause));
    }).finally(() => {
      if (!controller.signal.aborted) setLoading(false);
    });
    return () => controller.abort();
  }, [api, data.days, data.today, refresh]);

  function reload() {
    setLoading(true);
    setError(null);
    setRefresh(refresh + 1);
  }

  function saved(next: Leaderboard) {
    // A sync may have started a refresh while the change was being saved.
    request.current?.abort();
    setLoaded(next);
    setLoading(false);
    setExpanded(false);
    setError(null);
    closePanel();
  }

  const board = api && loaded ? loaded : localLeaderboard(data, !api);
  const range = board[period];
  const count = range.rows.length;
  const controls: Panel[] = board.code ? ['invite', 'rename', 'leave'] : ['create', 'join'];
  const panel = controls.find(action => route.panel === `board-${action}`);
  const status = !api ? 'Preview · Fictional ranks' : loading ? 'Refreshing…' : !loaded ? 'Your readings'
    : !board.code ? 'Only you · Not shared' : `${count} ${count === 1 ? 'member' : 'members'} · Private`;

  return (
    <section className="step-leaderboard" aria-labelledby={heading}>
      <div className="board-head">
        <h2 id={heading}>Step leaderboard</h2>
        {api && <Button appearance="subtle" icon={<ArrowSync20Regular />} aria-label="Refresh leaderboard"
          title="Refresh leaderboard" disabled={loading} onClick={reload} />}
      </div>
      <fieldset className="range-switch" aria-label="Leaderboard period">
        {periods.map(([key, label]) => (
          <button key={key} type="button" aria-pressed={period === key}
            onClick={() => { navigate({ leaderboard: key }); setExpanded(false); }}>{label}</button>
        ))}
      </fieldset>
      <div className="board-meta" aria-live="polite">
        <span>{dateLabel(range.from)}{range.from !== range.through && ` – ${dateLabel(range.through)}`}</span>
        <span>{api && loaded && !loading && <LockClosed16Regular />}{status}</span>
      </div>
      <table id={`${heading}-ranks`} aria-label="Step rankings">
        <thead><tr><th scope="col">Rank</th><th scope="col">Member</th><th scope="col">Steps</th></tr></thead>
        <tbody>
          {boardRows(range, expanded).map(row => (
            <tr key={row.name} data-you={row.you}>
              <td aria-label={row.rank == null ? 'Unranked' : undefined}>{row.rank ?? '—'}{row.tied && <small>Tied</small>}</td>
              <th scope="row">
                <bdi>{row.name}</bdi>{row.you && board.name && ' (you)'}
                <small>{row.coverage}</small>
              </th>
              <td>{row.steps == null ? '—' : reading('steps', row.steps)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {!count && <p>No step readings yet for this period.</p>}
      {count > 3 && <button type="button" className="board-more" aria-expanded={expanded} aria-controls={`${heading}-ranks`}
        onClick={() => setExpanded(!expanded)}>{expanded ? 'Show fewer' : `Show all ${count} members`}</button>}
      {api && error && <p className="error-text" role="alert">Couldn’t refresh the board. {error}</p>}
      {api && loaded && !board.code && <p>Google Health doesn’t share your friends list with this dashboard. Create or join a board here to compare steps.</p>}
      {api && loaded && (
        <div className="board-actions">
          {controls.map(action => <button key={action} type="button" disabled={loading} aria-haspopup="dialog"
            onClick={() => navigate({ panel: `board-${action}` }, { modal: true })}>{actions[action]}</button>)}
          {panel && <BoardDialog panel={panel} api={api} board={loaded} close={closePanel} saved={saved} />}
        </div>
      )}
    </section>
  );
}
