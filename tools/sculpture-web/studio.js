import { color, Preview, Slice } from './viewport.js';

const $ = id => document.getElementById(id);
const slice = new Slice($('slice')), preview = new Preview($('preview'));
const info = { works: [], persona: '', writable: false };
let work, z = 0, busy = false, tool = 'add', stroke, hover, pan, rotation;
let cells = new Map(), layers = new Map();
let frame = 0, redrawPreview = true;
let previewUrl, previewRequest, renderingComposition = false;
const createForm = $('create-form');
const expanded = new Map();

async function api(path, data) {
  const headers = { 'X-Sculpture-Studio': '1' };
  if (data) headers['Content-Type'] = 'application/json';
  const response = await fetch('/api/' + path, { headers,
    method: data ? 'POST' : 'GET', body: data ? JSON.stringify(data) : undefined });
  const result = await response.json();
  if (!response.ok) throw new Error(result.error);
  return result;
}

function note(message = '', error = false) {
  $('status').textContent = message;
  $('status').toggleAttribute('data-error', error);
}

function renderList() {
  const query = $('filter').value.trim().toLowerCase();
  const type = $('work-type').value;
  const list = $('works');
  list.replaceChildren();
  const matches = item => (type === 'all' || item.type === type) &&
    [item.title, item.id, ...item.tags].some(text => text.toLowerCase().includes(query));
  const partsByGroup = new Map();
  for (const item of info.works.filter(item => item.tags.includes('sub'))) {
    const group = item.group || '';
    if (!partsByGroup.has(group)) partsByGroup.set(group, []);
    partsByGroup.get(group).push(item);
  }

  function workRow(item) {
    const li = document.createElement('li'), button = document.createElement('button'), details = document.createElement('small');
    button.className = 'work-select';
    button.type = 'button';
    button.textContent = item.title;
    details.textContent = item.size.join(' × ') + (item.tags.includes('sub') ? ' · 零件' : '');
    button.append(details);
    if (work?.id === item.id) button.setAttribute('aria-current', 'true');
    button.disabled = busy;
    button.addEventListener('click', () => openWork(item));
    li.append(button);
    return li;
  }

  function branch(mother, parts) {
    const motherMatches = mother && matches(mother);
    const visibleParts = motherMatches && !query ? parts : parts.filter(matches);
    if (!motherMatches && !visibleParts.length) return;
    const li = mother ? workRow(mother) : document.createElement('li');
    if (visibleParts.length) {
      const row = document.createElement('div'), toggle = document.createElement('button');
      const arrow = document.createElement('span'), children = document.createElement('ul');
      const key = mother?.id || '';
      row.className = 'work-row';
      toggle.type = 'button';
      toggle.className = 'branch-toggle';
      arrow.className = 'branch-arrow';
      arrow.setAttribute('aria-hidden', 'true');
      arrow.textContent = '▸';
      toggle.append(arrow, ' ' + visibleParts.length);
      children.className = 'work-parts';
      children.id = 'parts-' + (mother ? 'work-' + key : 'ungrouped');
      toggle.setAttribute('aria-controls', children.id);
      toggle.setAttribute('aria-label', (mother?.title || '未歸組') + '的零件，共 ' + visibleParts.length + ' 件');
      const childMatches = visibleParts.some(matches);
      const update = open => {
        toggle.setAttribute('aria-expanded', String(open));
        children.hidden = !open;
      };
      update(expanded.get(key) ?? (childMatches && Boolean(query || type !== 'all')));
      toggle.addEventListener('click', () => {
        expanded.set(key, children.hidden);
        update(children.hidden);
      });
      row.append(mother ? li.firstElementChild : document.createTextNode('未歸組零件'), toggle);
      children.append(...visibleParts.map(workRow));
      li.append(row, children);
    }
    list.append(li);
  }
  for (const mother of info.works.filter(item => !item.tags.includes('sub'))) branch(mother, partsByGroup.get(mother.id) || []);
  branch(null, partsByGroup.get('') || []);
  if (!list.children.length) {
    const empty = document.createElement('li');
    empty.textContent = query || type !== 'all' ? '沒有符合的作品' : '目前沒有可開啟的作品';
    list.append(empty);
  }
}

