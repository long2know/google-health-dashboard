import { useEffect, useState } from 'react';
import { Map20Regular } from '@fluentui/react-icons';
import { errorText, type Api } from './api.ts';
import type { Workout, WorkoutRoute } from './exercise.ts';
import { WorkoutMap } from './WorkoutMap.tsx';
import './workoutTools.css';

const sampleRoute: WorkoutRoute = {
  segments: [[
    [40.765, -73.976], [40.766, -73.978], [40.769, -73.978], [40.771, -73.976],
    [40.773, -73.975], [40.774, -73.973], [40.779, -73.969], [40.78, -73.9695],
    [40.783, -73.967], [40.785, -73.966], [40.7855, -73.963], [40.783, -73.961],
    [40.7815, -73.962], [40.778, -73.963], [40.775, -73.967], [40.773, -73.967],
    [40.771, -73.9705], [40.768, -73.971], [40.766, -73.973], [40.765, -73.975],
  ]],
};

interface RouteProps {
  workout: Workout;
  api?: Api;
  shared: boolean;
  reconnect?: () => void;
}

export function RoutePanel({ workout: { id, hasGps }, api, shared, reconnect }: RouteProps) {
  const [open, setOpen] = useState(false);
  if (!id) return <p>Sync now to refresh workout IDs. Some sessions have no Google exercise ID.</p>;
  if (hasGps === false) return <p>No GPS recorded</p>;
  if (!shared) {
    return (
      <div className="route-access">
        <button type="button" onClick={reconnect}><Map20Regular /> Enable maps</button>
        <p>To see a GPS track, reconnect with Workout routes and Activity.</p>
      </div>
    );
  }
  return (
    <div className="route-panel">
      <button type="button" aria-expanded={open} onClick={() => setOpen(!open)}>
        <Map20Regular />{open ? 'Hide route' : hasGps ? 'Show route' : 'Check for route'}
      </button>
      {open && (api ? <GoogleRoute key={id} id={id} api={api} /> : <WorkoutMap segments={sampleRoute.segments} />)}
    </div>
  );
}

function GoogleRoute({ id, api }: { id: string; api: Api }) {
  const [route, setRoute] = useState<WorkoutRoute | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    api.workoutRoute(id, controller.signal)
      .then(result => { if (!controller.signal.aborted) setRoute(result); })
      .catch(cause => { if (!controller.signal.aborted) setError(errorText(cause)); });
    return () => controller.abort();
  }, [api, id]);
  if (error) return <p role="alert" className="error-text">{error}</p>;
  if (!route) return <output>Loading route from Google Health…</output>;
  if (!route.segments.length) return <output>Google Health returned no GPS track for this workout.</output>;
  return <WorkoutMap segments={route.segments} />;
}
