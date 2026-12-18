// 从两端共用的单笔母版生成程序、托盘和安装向导图标。
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { crc32, deflateSync } from 'node:zlib';


const svg = readFileSync(new URL('mark.svg', import.meta.url), 'utf8');
const color = key => [...Buffer.from(svg.match(new RegExp(key + '="#([0-9A-Fa-f]{6})"'))[1], 'hex')];
const cream = color('fill'), ink = color('stroke');
const width = Number(svg.match(/stroke-width="([.0-9]+)"/)[1]);
const wave = svg.match(/<path clip-path="url\(#fishBody\)" d="([^"]+) V([0-9]+) H([0-9]+)Z" fill="#([0-9A-Fa-f]{6})"/);
const orange = [...Buffer.from(wave[4], 'hex')];
const water = flatten(wave[1]);
water.push([water.at(-1)[0], Number(wave[2])], [Number(wave[3]), Number(wave[2])]);
const outline = svg.match(/<path d="([^"]+)" stroke=/)[1];
const line = flatten(outline);
const clip = svg.match(/<clipPath id="fishBody"><path d="([^"]+) L([0-9]+) ([0-9]+)Z"/);
if (clip[1] !== outline) throw Error('Clip must follow the fish stroke');
const body = [...line, [Number(clip[2]), Number(clip[3])]];

function flatten(path) {
  const [start,...segments] = path.slice(1).split(' C').map(part => part.split(' ').map(Number));
  if (!/^M[0-9. C]+$/.test(path) || start.length !== 2 || segments.some(row => row.length !== 6))
    throw Error('Expected absolute cubic curves');
  const points = [start];
  let current = start;
  for (const segment of segments) {
    const [c1, c2, end] = [segment.slice(0, 2), segment.slice(2, 4), segment.slice(4, 6)];
    for (let step = 1; step <= 48; step++) {
      const t = step / 48;
      const u = 1 - t;
      const blend = (axis) => u * u * u * current[axis] + 3 * u * u * t * c1[axis] + 3 * u * t * t * c2[axis] + t * t * t * end[axis];
      points.push([blend(0), blend(1)]);
    }
    current = end;
  }
  return points;
}

// Use the SVG nonzero winding rule, including the closing edge at the tail.
function inside(points, x, y) {
  let winding = 0;
  for (let i = 0, j = points.length - 1; i < points.length; j = i++) {
    const [ax, ay] = points[i], [bx, by] = points[j];
    if ((ay > y) !== (by > y) && x < ax + (y - ay) * (bx - ax) / (by - ay))
      winding += by > ay ? 1 : -1;
  }
  return winding !== 0;
}

function waveDistance(x, y) {
  return inside(water, x, y) && inside(body, x, y) ? -1 : 1;
}

function polylineDistance(points, x, y) {
  let best = Infinity;
  for (let index = 1; index < points.length; index++) {
    const [ax, ay] = points[index - 1];
    const [bx, by] = points[index];
    const dx = bx - ax;
    const dy = by - ay;
    const length = dx * dx + dy * dy;
    const t = length ? Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / length)) : 0;
    const ex = x - ax - t * dx;
    const ey = y - ay - t * dy;
    best = Math.min(best, ex * ex + ey * ey);
  }
  return Math.sqrt(best);
}

function roundedSquare(x, y) {
  const qx = Math.abs(x - 24) - 13;
  const qy = Math.abs(y - 24) - 13;
  return Math.hypot(Math.max(qx, 0), Math.max(qy, 0)) + Math.min(Math.max(qx, qy), 0) - 11;
}

function render(size) {
  const pixel = 48 / size;
  const half = width / 2;
  const samples = size <= 32 ? 8 : 4;
  const layers = [
    [cream, 1, roundedSquare],
    [orange, 1, waveDistance],
    [ink, 1, (x, y) => polylineDistance(line, x, y) - half],
  ];
  const rgba = Buffer.alloc(size * size * 4);
  for (let row = 0; row < size; row++) {
    for (let column = 0; column < size; column++) {
      const sum = [0, 0, 0, 0];
      for (let sy = 0; sy < samples; sy++) {
        for (let sx = 0; sx < samples; sx++) {
          const x = (column + (sx + 0.5) / samples) * pixel;
          const y = (row + (sy + 0.5) / samples) * pixel;
          let [r, g, b, a] = [0, 0, 0, 0];
          for (const [color, opacity, distance] of layers) {
            const cover = Math.max(0, Math.min(1, 0.5 - distance(x, y) / (pixel / samples))) * opacity;
            if (!cover) continue;
            r = color[0] * cover + r * (1 - cover);
            g = color[1] * cover + g * (1 - cover);
            b = color[2] * cover + b * (1 - cover);
            a = cover + a * (1 - cover);
          }
          sum[0] += r; sum[1] += g; sum[2] += b; sum[3] += a;
        }
      }
      const offset = (row * size + column) * 4;
      const alpha = sum[3] / (samples * samples);
      for (let channel = 0; channel < 3; channel++) {
        rgba[offset + channel] = alpha ? Math.round(sum[channel] / sum[3]) : 0;
      }
      rgba[offset + 3] = Math.round(alpha * 255);
    }
  }
  return png(size, rgba);
}

function chunk(type, data) {
  const head = Buffer.alloc(8);
  head.writeUInt32BE(data.length, 0);
  head.write(type, 4, 'ascii');
  const tail = Buffer.alloc(4);
  tail.writeUInt32BE(crc32(Buffer.concat([head.subarray(4), data])) >>> 0, 0);
  return Buffer.concat([head, data, tail]);
}

function png(size, rgba) {
  const header = Buffer.alloc(13);
  header.writeUInt32BE(size, 0);
  header.writeUInt32BE(size, 4);
  header.set([8, 6, 0, 0, 0], 8);
  const rows = Buffer.alloc(size * (size * 4 + 1));
  for (let row = 0; row < size; row++) rgba.copy(rows, row * (size * 4 + 1) + 1, row * size * 4, (row + 1) * size * 4);
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', header), chunk('IDAT', deflateSync(rows, { level: 9 })), chunk('IEND', Buffer.alloc(0)),
  ]);
}

const output = process.argv[2] ?? new URL('.', import.meta.url).pathname;
mkdirSync(output, {recursive:true});
const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
const images = sizes.map(render);
const directory = Buffer.alloc(6 + sizes.length * 16);
directory.writeUInt16LE(1, 2);
directory.writeUInt16LE(sizes.length, 4);
let offset = directory.length;
sizes.forEach((size, index) => {
  const entry = 6 + index * 16;
  directory.writeUInt8(size % 256, entry);
  directory.writeUInt8(size % 256, entry + 1);
  directory.writeUInt16LE(1, entry + 4);
  directory.writeUInt16LE(32, entry + 6);
  directory.writeUInt32LE(images[index].length, entry + 8);
  directory.writeUInt32LE(offset, entry + 12);
  offset += images[index].length;
});
writeFileSync(join(output, 'Application.ico'), Buffer.concat([directory, ...images]));
writeFileSync(join(output, 'Logo.png'), images[sizes.indexOf(64)]);
