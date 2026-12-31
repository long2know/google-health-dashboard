type Point = [number, number];

function scaleBar(world: number, centerY: number, width: number) {
  // Ground resolution at the center latitude of the Mercator view.
  const metersPerPixel = 2 * Math.PI * 6_378_137 / (world * Math.cosh(Math.PI * (1 - 2 * centerY)));
  const target = Math.min(100, width / 4) * metersPerPixel;
  const unit = 10 ** Math.floor(Math.log10(target));
  const meters = unit * (target >= 5 * unit ? 5 : target >= 2 * unit ? 2 : 1);
  return { width: meters / metersPerPixel, label: meters >= 1000 ? `${meters / 1000} km` : `${meters} m` };
}

export function fitRoute(segments: Point[][], width: number, height: number) {
  if (!Number.isFinite(width) || !Number.isFinite(height) || width <= 0 || height <= 0) return null;
  const lines: Point[][] = [];
  let west = Infinity, east = -Infinity, north = Infinity, south = -Infinity;
  let previousX: number | undefined;
  for (const segment of segments) {
    let line: Point[] | undefined;
    for (const [lat, lon] of segment) {
      if (!Number.isFinite(lat) || !Number.isFinite(lon) || Math.abs(lat) > 90 || Math.abs(lon) > 180) {
        line = undefined;
        continue;
      }
      // Use the nearest copy of the world across the date line, even after a recording gap.
      let x = (lon + 180) / 360;
      if (previousX != null) x += Math.round(previousX - x);
      previousX = x;
      const y = Math.max(0, Math.min(1, .5 - Math.asinh(Math.tan(lat * Math.PI / 180)) / (2 * Math.PI)));
      west = Math.min(west, x);
      east = Math.max(east, x);
      north = Math.min(north, y);
      south = Math.max(south, y);
      if (!line) {
        line = [];
        lines.push(line);
      }
      line.push([x, y]);
    }
  }
  if (!lines.length) return null;

  const pad = Math.min(36, width / 4, height / 4);
  const fit = Math.min((width - 2 * pad) / (east - west), (height - 2 * pad) / (south - north), 256 * 2 ** 19);
  const zoom = Math.max(0, Math.round(Math.log2(fit / 256)));
  const size = Math.max(1, Math.floor(fit / 2 ** zoom));
  const world = size * 2 ** zoom;
  const centerY = (north + south) / 2;
  // Snap the shared origin so floating-point noise cannot include an off-screen tile.
  const left = Math.round((west + east) / 2 * world - width / 2);
  const top = Math.round(centerY * world - height / 2);
  const project = ([x, y]: Point): Point => [+(x * world - left).toFixed(1), +(y * world - top).toFixed(1)];
  // Each move starts a new subpath. A zero-length stroke keeps isolated samples visible.
  const path = lines.map(line => `M${line.map(project).join(' ')}${line.length === 1 ? 'l0 0' : ''}`).join('');
  return {
    path, start: project(lines[0]![0]!), finish: project(lines.at(-1)!.at(-1)!), gaps: lines.length - 1,
    width, height, zoom, size, left, top, scale: scaleBar(world, centerY, width),
  };
}

export function visibleTiles({ width, height, zoom, size, left, top }: NonNullable<ReturnType<typeof fitRoute>>) {
  const count = 2 ** zoom;
  const tiles = [];
  for (let y = Math.max(0, Math.floor(top / size)); y < count && y * size < top + height; y++) {
    for (let column = Math.floor(left / size); column * size < left + width; column++) {
      const x = (column % count + count) % count;
      tiles.push({
        key: `${zoom}/${column}/${y}`, src: `https://tile.openstreetmap.org/${zoom}/${x}/${y}.png`,
        left: column * size - left, top: y * size - top,
      });
    }
  }
  return tiles;
}