function enable() {
  const canEdit = work && info.writable && work.owner.toLowerCase() === info.persona.toLowerCase() && !busy;
  $('undo').disabled = $('redo').disabled = !canEdit;
  $('layer').disabled = $('lower').disabled = $('raise').disabled = !work || busy;
  $('fit').disabled = $('turn').disabled = !work;
  $('refresh').disabled = busy;
  $('new').disabled = busy;
  for (const button of document.querySelectorAll('#works .work-select')) button.disabled = busy;
}

function schedule(withPreview = false) {
  redrawPreview ||= withPreview;
  if (frame) return;
  frame = requestAnimationFrame(() => {
    frame = 0;
    slice.draw(layers, z, stroke, hover, tool);
    if (redrawPreview) preview.draw();
    redrawPreview = false;
  });
}

function cellKey(x, y, height) { return x + work.size[0] * (y + work.size[1] * height); }

function switchLayer(value) {
  if (!work) return;
  z = Math.max(0, Math.min(work.size[2] - 1, value));
  $('layer').max = work.size[2] - 1;
  $('layer').value = z;
  $('height').value = z + ' / ' + (work.size[2] - 1);
  schedule();
}

function clearComposition() {
  previewRequest = undefined;
  const image = $('composed-preview');
  image.hidden = true;
  image.removeAttribute('src');
  if (previewUrl) URL.revokeObjectURL(previewUrl);
  previewUrl = undefined;
}

async function updateComposition() {
  const yaw = (Math.round(preview.angle * 180 / Math.PI) % 360 + 360) % 360;
  previewRequest = { id: work.id, yaw };
  $('preview-note').textContent = '正在產生組合預覽…';
  if (renderingComposition) return;
  renderingComposition = true;
  // Keep the current image while turning and only render the latest queued angle.
  while (previewRequest) {
    const request = previewRequest;
    try {
      const result = await fetch('/api/works/' + request.id + '/preview?yaw=' + request.yaw, {
        headers: { 'X-Sculpture-Studio': '1' },
      });
      if (!result.ok) throw new Error((await result.json()).error);
      const blob = await result.blob();
      if (previewRequest !== request) continue;
      const image = $('composed-preview');
      const nextUrl = URL.createObjectURL(blob);
      image.src = nextUrl;
      image.hidden = false;
      if (previewUrl) URL.revokeObjectURL(previewUrl);
      previewUrl = nextUrl;
      $('preview-empty').hidden = true;
      $('preview-note').textContent = '組合預覽 · 拖曳後放開可更新視角';
    } catch (error) {
      if (previewRequest === request) {
        $('preview-note').textContent = '組合預覽失敗 · ' + error.message;
        if (!previewUrl && !cells.size) {
          $('preview-empty').textContent = '無法載入組合預覽';
          $('preview-empty').hidden = false;
        }
      }
    } finally {
      if (previewRequest === request) previewRequest = undefined;
    }
  }
  renderingComposition = false;
}

function applySnapshot(item, data, changedWork) {
  work = { ...item, size: data.size, owner: data.owner };
  cells = new Map();
  layers = new Map();
  for (const [x, y, height, index] of data.voxels) {
    cells.set(cellKey(x, y, height), index);
    if (!layers.has(height)) layers.set(height, []);
    layers.get(height).push([x, y, index]);
  }
  slice.size = work.size;
  if (changedWork) {
    slice.fit();
    preview.angle = Math.PI / 4;
    z = layers.size ? Math.min(...layers.keys()) : 0;
  }
  preview.set(data.voxels, cells, work.size);
  $('title').textContent = work.title;
  $('meta').textContent = work.size.join(' × ') + ' 格 · ' + (work.composed ? '自身 ' : '') + cells.size.toLocaleString() + ' 個體素';
  $('canvas-empty').hidden = true;
  $('preview-empty').textContent = '空白作品';
  $('preview-empty').hidden = work.composed || cells.size !== 0;
  if (changedWork || !work.composed) clearComposition();
  if (work.composed) void updateComposition();
  else $('preview-note').textContent = preview.stride > 1 ? '大型作品採抽樣預覽 · 拖曳旋轉' : '拖曳旋轉視角';
  switchLayer(z);
  renderList();
  schedule(true);
}

