import { hasMetric, offsetDate, sections } from './dashboard.ts';
import { workoutSources } from './exercise.ts';
import { comparisonSource, metrics, type HealthData, type Metric, type Range, type Section, type TrendSource } from './health.ts';

const profilePanels = ['history', 'privacy', 'setup', 'reconnect', 'disconnect'] as const;
const panels = [...profilePanels, 'customize', 'log',
  'board-create', 'board-join', 'board-invite', 'board-rename', 'board-leave'] as const;

export interface WorkoutSelection {
  all?: boolean;
  month?: string;
  day?: string;
  dayPage?: number;
  period?: string;
  activity?: string;
  source?: string;
  page?: number;
}

export interface DashboardRoute {
  section: Section;
  profile?: boolean;
  preview?: boolean;
  date?: string;
  metric?: Metric;
  range?: Range;
  source?: TrendSource;
  library?: boolean;
  query?: string;
  panel?: typeof panels[number];
  workouts?: WorkoutSelection;
  workout?: string;
  leaderboard?: 'week' | 'lastWeek' | 'last7';
  ring?: Metric;
  highlights?: 'load';
  scan?: string;
  issues?: boolean;
  imports?: boolean;
}

export function trendRoute(metric: Metric, date?: string) {
  return { metric, source: undefined, library: undefined, ...(date && { date }) };
}

// Only normalize against a loaded account (or the preview), never the signed-out shell.
export function routeCorrections(route: DashboardRoute, data: HealthData) {
  const patch: Partial<DashboardRoute> = {};
  const span = data.calendarDays ?? data.historyDays ?? 90;
  if (route.date && (route.date > data.today || route.date < offsetDate(data.today, 1 - span))) patch.date = undefined;
  const { metric, source } = route;
  if (metric && !hasMetric(metric, data.grants, data)) {
    patch.metric = undefined;
    patch.range = undefined;
    patch.source = undefined;
  } else if (metric) {
    if (route.range && route.range > span) patch.range = undefined;
    const compare = comparisonSource(data, metric);
    if (source && source !== 'daily' && (!compare || (source !== 'withings' && source !== compare)))
      patch.source = undefined;
  }
  if (route.workouts && !hasMetric('workoutCount', data.grants, data)) patch.workouts = undefined;
  if (route.scan) {
    const date = route.date ?? data.today;
    const first = offsetDate(date, -30);
    if (!data.withings?.connected || !data.days.some(day => day.date >= first && day.date <= date &&
      day.withings?.some(group => group.at === route.scan && group.details?.segments?.length))) patch.scan = undefined;
  }
  if (route.preview && (route.panel === 'history' || route.panel === 'reconnect' ||
    route.panel === 'disconnect' || route.panel?.startsWith('board-'))) patch.panel = undefined;
  if (route.date && route.date !== data.today || !data.grants.includes('activity')) {
    if (route.leaderboard) patch.leaderboard = undefined;
    if (route.panel?.startsWith('board-')) patch.panel = undefined;
  }
  return Object.keys(patch).length ? patch : undefined;
}

function validDate(value: string | null) {
  if (!value || !/^\d{4}-\d\d-\d\d$/.test(value)) return;
  const day = Date.parse(value);
  if (Number.isFinite(day) && new Date(day).toISOString().slice(0, 10) === value) return value;
}

function page(value: string | null) {
  if (value && /^[1-9]\d{0,5}$/.test(value) && Number(value) > 1) return Number(value);
}

function oneOf<T extends string>(value: string | null, choices: readonly T[]) {
  return choices.find(option => option === value);
}

function metricKey(value: string | null) {
  return value && Object.hasOwn(metrics, value) ? value as Metric : undefined;
}

// Profile is a page, not a dashboard section. Only account dialogs belong to it.
function profileRoute({ panel, imports, issues }: Partial<DashboardRoute>): DashboardRoute {
  const route: DashboardRoute = { section: 'today', profile: true };
  if (profilePanels.some(name => name === panel)) route.panel = panel;
  if (panel === 'history') {
    if (imports) route.imports = true;
    if (issues) route.issues = true;
  }
  return route;
}

