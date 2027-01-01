import { cp, readFile } from 'node:fs/promises';
import { build } from 'esbuild';

const fontLicense = await readFile('node_modules/@fontsource-variable/manrope/LICENSE', 'utf8');
await build({
  entryPoints: ['src/app.tsx'],
  bundle: true,
  minify: true,
  target: 'es2022',
  loader: { '.woff2': 'dataurl' },
  footer: { css: `/* ${fontLicense} */` },
  outfile: 'dist/app.js',
  logLevel: 'info',
});
await cp('public', 'dist', { recursive: true });
