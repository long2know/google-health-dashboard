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
    colorNeutralBackground1: '#2b2631', colorNeutralBackground2: '#352f3b',
    colorNeutralBackground1Hover: '#403949', colorNeutralBackground1Pressed: '#51465c',
    colorNeutralForeground1: '#fff8f1', colorNeutralForeground2: '#d7cdd9',
    colorNeutralStroke1: '#655a6b', colorNeutralStroke2: '#504655',
    colorSubtleBackgroundHover: '#3e3747', colorSubtleBackgroundPressed: '#4a4153',
    colorBrandBackground: '#80e6c6', colorBrandBackgroundHover: '#a1f1d9',
    colorBrandBackgroundPressed: '#5bc9a9', colorNeutralForegroundOnBrand: '#0c3029',
    colorBrandForegroundLink: '#80e6c6', colorBrandForegroundLinkHover: '#a1f1d9',
  },
};
const options = [
  ['system', 'System', Desktop20Regular],
  ['light', 'Light', WeatherSunny20Regular],
  ['dark', 'Dark', WeatherMoon20Regular],
] as const;
type Preference = (typeof options)[number][0];
const key = 'google-health-dashboard.appearance';
const system = window.matchMedia('(prefers-color-scheme: dark)');

function readPreference(): Preference {
  try {
    const value = window.localStorage.getItem(key);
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
