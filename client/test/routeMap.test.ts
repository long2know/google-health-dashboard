import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fitRoute, visibleTiles } from '../src/routeMap.ts';

test('north is up and known Mercator points coincide with their street tile corners', () => {
  const map = fitRoute([[[0, 0], [66.51326044311186, 90]]], 512, 512)!;
  const tiles = visibleTiles(map);
  const n = 2 ** map.zoom;
  for (const [point, x, y] of [[map.start, n / 2, n / 2], [map.finish, 3 * n / 4, n / 4]] as const) {
    const tile = tiles.find(t => t.src === `https://tile.openstreetmap.org/${map.zoom}/${x}/${y}.png`)!;
    assert.deepEqual(point, [tile.left, tile.top]);
  }
  assert.ok(map.start[0] < map.finish[0] && map.start[1] > map.finish[1]);
});

test('date line crossings stay local in either direction and wrap tile columns across gaps', () => {
  for (const sign of [1, -1]) {
    const map = fitRoute([[[0, sign * 179.998]], [[0, -sign * 179.998]]], 600, 320)!;
    assert.equal(Math.sign(map.finish[0] - map.start[0]), sign);
    assert.ok(map.zoom > 14);
    const tiles = visibleTiles(map);
    const last = 2 ** map.zoom - 1;
    assert.ok(tiles.some(t => t.left === 300 && t.src.includes(`/${map.zoom}/0/`)));
    assert.ok(tiles.some(t => t.left + map.size === 300 && t.src.includes(`/${map.zoom}/${last}/`)));
  }
});

test('recording gaps and invalid coordinates break the line without affecting the fit', () => {
  const map = fitRoute([
    [], [[0, 0], [0, 1], [NaN, 2], [0, 2], [0, 3]], [[0, Infinity], [0, 4], [0, 5], [91, -181]],
  ], 500, 240)!;
  assert.deepEqual(map, fitRoute([[[0, 0], [0, 1]], [[0, 2], [0, 3]], [[0, 4], [0, 5]]], 500, 240));
  assert.equal(map.gaps, 2);
  assert.equal(map.path.match(/M/g)?.length, 3);
  assert.equal(fitRoute([[], [[-91, 0], [0, 181], [-Infinity, 0], [0, NaN]]], 500, 240), null);
});

test('single or repeated points center safely and exact viewport edges need no adjacent tiles', () => {
  assert.equal(fitRoute([], 512, 512), null);
  assert.equal(fitRoute([[[0, 0]]], 0, 512), null);
  const map = fitRoute([[[0, 0]]], 512, 512)!;
  assert.deepEqual(map.start, [256, 256]);
  assert.deepEqual(map.finish, map.start);
  assert.deepEqual(visibleTiles(map).map(t => [t.left, t.top]), [[0, 0], [256, 0], [0, 256], [256, 256]]);
  const high = fitRoute([[[60, 0], [60, 0]]], 512, 512)!;
  assert.deepEqual(high.start, map.start);
  assert.ok(Math.abs(high.scale.width - map.scale.width) < .01);
  assert.equal(parseFloat(high.scale.label) * 2, parseFloat(map.scale.label));
});

test('polar coordinates fit within padded bounds and never request rows outside the world', () => {
  const map = fitRoute([[[90, 180], [-90, -180]]], 800, 300)!;
  assert.ok(map.start[1] > 0 && map.finish[1] < map.height && map.start[1] < map.finish[1]);
  assert.equal(map.start[0], map.finish[0]);
  const tiles = visibleTiles(map);
  assert.ok(tiles.length);
  for (const tile of tiles) {
    assert.ok(tile.left < map.width && tile.left + map.size > 0);
    assert.ok(tile.top < map.height && tile.top + map.size > 0);
    assert.match(tile.src, /^https:\/\/tile\.openstreetmap\.org\/0\/0\/0\.png$/);
  }
});
