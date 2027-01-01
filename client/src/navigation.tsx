import { createContext, useContext, useLayoutEffect, useRef, useState, type MouseEventHandler } from 'react';
import { sections } from './dashboard.ts';
import { metrics } from './health.ts';
import { nextRoute, parseRoute, routePath, type DashboardRoute } from './routes.ts';

type Patch = Partial<DashboardRoute>;
type Scroll = 'top' | 'trend' | 'library' | 'workouts' | 'none';
type Options = { replace?: boolean; modal?: boolean; scroll?: Scroll };
interface Navigation {
  route: DashboardRoute;
  navigate: (patch: Patch, options?: Options) => void;
  link: (patch: Patch, options?: Options) => { href: string; onClick: MouseEventHandler<HTMLAnchorElement> };
  close: (patch: Patch) => void;
  remember: (provider: 'google' | 'withings') => void;
}

export const NavigationContext = createContext<Navigation | null>(null);

export function useNavigation() {
  const navigation = useContext(NavigationContext);
  if (!navigation) throw new Error('Missing dashboard navigation');
  return navigation;
}

function returnKey(base: string, provider: string) {
  return `health-dashboard:${base}:${provider}:return`;
}

// The OAuth callbacks return to the mount root. Restore only recognized dashboard
// state, never an arbitrary return URL, authorization parameter or form value.
export function restoreConnection(base: string, connection: string | null) {
  if (!connection) return;
  const withings = connection.startsWith('withings-');
  const key = returnKey(base, withings ? 'withings' : 'google');
  let saved;
  try {
    saved = sessionStorage.getItem(key);
    sessionStorage.removeItem(key);
  } catch { /* Storage is optional. */ }
  const url = saved && URL.canParse(saved, location.origin) ? new URL(saved, location.origin) : null;
  const local = url?.origin === location.origin && url.pathname.startsWith(`${base}/`);
  if (!local && connection !== 'withings-connected') return;
  const route = parseRoute(local ? url : new URL(location.href), base);
  if (connection === 'withings-connected') route.panel = 'profile';
  history.replaceState(null, '', routePath(route, base));
}

function align(scroll: Scroll | number | undefined, route: DashboardRoute) {
  if (typeof scroll === 'number') return window.scrollTo(0, scroll);
  if (scroll === 'top') return window.scrollTo(0, 0);
  if (scroll === 'none' || route.panel || route.workout) return;
  const target = scroll ?? (route.library ? 'library' : route.metric ? 'trend' :
    route.workouts?.all || route.workouts?.day ? 'workouts' : undefined);
  if (target === 'library') {
    document.querySelector<HTMLInputElement>('#metric-library input')?.focus();
  } else if (target === 'trend') {
    document.getElementById('trend')?.scrollIntoView({ block: 'start' });
  } else if (target === 'workouts') {
    document.querySelector('.exercise-log:not(.exercise-widget) h2')?.scrollIntoView({ block: 'start' });
  } else if (route.scan) document.querySelector('.withings-regions')?.scrollIntoView({ block: 'start' });
}

type Entry = { route: DashboardRoute; scroll?: Scroll | number };
export function useBrowserNavigation(base: string, ready: boolean): Navigation {
  const [entry, setEntry] = useState<Entry>(() => ({ route: parseRoute(new URL(location.href), base) }));
  const { route } = entry;
  const positions = useRef(new Map<number, number>());
  const index = useRef<number>(history.state?.dashboardIndex ?? 0);

  useLayoutEffect(() => {
    const restoration = history.scrollRestoration;
    history.scrollRestoration = 'manual';
    function pop() {
      positions.current.set(index.current, window.scrollY);
      index.current = history.state?.dashboardIndex ?? 0;
      setEntry({ route: parseRoute(new URL(location.href), base),
        scroll: positions.current.get(index.current) ?? history.state?.dashboardScroll });
    }
    window.addEventListener('popstate', pop);
    return () => {
      window.removeEventListener('popstate', pop);
      history.scrollRestoration = restoration;
    };
  }, [base]);

  useLayoutEffect(() => {
    if (!ready) return;
    const path = routePath(route, base);
    if (location.pathname !== `${base}/` && path !== location.pathname + location.search)
      history.replaceState(history.state, '', path);
    const title = route.workout ? 'Workout' : route.panel?.replaceAll('-', ' ') ??
      (route.library ? 'All metrics' : route.metric ? metrics[route.metric].label : route.workouts?.all ? 'Workouts' : '');
    document.title = [title && title[0]!.toUpperCase() + title.slice(1), sections[route.section], 'Health Dashboard']
      .filter(Boolean).join(' · ');
    const frame = requestAnimationFrame(() => align(entry.scroll, route));
    return () => cancelAnimationFrame(frame);
  }, [base, ready, entry, route]);

  function navigate(patch: Patch, { replace, modal, scroll = 'none' }: Options = {}) {
    const next = nextRoute(parseRoute(new URL(location.href), base), patch);
    const path = routePath(next, base);
    if (path !== location.pathname + location.search + location.hash) {
      if (replace) history.replaceState(history.state, '', path);
      else {
        history.replaceState({ ...history.state, dashboardScroll: window.scrollY }, '');
        positions.current.set(index.current, window.scrollY);
        index.current++;
        positions.current.delete(index.current);
        history.pushState({ dashboardIndex: index.current, dashboardModal: !!modal }, '', path);
      }
    }
    setEntry({ route: next, scroll });
  }

  return {
    route, navigate,
    link(patch, options) {
      return {
        href: routePath(nextRoute(route, patch), base),
        onClick(event) {
          if (event.defaultPrevented || event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey ||
            event.shiftKey || event.currentTarget.target && event.currentTarget.target !== '_self') return;
          event.preventDefault();
          navigate(patch, options);
        },
      };
    },
    close(patch) {
      // A save can finish after Back already closed the dialog.
      const visible = parseRoute(new URL(location.href), base);
      if (visible.panel !== route.panel || visible.workout !== route.workout) return;
      // A pasted modal link has no dashboard entry behind it.
      if (history.state?.dashboardModal) history.back();
      else navigate(patch, { replace: true, scroll: route.library ? 'library' : route.metric ? 'trend' :
        route.workouts?.all || route.workouts?.day ? 'workouts' : 'none' });
    },
    remember(provider) {
      const saved = route.panel === 'reconnect' ? nextRoute(route, { panel: undefined }) : route;
      try { sessionStorage.setItem(returnKey(base, provider), routePath(saved, base)); }
      catch { /* Sign-in can still proceed without session storage. */ }
    },
  };
}
