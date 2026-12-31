import { clockLabel, workoutPace, type Workout } from './exercise.ts';

export const mileMeters = 1609.344;

export function workoutDistance(meters?: number | null, miles = false) {
  if (meters == null) return null;
  return miles ? `${(meters / mileMeters).toFixed(2)} mi` : `${(meters / 1000).toFixed(2)} km`;
}

export function paceLabel(secondsPerKm: number | null, miles: boolean) {
  if (secondsPerKm == null) return null;
  return `${clockLabel(secondsPerKm * (miles ? mileMeters / 1000 : 1))} /${miles ? 'mi' : 'km'}`;
}

export function altitudeLabel(meters: number, miles: boolean) {
  return `${Math.round(miles ? meters / .3048 : meters).toLocaleString('en-US')} ${miles ? 'ft' : 'm'}`;
}

export function speedLabel(kph: number, miles: boolean) {
  return `${(miles ? kph * 1000 / mileMeters : kph).toFixed(1)} ${miles ? 'mph' : 'km/h'}`;
}

export function elapsedLabel(seconds: number | null | undefined) {
  if (seconds == null) return null;
  const n = Math.round(seconds);
  return n < 3600 ? clockLabel(n) : `${Math.floor(n / 3600)}:${clockLabel(n % 3600).padStart(5, '0')}`;
}

export function workoutHighlights(workout: Workout, miles: boolean, pulse = workout.endurainAverageBpm ?? workout.averageBpm,
  peak = workout.maxBpm) {
  return [
    ['Distance', workoutDistance(workout.distanceMeters, miles), 'activity'],
    ['Time', elapsedLabel(workout.activeSeconds ?? workout.elapsedSeconds), 'ink'],
    ['Avg pace', paceLabel(workoutPace(workout), miles), 'distance'],
    ['Avg heart rate', pulse == null ? null : `${Math.round(pulse)} bpm`, 'heart'],
    peak != null ? ['Max heart rate', `${Math.round(peak)} bpm`, 'heart']
      : workout.elevationGainMeters != null ? ['Elevation gain', altitudeLabel(workout.elevationGainMeters, miles), 'teal']
      : ['Steps', workout.steps?.toLocaleString('en-US'), 'teal'],
    ['Calories', workout.calories == null ? null : `${Math.round(workout.calories)} kcal`, 'zone'],
  ] as const;
}

export function activityName(type: string) {
  if (type === 'EXERCISE_TYPE_UNSPECIFIED' || type === 'OTHER') return 'Workout';
  if (type === 'HIIT') return type;
  return type.slice(0, 1) + type.slice(1).toLowerCase().replaceAll('_', ' ');
}

export function workoutTitle(workout: Workout) {
  const hour = workout.startMinute / 60;
  const time = hour < 5 ? 'Night' : hour < 12 ? 'Morning' : hour < 17 ? 'Afternoon' : hour < 21 ? 'Evening' : 'Night';
  const names: Record<string, string> = { RUNNING: 'Run', WALKING: 'Walk', BIKING: 'Ride', HIKING: 'Hike', SWIMMING: 'Swim' };
  return `${time} ${names[workout.type] ?? activityName(workout.type)}`;
}