export function parseRoute(url: URL, base: string): DashboardRoute {
  const prefix = `${base}/`;
  if (url.pathname !== base && !url.pathname.startsWith(prefix)) return { section: 'today' };
  const path = url.pathname.slice(prefix.length).replace(/\/$/, '');
  const all = path === 'fitness/workouts';
  const section = all ? 'fitness' : Object.hasOwn(sections, path) ? path as Section : 'today';
  const route: DashboardRoute = { section };
  const get = (name: string) => url.searchParams.get(name);
  const panel = get('panel');
  route.panel = oneOf(panel, panels);
  if (route.panel === 'history') {
    if (get('issues') === '1') route.issues = true;
    if (get('imports') === '1') route.imports = true;
  }
  if (path === 'profile' || panel === 'profile') return profileRoute(route);
  if (get('preview') === '1') route.preview = true;
  route.date = validDate(get('date'));
  route.metric = metricKey(get('metric'));
  if (route.metric) {
    const range = Number(get('range'));
    if (range === 7 || range === 30 || range === 90 || range === 365) route.range = range;
    route.source = oneOf(get('source'), ['withings', 'google', 'manual'] as const);
  }
  if (get('metrics') === '1') {
    route.library = true;
    route.query = get('q')?.slice(0, 80) || undefined;
  }
  if (route.panel === 'log' || route.panel?.startsWith('board-')) {
    if (section !== 'today') route.panel = undefined;
  }
  const id = get('workout');
  if (!route.panel && id && /^[\w:-]{1,96}$/.test(id) && (!id.startsWith('strava:') || /^strava:[1-9]\d{0,23}$/.test(id)))
    route.workout = id;
  if (section === 'fitness') {
    const view: WorkoutSelection = {};
    const month = get('month');
    if (month && /^\d{4}-(0[1-9]|1[0-2])$/.test(month)) view.month = month;
    view.day = validDate(get('day'));
    if (view.day) view.dayPage = page(get('dayPage'));
    if (all) {
      view.all = true;
      const period = get('period');
      if (period && /^\d{4}(-(0[1-9]|1[0-2]))?$/.test(period)) view.period = period;
      const activity = get('activity');
      if (activity && /^[\w -]{1,64}$/.test(activity)) view.activity = activity;
      view.source = oneOf(get('workoutSource'), workoutSources);
      view.page = page(get('page'));
    }
    if (all || view.day || view.month) route.workouts = view;
  }
  if (section === 'today') {
    route.leaderboard = oneOf(get('board'), ['week', 'lastWeek', 'last7'] as const);
    route.ring = metricKey(get('ring'));
    if (get('highlights') === 'load') route.highlights = 'load';
  }
  const scan = get('scan');
  if (section === 'health' && scan && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d/.test(scan) &&
    scan.length <= 40 && Number.isFinite(Date.parse(scan))) route.scan = scan;
  return route;
}

export function routePath(input: DashboardRoute, base: string) {
  const route = input.profile ? profileRoute(input) : input;
  const params = new URLSearchParams();
  const view = route.section === 'fitness' ? route.workouts : undefined;
  const set = (name: string, value?: string | number | boolean) => {
    if (value) params.set(name, value === true ? '1' : String(value));
  };
  set('preview', route.preview);
  set('date', route.date);
  set('metric', route.metric);
  if (route.metric) {
    set('range', route.range);
    if (route.source !== 'daily') set('source', route.source);
  }
  if (route.library) {
    set('metrics', true);
    set('q', route.query);
  }
  if (view) {
    set('month', view.month);
    set('day', view.day);
    if (view.day && view.dayPage && view.dayPage > 1) set('dayPage', view.dayPage);
    if (view.all) {
      set('period', view.period);
      set('activity', view.activity);
      set('workoutSource', view.source);
      if (view.page && view.page > 1) set('page', view.page);
    }
  }
  if (route.section === 'today') {
    set('board', route.leaderboard);
    set('ring', route.ring);
    set('highlights', route.highlights);
  }
  if (route.section === 'health') set('scan', route.scan);
  set('panel', route.panel);
  if (!route.panel) set('workout', route.workout);
  if (route.panel === 'history') {
    set('imports', route.imports);
    set('issues', route.issues);
  }
  return `${base}/${route.profile ? 'profile' : route.section}${view?.all ? '/workouts' : ''}${params.size ? `?${params}` : ''}`;
}

export function routeTitle(route: DashboardRoute) {
  const title = route.workout ? 'Workout' : route.panel?.replaceAll('-', ' ') ??
    (route.library ? 'All metrics' : route.metric ? metrics[route.metric].label : route.workouts?.all ? 'Workouts' : '');
  return [title && title[0]!.toUpperCase() + title.slice(1), route.profile ? 'Profile' : sections[route.section], 'Health Dashboard']
    .filter(Boolean).join(' · ');
}

// OAuth callbacks land at the mount root. Restore only known, local route state.
export function connectionPath(connection: string, saved: string | null, origin: string, base: string) {
  if (connection === 'withings-connected') return routePath(profileRoute({}), base);
  if (!saved || !URL.canParse(saved, origin)) return;
  const url = new URL(saved, origin);
  if (url.origin !== origin || !url.pathname.startsWith(`${base}/`)) return;
  return routePath(parseRoute(url, base), base);
}

export function nextRoute(route: DashboardRoute, patch: Partial<DashboardRoute>): DashboardRoute {
  if (patch.profile) return profileRoute(patch);
  const current = patch.section ? { section: patch.section, preview: route.preview, date: route.date } : route;
  const next = { ...current, ...patch };
  if (next.profile) return profileRoute(next);
  if ('date' in patch && patch.date !== route.date) {
    next.workouts = next.workouts?.all ? { all: true } : undefined;
    next.scan = undefined;
  }
  if (patch.panel) next.workout = undefined;
  if (patch.workout) next.panel = undefined;
  if (!next.library) next.query = undefined;
  if (next.panel !== 'history') {
    next.imports = undefined;
    next.issues = undefined;
  }
  return next;
}
