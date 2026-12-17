// 把网站的「一笔鱼」图标（haoduoyu-web public/favicon.svg，网站 155）画成 Windows 程序图标。
// 用法：node render-app-icon.mjs <输出目录>，生成 Application.ico 和 Logo.png；只在换图标时手动运行。
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { crc32, deflateSync } from 'node:zlib';

const cream = [0xf3, 0xec, 0xe1];
const ink = [0x34, 0x30, 0x2b];
const clay = [0xa4, 0x4e, 0x38];
const groupScale = 1.72;
const group = ([x, y]) => [24 + groupScale * (x - 11.7), 24.6 + groupScale * (y - 12)];

function flatten(start, segments) {
  const points = [group(start)];
  let current = start;
  for (const segment of segments) {
    if (segment.length === 2) {
      points.push(group(segment));
      current = segment;
      continue;
    }
    const [c1, c2, end] = [segment.slice(0, 2), segment.slice(2, 4), segment.slice(4, 6)];
    for (let step = 1; step <= 48; step++) {
      const t = step / 48;
      const u = 1 - t;
      const blend = (axis) => u * u * u * current[axis] + 3 * u * u * t * c1[axis] + 3 * u * t * t * c2[axis] + t * t * t * end[axis];
      points.push(group([blend(0), blend(1)]));
    }
    current = end;
  }
  return points;
}

const fishLine = flatten([19.6, 11.1], [
  [16.6, 6.4, 10.6, 6.5, 7.7, 11.3], [3.5, 7.9], [4.6, 10.4, 4.6, 13.6, 3.5, 16.1], [7.7, 12.7], [10.6, 17.5, 16.6, 17.6, 19.9, 12.7],
]);
const bubbleLine = flatten([19.94, 4.55], [
  [20.16, 4.53, 20.93, 4.25, 21.28, 4.41], [21.62, 4.58, 22, 5.15, 22.02, 5.55], [22.04, 5.94, 21.73, 6.59, 21.39, 6.78],
  [21.06, 6.98, 20.35, 6.95, 20, 6.74], [19.65, 6.53, 19.26, 5.91, 19.28, 5.51], [19.3, 5.12, 19.99, 4.55, 20.13, 4.36],
]);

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

function bodyShade(x, y) {
  // 先换回 SVG 组内坐标（相对旋转中心 11.7,12），再反转 rotate(-6)。
  const gx = (x - 24) / groupScale;
  const gy = (y - 24.6) / groupScale;
  const angle = 6 * Math.PI / 180;
  const lx = gx * Math.cos(angle) - gy * Math.sin(angle) + 11.7 - 13.9;
  const ly = gx * Math.sin(angle) + gy * Math.cos(angle) + 12 - 12.6;
  const k0 = Math.hypot(lx / 6.5, ly / 4.5);
  const k1 = Math.hypot(lx / (6.5 * 6.5), ly / (4.5 * 4.5));
  return (k1 ? k0 * (k0 - 1) / k1 : -4.5) * groupScale;
}

function render(size) {
  const pixel = 48 / size;
  // 小尺寸时笔画不细于约 1.2 像素，任务栏和托盘里仍看得清。
  const fishHalf = Math.max(1.75 * groupScale, 1.2 * pixel) / 2;
  const bubbleHalf = Math.max(1.15 * groupScale, 1.05 * pixel) / 2;
  const [eyeX, eyeY] = group([15.9, 10.7]);
  const eyeRadius = Math.max(1.05 * groupScale, 0.75 * pixel);
  const samples = 4;
  const layers = [
    [cream, 1, roundedSquare],
    [clay, 0.2, bodyShade],
    [ink, 1, (x, y) => polylineDistance(fishLine, x, y) - fishHalf],
    [ink, 1, (x, y) => Math.hypot(x - eyeX, y - eyeY) - eyeRadius],
    [clay, 1, (x, y) => polylineDistance(bubbleLine, x, y) - bubbleHalf],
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
