import { useEffect, useLayoutEffect, useState } from 'react';
import { createDarkTheme, createLightTheme } from '@fluentui/react-components';
import { Desktop20Regular, WeatherMoon20Regular, WeatherSunny20Regular } from '@fluentui/react-icons';

const brand = {
  10: '#021713', 20: '#08251f', 30: '#0a322b', 40: '#0c4037',
  50: '#0c4d43', 60: '#0a5b4e', 70: '#086658', 80: '#087565',
  90: '#158675', 100: '#279785', 110: '#45a998', 120: '#67baaa',
  130: '#8bcbbd', 140: '#addcd0', 150: '#ccebe2', 160: '#e4f6ef',
};
const common = {
  fontFamilyBase: 'Manrope, "Segoe UI", system-ui, sans-serif',
  borderRadiusMedium: '10px',
  borderRadiusLarge: '14px',
  borderRadiusXLarge: '22px',
};
const themes = {
  light: { ...createLightTheme(brand), ...common, colorNeutralForeground1: '#162e2b' },
  dark: {
    ...createDarkTheme(brand), ...common,
    colorNeutralBackground1: '#202123', colorNeutralBackground2: '#2b2e30',
    colorNeutralBackground1Hover: '#313537', colorNeutralBackground1Pressed: '#41474a',
    colorNeutralForeground1: '#e8e9e9', colorNeutralForeground2: '#c0c5c7',
    colorNeutralStroke1: '#555b5f', colorNeutralStroke2: '#3b4044',
    colorSubtleBackgroundHover: '#303537', colorSubtleBackgroundPressed: '#41474a',
    colorBrandBackground: '#a7c9ff', colorBrandBackgroundHover: '#c4dcff',
    colorBrandBackgroundPressed: '#8bb6f9', colorNeutralForegroundOnBrand: '#052c55',
    colorBrandForegroundLink: '#8ec9f9', colorBrandForegroundLinkHover: '#aed5ff',
  },
};
const options = [
  ['system', 'System', Desktop20Regular],
  ['light', 'Light', WeatherSunny20Regular],
  ['dark', 'Dark', WeatherMoon20Regular],
] as const;
type Preference = (typeof options)[number][0];
const key = 'health-dashboard.appearance';
const legacyKey = 'google-health-dashboard.appearance';
const system = window.matchMedia('(prefers-color-scheme: dark)');

function readPreference(): Preference {
  try {
    const value = window.localStorage.getItem(key) ?? window.localStorage.getItem(legacyKey);
    if (value === 'light' || value === 'dark') return value;
  } catch { /* Storage can be disabled. */ }
  return 'system';
}

export function useAppearance() {
  const [preference, setPreference] = useState(readPreference);
  const [systemDark, setSystemDark] = useState(system.matches);
  const scheme = preference === 'system' ? (systemDark ? 'dark' : 'light') : preference;

  useEffect(() => {
    const update = () => setSystemDark(system.matches);
    system.addEventListener('change', update);
    return () => system.removeEventListener('change', update);
  }, []);
  useLayoutEffect(() => {
    document.documentElement.dataset.theme = scheme;
  }, [scheme]);

  function select(value: Preference) {
    setPreference(value);
    try {
      if (value === 'system') window.localStorage.removeItem(key);
      else window.localStorage.setItem(key, value);
      window.localStorage.removeItem(legacyKey);
    } catch { /* Keep the in-memory selection. */ }
  }

  return { theme: themes[scheme], preference, select };
}

export function AppearanceSwitch({ preference, select }: ReturnType<typeof useAppearance>) {
  return (
    <fieldset className="appearance" aria-label="Appearance">
      {options.map(([value, label, Icon]) => (
        <button key={value} type="button" aria-label={label} title={label}
          aria-pressed={preference === value} onClick={() => select(value)}>
          <Icon /><span>{label}</span>
        </button>
      ))}
    </fieldset>
  );
}
