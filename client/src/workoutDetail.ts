import { errorText, type Api } from './api.ts';
import {
  workoutSource, type EndurainActivity, type Workout, type WorkoutLinks, type WorkoutSample, type WorkoutTelemetry,
} from './exercise.ts';
import { routeSegments } from './routeMap.ts';

export interface WorkoutDetail extends WorkoutTelemetry {
  endurain?: EndurainActivity;
  notice?: string;
  googleFallback?: boolean;
}

export function hasEndurainDetail(workout: Workout, connected: boolean, saved?: WorkoutLinks) {
  const source = workoutSource(workout);
  // Only older dashboards need a live match attempt for a workout with no source metadata.
  return source === 'endurain' || (!saved?.separate && (source === 'both' ||
    (source === 'google' && workout.source == null && connected)));
}

export async function loadWorkoutDetail(api: Api, id: string, endurain: boolean, signal: AbortSignal): Promise<WorkoutDetail> {
  signal.throwIfAborted();
  const source = workoutSource({ id });
  if (source === 'strava') return { segments: [], samples: [] };
  const standalone = source === 'endurain';
  let notice: string | undefined;
  let summary: EndurainActivity | undefined;
  if (standalone || endurain) {
    try {
      const activity = await api.endurainActivity(id, signal);
      signal.throwIfAborted();
      if (activity && (standalone || activity.samples.length)) return {
        endurain: activity, samples: activity.samples, maxBpm: activity.maxBpm,
        segments: routeSegments(activity.samples),
      };
      if (standalone) return { segments: [], samples: [], notice: 'This Endurain activity is unavailable. Showing the saved summary.' };
      summary = activity ?? undefined;
      notice = activity ? 'Endurain matched this activity but returned no samples. Charts use Google Health.'
        : 'No unique match in Endurain. Save a direct link to choose an activity.';
    } catch (cause) {
      signal.throwIfAborted();
      notice = errorText(cause);
      if (standalone) return { segments: [], samples: [], notice };
    }
  }
  signal.throwIfAborted();
  try {
    const google = await api.workoutTelemetry(id, signal);
    return {
      ...google, endurain: summary, googleFallback: !!summary, maxBpm: summary?.maxBpm ?? google.maxBpm,
      notice: [notice, google.warning].filter(Boolean).join(' '),
    };
  } catch (cause) {
    signal.throwIfAborted();
    return {
      segments: [], samples: [], endurain: summary, maxBpm: summary?.maxBpm,
      notice: [notice, errorText(cause)].filter(Boolean).join(' '),
    };
  }
}

export function sampleWorkoutDetail(w: Workout): WorkoutDetail {
  const elapsed = w.elapsedSeconds ?? w.activeSeconds ?? 0;
  const distance = w.distanceMeters;
  const outdoor = w.hasGps && distance != null;
  const loops = w.isRun ? 3 : w.type === 'BIKING' ? 5 : 2;
  const samples: WorkoutSample[] = Array.from({ length: 151 }, (_, i) => {
    const fraction = i / 150;
    const turn = 2 * Math.PI * fraction;
    const radius = (distance ?? 0) / 700000;
    return {
      seconds: elapsed * fraction,
      bpm: w.averageBpm != null ? Math.round(w.averageBpm + 9 * Math.sin(i / 13) - 6 * Math.cos(i / 4)) : null,
      cadence: w.cadence != null ? Math.round(w.cadence + 5 * Math.sin(i / 6)) : null,
      ...(outdoor && elapsed > 0 && {
        distanceMeters: distance * fraction,
        speedMps: distance / elapsed * (1 + .14 * Math.sin(turn * 4)),
        elevationMeters: 58 + Math.cos(turn * 3) * 5 + Math.sin(turn) * 15,
        latitude: 40.776 - radius * (Math.cos(turn) + .12 * Math.sin(loops * turn)),
        longitude: -73.969 + radius * (Math.sin(turn) - .6 * Math.cos(turn) + .16 * Math.cos((loops + 1) * turn)),
      }),
    };
  });
  return { samples, maxBpm: w.averageBpm == null ? null : Math.max(...samples.map(row => row.bpm!)), segments: routeSegments(samples) };
}
