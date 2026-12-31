export interface WorkoutSplit {
  activeSeconds?: number | null;
  elapsedSeconds?: number | null;
  distanceMeters?: number | null;
  paceSecondsPerKm?: number | null;
  averageBpm?: number | null;
}

export interface Workout extends WorkoutSplit {
  type: string;
  startMinute: number;
  isRun: boolean;
  calories?: number | null;
  steps?: number | null;
  elevationGainMeters?: number | null;
  speedKph?: number | null;
  cadence?: number | null;
  strideMeters?: number | null;
  lightSeconds?: number | null;
  moderateSeconds?: number | null;
  vigorousSeconds?: number | null;
  peakSeconds?: number | null;
  activeZoneMinutes?: number | null;
  runVo2Max?: number | null;
  swimLengths?: number | null;
  groundContactMs?: number | null;
  verticalOscillationCm?: number | null;
  splits?: WorkoutSplit[] | null;
}

export interface ExerciseDetails {
  workouts?: Workout[] | null;
}

export type WorkoutEntry = Workout & { date: string };

export function workoutsThrough(days: (ExerciseDetails & { date: string })[], date: string): WorkoutEntry[] {
  return days.filter(day => day.date <= date)
    .flatMap(day => (day.workouts ?? []).map(workout => ({ ...workout, date: day.date })))
    .sort((a, b) => b.date.localeCompare(a.date) || b.startMinute - a.startMinute);
}

export function calendarMonth(month: string) {
  const first = new Date(`${month}-01T00:00:00Z`);
  const offset = (first.getUTCDay() + 6) % 7;
  first.setUTCMonth(first.getUTCMonth() + 1, 0);
  const dates = Array.from({ length: first.getUTCDate() }, (_, i) => `${month}-${String(i + 1).padStart(2, '0')}`);
  return { offset, dates };
}

export function workoutPace(workout: WorkoutSplit & Pick<Workout, 'speedKph'>) {
  const { paceSecondsPerKm, speedKph, distanceMeters, activeSeconds, elapsedSeconds } = workout;
  if (paceSecondsPerKm && paceSecondsPerKm > 0) return paceSecondsPerKm;
  if (speedKph && speedKph > 0) return 3600 / speedKph;
  const seconds = activeSeconds ?? elapsedSeconds;
  return distanceMeters && distanceMeters > 0 && seconds && seconds > 0 ? seconds * 1000 / distanceMeters : null;
}

export function clockLabel(seconds: number) {
  const rounded = Math.round(seconds);
  return `${Math.floor(rounded / 60)}:${String(rounded % 60).padStart(2, '0')}`;
}

function sum(workouts: Workout[], value: (w: Workout) => number | null | undefined) {
  let total: number | null = null;
  for (const workout of workouts) {
    const n = value(workout);
    if (n != null) total = (total ?? 0) + n;
  }
  return total;
}

function minutes(workouts: Workout[]) {
  const seconds = sum(workouts, w => w.activeSeconds ?? w.elapsedSeconds);
  return seconds == null ? null : seconds / 60;
}

function totals(workouts: Workout[]) {
  const runs = workouts.filter(w => w.isRun);
  return {
    workoutCount: workouts.length || null,
    workoutMinutes: minutes(workouts),
    workoutDistanceMeters: sum(workouts, w => w.distanceMeters),
    workoutCalories: sum(workouts, w => w.calories),
    runningDistanceMeters: sum(runs, w => w.distanceMeters),
    runningMinutes: minutes(runs),
  };
}

export function exerciseWeek(history: WorkoutEntry[], dates: string[]) {
  const week = history.filter(w => dates.includes(w.date));
  const days = dates.map(date => {
    const workouts = week.filter(w => w.date === date);
    return { date, count: workouts.length, minutes: minutes(workouts) };
  });
  const runs = week.filter(w => w.isRun);
  // Weight by distance, pairing readings within each run so a missing time never lowers the average pace.
  let meters = 0;
  let weightedPace = 0;
  for (const run of runs) {
    const pace = workoutPace(run);
    if (run.distanceMeters && pace != null) {
      meters += run.distanceMeters;
      weightedPace += pace * run.distanceMeters;
    }
  }
  return {
    ...totals(week), days, exerciseDays: days.filter(day => day.count > 0).length,
    includesElapsed: week.some(w => w.activeSeconds == null && w.elapsedSeconds != null),
    runCount: runs.length,
    runningPace: meters ? weightedPace / meters : runs.length === 1 ? workoutPace(runs[0]!) : null,
  };
}

export function sampleExercise(date: string, index: number) {
  const weekday = new Date(`${date}T00:00:00Z`).getUTCDay();
  const workouts: Workout[] = [];
  const variation = index % 7;
  if (weekday === 2 || weekday === 6) {
    const trail = weekday === 6;
    const splits = Array.from({ length: (trail ? 6 : 4) + index % 3 }, (_, lap) => ({
      distanceMeters: 1000, activeSeconds: (trail ? 355 : 310) + (index + lap * 13) % 35,
      averageBpm: 133 + lap * 3 + variation,
    }));
    const activeSeconds = splits.reduce((total, lap) => total + lap.activeSeconds, 0);
    workouts.push({
      type: trail ? 'TRAIL_RUN' : 'RUNNING', isRun: true, startMinute: 401 + variation * 5,
      activeSeconds, elapsedSeconds: activeSeconds + 86, distanceMeters: 1000 * splits.length,
      paceSecondsPerKm: activeSeconds / splits.length, calories: splits.length * 61,
      steps: splits.length * 918, elevationGainMeters: (trail ? 122 : 16) + variation,
      cadence: 163 + variation, strideMeters: 1.09, averageBpm: 141 + variation, splits,
      groundContactMs: 240 + variation, verticalOscillationCm: 8.3, runVo2Max: 41,
      lightSeconds: 120, moderateSeconds: 540, vigorousSeconds: activeSeconds - 780, peakSeconds: 120,
    });
  } else if (weekday === 4) {
    workouts.push({
      type: 'BIKING', isRun: false, startMinute: 1025 + variation, activeSeconds: 2700, elapsedSeconds: 2850,
      distanceMeters: 14400, speedKph: 19.2, calories: 351, averageBpm: 127 + variation, elevationGainMeters: 84,
    });
  } else if (weekday === 1 || weekday === 5) {
    if (weekday === 5) workouts.push({
      type: 'STRENGTH_TRAINING', isRun: false, startMinute: 1065, activeSeconds: 1980 + 60 * variation,
      calories: 198 + variation, averageBpm: 118,
    });
    workouts.push({
      type: 'WALKING', isRun: false, startMinute: 492 + variation, activeSeconds: 1320 + variation * 60,
      distanceMeters: 1740 + variation * 75, steps: 2170 + variation * 95, calories: 106, averageBpm: 98,
    });
  }
  return { ...totals(workouts), workouts: workouts.length ? workouts : null };
}