async function run(action, failureSuffix = '') {
  if (busy || stroke) return;
  busy = true;
  enable();
  try { await action(); }
  catch (error) { note(error.message + failureSuffix, true); }
  finally { busy = false; enable(); }
}

function openWork(item) {
  return run(async () => {
    note('正在讀取作品…');
    applySnapshot(item, await api('works/' + item.id), work?.id !== item.id);
    note(info.writable ? '已讀取 Senate 作品。' : '目前以唯讀模式開啟。');
  });
}

function refresh() {
  return run(async () => {
    note('正在讀取作品清單…');
    Object.assign(info, await api('works'));
    $('connection').textContent = info.persona + (info.writable ? ' · 本機 CLI' : ' · 唯讀');
    $('new').hidden = !info.writable;
    $('library-warning').hidden = !info.metadataErrors;
    $('library-warning').textContent = info.metadataErrors ? '有 ' + info.metadataErrors + ' 件作品的分類或關聯資料無法完整讀取。' : '';
    renderList();
    const current = info.works.find(item => item.id === work?.id);
    if (current) applySnapshot(current, await api('works/' + current.id), false);
    note(info.works.length ? '' : '建立一件作品後即可開始雕刻。');
  });
}

function save(data) {
  return run(async () => {
    note('正在交給 Senate 儲存…');
    applySnapshot(work, await api('works/' + work.id, data), false);
    note('已儲存並從 Senate 讀回。');
  }, ' 可按「更新」讀回最新作品。');
}

function selectTool(name) {
  tool = name;
  for (const button of document.querySelectorAll('[data-tool]')) {
    button.setAttribute('aria-pressed', String(button.dataset.tool === name));
  }
  schedule();
}

function setColor(index) {
  if (!Number.isInteger(index) || index < 1 || index > 255) index = 146;
  $('color').value = index;
  $('current-swatch').style.backgroundColor = color(index);
}

function point(event, canvas) {
  const rect = canvas.getBoundingClientRect();
  return [event.clientX - rect.left, event.clientY - rect.top];
}

function paint(cx, cy) {
  const radius = (stroke.brush - 1) / 2;
  for (let y = cy - radius; y <= cy + radius; y++) {
    for (let x = cx - radius; x <= cx + radius; x++) {
      if (x < 0 || y < 0 || x >= work.size[0] || y >= work.size[1]) continue;
      const key = cellKey(x, y, z), current = cells.get(key);
      if ((stroke.tool === 'add') === (current !== undefined)) continue;
      if (stroke.cells.size === 4096 && !stroke.cells.has(key)) {
        note('這筆已達 4096 格，放開後可再畫一筆。');
        return;
      }
      stroke.cells.set(key, [x, y, z, stroke.tool === 'add' ? stroke.color : current]);
    }
  }
}

function drawLine(from, to) {
  const dx = to[0] - from[0], dy = to[1] - from[1];
  const steps = Math.max(Math.abs(dx), Math.abs(dy), 1);
  for (let i = 1; i <= steps; i++) paint(Math.round(from[0] + dx * i / steps), Math.round(from[1] + dy * i / steps));
}

