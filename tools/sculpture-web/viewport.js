export function rgb(index, light = 1) {
  return [((index >> 5) & 7) * 255 / 7, ((index >> 2) & 7) * 255 / 7, (index & 3) * 255 / 3]
    .map(channel => Math.floor(channel * light));
}

export function color(index, light) { return 'rgb(' + rgb(index, light).join(',') + ')'; }

function canvasContext(canvas) {
  const w = canvas.clientWidth, h = canvas.clientHeight;
  const scale = Math.min(devicePixelRatio, 2);
  if (canvas.width !== Math.round(w * scale) || canvas.height !== Math.round(h * scale)) {
    canvas.width = Math.round(w * scale);
    canvas.height = Math.round(h * scale);
  }
  const ctx = canvas.getContext('2d');
  ctx.setTransform(scale, 0, 0, scale, 0, 0);
  ctx.clearRect(0, 0, w, h);
  return { ctx, w, h };
}

export class Slice {
  constructor(canvas) {
    this.canvas = canvas;
    this.zoom = 1;
    this.pan = [0, 0];
  }

  fit() { this.zoom = 1; this.pan = [0, 0]; }

  layout() {
    const { clientWidth: w, clientHeight: h } = this.canvas;
    const [nx, ny] = this.size;
    const step = Math.max(.01, Math.min((w - 32) / nx, (h - 32) / ny, 32) * this.zoom);
    return { step, x: (w - nx * step) / 2 + this.pan[0], y: (h + ny * step) / 2 + this.pan[1] };
  }

  cell(px, py) {
    const { x, y, step } = this.layout();
    return [Math.floor((px - x) / step), Math.floor((y - py) / step)];
  }

  draw(layers, z, pending, hover, tool) {
    const { ctx, w, h } = canvasContext(this.canvas);
    if (!this.size) return;
    const [nx, ny] = this.size;
    const { x, y, step } = this.layout();
    const cell = (cx, cy, fill) => {
      ctx.fillStyle = fill;
      ctx.fillRect(x + cx * step, y - (cy + 1) * step, step, step);
    };
    ctx.fillStyle = '#192730';
    ctx.fillRect(x, y - ny * step, nx * step, ny * step);
    for (const [cx, cy, index] of layers.get(z - 1) || []) cell(cx, cy, color(index, .35));
    for (const [cx, cy, index] of layers.get(z) || []) cell(cx, cy, color(index));
    for (const [cx, cy, , index] of pending?.cells.values() || []) {
      cell(cx, cy, pending.tool === 'carve' ? '#bd5e60' : color(index));
    }
    if (step >= 5) {
      ctx.strokeStyle = '#d7e7ef25';
      ctx.beginPath();
      for (let i = Math.max(0, Math.ceil(-x / step)); i <= nx && x + i * step <= w; i++) {
        ctx.moveTo(x + i * step, y - ny * step);
        ctx.lineTo(x + i * step, y);
      }
      for (let j = Math.max(0, Math.ceil((y - h) / step)); j <= ny && y - j * step >= 0; j++) {
        ctx.moveTo(x, y - j * step);
        ctx.lineTo(x + nx * step, y - j * step);
      }
      ctx.stroke();
    }
    ctx.strokeStyle = '#8097a5';
    ctx.strokeRect(x, y - ny * step, nx * step, ny * step);
    if (hover) {
      const [cx, cy] = hover;
      if (cx >= 0 && cy >= 0 && cx < nx && cy < ny) {
        ctx.strokeStyle = tool === 'carve' ? '#ff9e92' : '#ffd293';
        ctx.lineWidth = 2;
        ctx.strokeRect(x + cx * step, y - (cy + 1) * step, step, step);
      }
    }
  }
}

export class Preview {
  constructor(canvas) {
    this.canvas = canvas;
    this.angle = Math.PI / 4;
  }

  set(voxels, cells, size) {
    this.cells = cells;
    this.size = size;
    this.sample = [];
    this.bounds = [[Infinity, Infinity, Infinity], [-Infinity, -Infinity, -Infinity]];
    // Keep the preview responsive on large models. The slice editor still uses every voxel.
    this.stride = Math.max(1, Math.ceil(voxels.length / 65_000));
    for (let i = 0; i < voxels.length; i++) {
      const voxel = voxels[i];
      for (let axis = 0; axis < 3; axis++) {
        this.bounds[0][axis] = Math.min(this.bounds[0][axis], voxel[axis]);
        this.bounds[1][axis] = Math.max(this.bounds[1][axis], voxel[axis] + 1);
      }
      if (i % this.stride === 0) this.sample.push(voxel);
    }
  }

  draw() {
    const { ctx, w, h } = canvasContext(this.canvas);
    if (!this.sample?.length) return;
    const [sx, sy, sz] = this.size;
    const sin = Math.sin(this.angle), cos = Math.cos(this.angle);
    const horizontal = [sin, cos];
    const project = (x, y, z) => [cos * x - sin * y, .53 * (sin * x + cos * y) - .85 * z];
    const boxes = this.bounds;
    const corners = boxes.flatMap(([x]) => boxes.flatMap(([, y]) => boxes.map(([, , z]) => project(x, y, z))));
    const xs = corners.map(point => point[0]), ys = corners.map(point => point[1]);
    const left = Math.min(...xs), right = Math.max(...xs), top = Math.min(...ys), bottom = Math.max(...ys);
    const scale = Math.max(.01, Math.min((w - 30) / (right - left), (h - 32) / (bottom - top), 50));
    const ox = (w - (left + right) * scale) / 2, oy = (h - (top + bottom) * scale) / 2;
    const faces = [
      { axis: 0, sign: Math.sign(horizontal[0]), shade: .66 },
      { axis: 1, sign: Math.sign(horizontal[1]), shade: .80 },
      { axis: 2, sign: 1, shade: 1 },
    ];
    const visible = [];
    for (const voxel of this.sample) {
      const [x, y, z] = voxel;
      for (const face of faces) {
        if (!face.sign) continue;
        const neighbor = [x, y, z];
        neighbor[face.axis] += face.sign;
        const [nx, ny, nz] = neighbor;
        if (nx >= 0 && ny >= 0 && nz >= 0 && nx < sx && ny < sy && nz < sz &&
            this.cells.has(nx + sx * (ny + sy * nz))) continue;
        visible.push({ voxel, face, depth: .85 * (x * sin + y * cos) + .53 * z +
          face.sign * [sin * .85, cos * .85, .53][face.axis] / 2 });
      }
    }
    visible.sort((a, b) => a.depth - b.depth);
    // Precompute each projected face at the origin, then translate it to each voxel.
    for (const face of faces) {
      const axes = [0, 1, 2].filter(axis => axis !== face.axis);
      face.shape = [[0, 0], [1, 0], [1, 1], [0, 1]].map(([u, v]) => {
        const point = [0, 0, 0];
        point[face.axis] = Number(face.sign > 0);
        point[axes[0]] = u;
        point[axes[1]] = v;
        return project(...point);
      });
    }
    for (const { voxel: [x, y, z, index], face } of visible) {
      const [px, py] = project(x, y, z);
      ctx.beginPath();
      face.shape.forEach(([u, v], i) => {
        const xx = ox + (px + u) * scale, yy = oy + (py + v) * scale;
        if (i === 0) ctx.moveTo(xx, yy); else ctx.lineTo(xx, yy);
      });
      ctx.closePath();
      ctx.fillStyle = color(index, face.shade);
      ctx.fill();
      ctx.strokeStyle = ctx.fillStyle;
      ctx.lineWidth = .6;
      ctx.stroke();
    }
  }
}