slice.canvas.addEventListener('pointerdown', event => {
  if (!work || busy || stroke || pan) return;
  const at = point(event, slice.canvas);
  if (event.button === 2 || event.button === 1) {
    pan = { id: event.pointerId, start: at, initial: slice.pan };
    slice.canvas.setPointerCapture(event.pointerId);
    return;
  }
  if (event.button !== 0) return;
  const [x, y] = slice.cell(...at);
  if (x < 0 || y < 0 || x >= work.size[0] || y >= work.size[1]) return;
  if (tool === 'pick') {
    const index = cells.get(cellKey(x, y, z));
    if (index !== undefined) { setColor(index); selectTool('add'); }
    return;
  }
  if (!info.writable || work.owner.toLowerCase() !== info.persona.toLowerCase()) return;
  const index = Number($('color').value);
  if (tool === 'add' && (!Number.isInteger(index) || index < 1 || index > 255)) {
    note('請輸入 1 至 255 的色號。', true);
    return;
  }
  stroke = { id: event.pointerId, cells: new Map(), tool, color: index, brush: Number($('brush').value), last: [x, y] };
  slice.canvas.setPointerCapture(event.pointerId);
  paint(x, y);
  schedule();
});

slice.canvas.addEventListener('pointermove', event => {
  if (!work) return;
  const [x, y] = point(event, slice.canvas);
  if (pan?.id === event.pointerId) {
    slice.pan = [pan.initial[0] + x - pan.start[0], pan.initial[1] + y - pan.start[1]];
  } else {
    hover = slice.cell(x, y);
    if (stroke?.id === event.pointerId) {
      const next = [Math.min(work.size[0] - 1, Math.max(0, hover[0])),
        Math.min(work.size[1] - 1, Math.max(0, hover[1]))];
      drawLine(stroke.last, next);
      stroke.last = next;
    }
  }
  schedule();
});

function endPointer(event, commit) {
  if (pan?.id === event.pointerId) pan = undefined;
  if (stroke?.id !== event.pointerId) return;
  const done = stroke;
  stroke = undefined;
  schedule();
  if (commit && done.cells.size) save({ tool: done.tool, color: done.color,
    cells: [...done.cells.values()].map(cell => done.tool === 'add' ? cell.slice(0, 3) : cell) });
}

slice.canvas.addEventListener('pointerup', event => endPointer(event, true));
slice.canvas.addEventListener('pointercancel', event => endPointer(event, false));
slice.canvas.addEventListener('lostpointercapture', event => endPointer(event, false));
slice.canvas.addEventListener('pointerleave', () => { hover = undefined; schedule(); });
slice.canvas.addEventListener('contextmenu', event => event.preventDefault());
slice.canvas.addEventListener('wheel', event => {
  if (!work || stroke || pan) return;
  event.preventDefault();
  const [px, py] = point(event, slice.canvas), before = slice.layout();
  slice.zoom = Math.max(.5, Math.min(128, slice.zoom * Math.exp(-event.deltaY * .002)));
  const after = slice.layout(), ratio = after.step / before.step;
  slice.pan[0] += px - after.x - (px - before.x) * ratio;
  slice.pan[1] += py - after.y - (py - before.y) * ratio;
  schedule();
}, { passive: false });

preview.canvas.addEventListener('pointerdown', event => {
  if (!work || event.button !== 0 || rotation) return;
  rotation = { id: event.pointerId, work: work.id, x: event.clientX, base: preview.angle };
  preview.canvas.setPointerCapture(event.pointerId);
});
preview.canvas.addEventListener('pointermove', event => {
  if (rotation?.id !== event.pointerId || rotation.work !== work?.id) return;
  preview.angle = rotation.base + (event.clientX - rotation.x) * .012;
  if (!work.composed) schedule(true);
});
preview.canvas.addEventListener('pointerup', event => {
  if (rotation?.id === event.pointerId && rotation.work === work?.id && work.composed &&
      preview.angle !== rotation.base) void updateComposition();
});
preview.canvas.addEventListener('lostpointercapture', event => {
  if (rotation?.id === event.pointerId) rotation = undefined;
});

for (const button of document.querySelectorAll('[data-tool]')) button.addEventListener('click', () => selectTool(button.dataset.tool));
for (const index of [255, 182, 146, 73, 32, 224, 232, 244, 248, 252, 16, 20, 84, 116, 155, 6, 18, 23, 51, 131]) {
  const button = document.createElement('button');
  button.type = 'button';
  button.style.backgroundColor = color(index);
  button.title = '色號 ' + index;
  button.setAttribute('aria-label', button.title);
  button.addEventListener('click', () => setColor(index));
  $('swatches').append(button);
}
setColor(146);
$('color').addEventListener('change', () => setColor(Number($('color').value)));
$('filter').addEventListener('input', () => { expanded.clear(); renderList(); });
$('work-type').addEventListener('change', () => { expanded.clear(); renderList(); });
$('refresh').addEventListener('click', refresh);
$('new').addEventListener('click', () => {
  $('child-choice').hidden = !work;
  createForm.elements.child.checked = false;
  $('create-error').textContent = '';
  createForm.elements.child.dispatchEvent(new Event('change'));
  $('create').showModal();
});
createForm.elements.child.addEventListener('change', () => {
  const child = createForm.elements.child.checked;
  $('create-cost').textContent = child ? '免費子件 · 隸屬「' + work.title + '」' : '個人作品建立費 10 單位，由 Senate 自動結算。';
  $('confirm-create').textContent = child ? '建立免費子件' : '確認支付並建立';
});
$('cancel-create').addEventListener('click', () => $('create').close());
$('create').addEventListener('cancel', event => { if (busy) event.preventDefault(); });
createForm.addEventListener('submit', event => {
  event.preventDefault();
  if (busy || stroke) return;
  const values = new FormData(createForm);
  const data = { id: values.get('id'), title: values.get('title'), size: ['x', 'y', 'z'].map(axis => Number(values.get(axis))) };
  if (values.has('child')) data.parent = work.id;
  else data.confirm = true;
  $('confirm-create').disabled = $('cancel-create').disabled = true;
  $('create-error').textContent = '';
  void run(async () => {
    let item;
    try { item = await api('works', data); }
    catch (error) { $('create-error').textContent = error.message; return; }
    finally { $('confirm-create').disabled = $('cancel-create').disabled = false; }
    $('create').close();
    createForm.reset();
    $('filter').value = '';
    $('work-type').value = 'all';
    if (data.parent) {
      item.group = work.tags.includes('sub') ? work.group : work.id;
      expanded.set(item.group || '', true);
    }
    info.works.push(item);
    renderList();
    note('已建立作品，正在開啟…');
    applySnapshot(item, await api('works/' + item.id), true);
    note('作品已建立。');
  });
});
$('undo').addEventListener('click', () => save({ tool: 'undo' }));
$('redo').addEventListener('click', () => save({ tool: 'redo' }));
$('fit').addEventListener('click', () => { if (!stroke) { slice.fit(); schedule(); } });
$('turn').addEventListener('click', () => {
  preview.angle += Math.PI / 2;
  if (work?.composed) void updateComposition();
  else schedule(true);
});
$('lower').addEventListener('click', () => { if (!stroke) switchLayer(z - 1); });
$('raise').addEventListener('click', () => { if (!stroke) switchLayer(z + 1); });
$('layer').addEventListener('input', () => { if (!stroke) switchLayer(Number($('layer').value)); });
window.addEventListener('keydown', event => {
  if (!(event.ctrlKey || event.metaKey) || event.key.toLowerCase() !== 'z' ||
      event.target.matches('input, select, textarea') || $('undo').disabled) return;
  event.preventDefault();
  save({ tool: event.shiftKey ? 'redo' : 'undo' });
});
const resize = new ResizeObserver(() => schedule(true));
resize.observe(slice.canvas);
resize.observe(preview.canvas);
enable();
refresh();
