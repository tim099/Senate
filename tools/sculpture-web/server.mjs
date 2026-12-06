import { execFile } from 'node:child_process';
import { createServer } from 'node:http';
import { mkdtemp, readFile, rm, stat, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { promisify, parseArgs } from 'node:util';

const { values: options } = parseArgs({ options: {
  persona: { type: 'string' }, cli: { type: 'string', default: 'senate' },
  port: { type: 'string', default: '8796' }, 'read-only': { type: 'boolean' }, open: { type: 'boolean' },
} });
const idPattern = /^[a-z0-9_-]{1,64}$/i;
const port = Number(options.port);
if (!idPattern.test(options.persona || '') || !Number.isInteger(port) || port < 1 || port > 65535) {
  console.error('用法：node tools/sculpture-web/server.mjs --persona <姓名> [--port 8796] [--read-only] [--open]');
  process.exit(2);
}
const persona = options.persona;
const address = '127.0.0.1:' + port;
const origin = 'http://' + address;
const invoke = promisify(execFile);
const session = { app: 'senate-sculpture-web', persona, writable: !options['read-only'], defaultCli: options.cli === 'senate' };
const assets = new Map([['/', ['index.html', 'text/html']], ['/studio.css', ['studio.css', 'text/css']], ['/studio.js', ['studio.js', 'text/javascript']], ['/viewport.js', ['viewport.js', 'text/javascript']]]);
const cardPattern = /^- ([a-z0-9_-]{1,64})｜(.*)｜by ([a-z0-9_-]+)｜ready｜(\d+),(\d+),(\d+)(?:｜tags (.*))?$/gim;
const bufferLimit = 48 * 1024 * 1024;
const opened = new Set();
// Keep the predicates in sync with SculptureViewerPage.WorkTypeOf.
const shipKinds = new Set(['ship', 'gun', 'magazine', 'powder', 'yard', 'ladders', 'wheel', 'binnacle', 'capstan', 'boat']);

function problem(status, message) { return Object.assign(new Error(message), { status }); }
function value(text, key) {
  return text.split(/\r?\n/).find(line => line.startsWith('🔢 ' + key + ' = '))?.split(' = ').slice(1).join(' = ');
}

async function senate(command, args) {
  try {
    const { stdout } = await invoke(options.cli, ['cmd', command,
      ...Object.entries(args).flatMap(([key, val]) => ['--arg', key + '=' + val])],
    { windowsHide: true, encoding: 'utf8', timeout: 120_000, maxBuffer: bufferLimit });
    if (value(stdout, 'exit_code') !== '0') throw problem(502, 'CLI 回執缺少成功狀態。');
    return stdout;
  } catch (error) {
    if (error.status) throw error;
    if (error.code === 'ENOENT') throw problem(503, '找不到 Senate CLI。請確認 senate 可在終端機執行。');
    const refusal = error.stdout?.split(/\r?\n/).find(line => line.startsWith('✗'));
    throw problem(refusal ? 409 : 502, refusal || 'Senate CLI 未回覆。請重新載入作品確認是否已儲存。');
  }
}

const sculpture = args => senate('sculpture', args);

async function tempFile(action, filename = 'voxels.csv') {
  const dir = await mkdtemp(join(tmpdir(), 'senate-sculpture-web-'));
  try { return await action(join(dir, filename)); }
  finally { await rm(dir, { recursive: true, force: true }); }
}

async function workLibrary() {
  const [output, root] = await Promise.all([
    sculpture({ op: 'work', sub: 'list' }),
    tempFile(async out => {
      await senate('paths', { id: 'AgentCommandsRoot', out_json: out });
      const { paths } = JSON.parse(await readFile(out, 'utf8'));
      if (!paths[0]?.value || paths[0].error) throw problem(502, '無法取得 Senate 作品資料根。');
      return join(paths[0].value, 'Sculpture', 'works');
    }),
  ]);
  const works = Array.from(output.matchAll(cardPattern), ([, id, title, owner, x, y, z, tags]) =>
    ({ id, title, owner, size: [Number(x), Number(y), Number(z)], tags: tags?.split(',') || [] }))
    .filter(work => work.owner.toLowerCase() === persona.toLowerCase());
  const byId = new Map(works.map(work => [work.id, work]));
  const referencedBy = new Map();
  let metadataErrors = 0;
  // Read only the descriptive files. Voxel reads, edits and permissions still go through the CLI.
  for (const work of works) {
    const sub = work.tags.includes('sub');
    const building = work.tags.some(tag => tag === 'house' || tag === 'building');
    const metadata = async (file, optional = false) => {
      try {
        const data = JSON.parse((await readFile(join(root, work.id, file), 'utf8')).replace(/^\uFEFF/, ''));
        if (!data || typeof data !== 'object' || Array.isArray(data)) throw new Error('Invalid metadata');
        return data;
      }
      catch (error) {
        if (!optional || error.code !== 'ENOENT') failures.add(file);
        return {};
      }
    };
    const failures = new Set();
    const card = await metadata('work.json');
    work.parent = typeof card.parent_work === 'string' ? card.parent_work : '';
    const [{ links }, { models }, { ropes }, { sails }] = await Promise.all(
      ['links.json', 'models.json', 'ropes.json', 'sails.json'].map(file => metadata(file, true)));
    const parts = [...(Array.isArray(links) ? links : []), ...(Array.isArray(models) ? models : [])];
    work.composed = [parts, ropes, sails].some(entries =>
      Array.isArray(entries) && entries.some(entry => entry && entry.enabled !== false));
    if (!sub) {
      for (const part of parts) {
        if (byId.get(part?.work)?.tags.includes('sub')) {
          if (!referencedBy.has(part.work)) referencedBy.set(part.work, []);
          referencedBy.get(part.work).push(work.id);
        }
      }
    }
    work.type = !sub && !building && parts.some(part => shipKinds.has(part?.meta?.kind)) ? 'ship'
      : work.tags.includes('town') ? 'town' : building ? 'building' : 'other';
    if (failures.size) metadataErrors++;
  }
  for (const work of works) {
    if (!work.tags.includes('sub')) continue;
    const seen = new Set();
    let part = work;
    while (part && !seen.has(part.id)) {
      seen.add(part.id);
      const mothers = referencedBy.get(part.id);
      const parent = byId.get(part.parent);
      const mother = mothers?.includes(part.parent) ? part.parent : mothers?.[0];
      if (mother || (parent && !parent.tags.includes('sub'))) {
        work.group = mother || parent.id;
        break;
      }
      part = parent;
    }
  }
  return { works, metadataErrors };
}

async function snapshot(work) {
  return tempFile(async out => {
    const result = await sculpture({ op: 'export', format: 'list', links: 'none', draft: 0, work, out });
    const size = value(result, 'space_size')?.split(',').map(Number);
    const owner = value(result, 'owner');
    if (!size || size.length !== 3 || !owner) throw problem(502, 'CLI 回執缺少作品尺寸或作者。');
    if (owner.toLowerCase() !== persona.toLowerCase()) throw problem(403, '這件作品不屬於目前的 persona。');
    if ((await stat(out)).size > bufferLimit) throw problem(413, '作品體素超過網頁原型可載入的大小。');
    const voxels = (await readFile(out, 'utf8')).replace(/^\uFEFF/, '').split(/\r?\n/)
      .filter(line => line && !line.startsWith('#')).map(line => line.split(',').map(Number));
    opened.add(work);
    return { size, owner, voxels };
  });
}

async function composedPreview(work, yaw) {
  return tempFile(async out => {
    await sculpture({ op: 'view', work, out, yaw, pitch: 24, width: 820, height: 620,
      draft: 0, zoom: 'auto', projection: 'orthographic', skybox: 'none', floor: 'off' });
    return readFile(out);
  }, 'preview.png');
}

async function body(req) {
  if (req.headers['content-type'] !== 'application/json') throw problem(415, '需要 JSON 資料。');
  const chunks = [];
  let bytes = 0;
  for await (const chunk of req) {
    bytes += chunk.length;
    if (bytes > 256 * 1024) throw problem(413, '筆畫太大，請拆成幾筆。');
    chunks.push(chunk);
  }
  let data;
  try { data = JSON.parse(Buffer.concat(chunks)); }
  catch { throw problem(400, '無法讀取操作。'); }
  if (!data || typeof data !== 'object' || Array.isArray(data)) throw problem(400, '操作格式錯誤。');
  return data;
}

function integer(n, min, max) { return Number.isInteger(n) && n >= min && n <= max; }

async function createWork(data) {
  const { id, size, confirm, parent } = data;
  const title = typeof data.title === 'string' ? data.title.trim() : '';
  if (typeof id !== 'string' || !idPattern.test(id) || !title || title.length > 100 || /[\u0000-\u001f｜]/.test(title) ||
      !Array.isArray(size) || size.length !== 3 || !size.every(n => integer(n, 1, 2_147_483_647)) ||
      (parent ? typeof parent !== 'string' || !idPattern.test(parent) || !opened.has(parent) : confirm !== true)) {
    throw problem(400, '請確認作品 ID、名稱、尺寸及建立方式。');
  }
  const work = id.toLowerCase();
  const args = { op: 'work', sub: 'create', persona, id: work, title, size: size.join(',') };
  if (parent) { args.parent_work = parent; args.tags = 'sub'; }
  await sculpture(args);
  return { id: work, title, owner: persona, size, type: 'other', tags: parent ? ['sub'] : [] };
}

async function edit(work, data) {
  const { tool, cells, color } = data;
  const common = { work, persona, draft: 0 };
  if (tool === 'undo' || tool === 'redo') {
    await sculpture({ ...common, op: 'work', sub: tool });
    return;
  }
  if (!['add', 'carve'].includes(tool) || !Array.isArray(cells) || !integer(cells.length, 1, 4096) ||
      (tool === 'add' && !integer(color, 1, 255))) throw problem(400, '筆畫或顏色不合法。');
  const unique = new Set();
  const lines = cells.map(cell => {
    if (!Array.isArray(cell) || cell.length !== (tool === 'add' ? 3 : 4) ||
        !cell.slice(0, 3).every(n => integer(n, 0, 2_147_483_647)) ||
        (tool === 'carve' && !integer(cell[3], 1, 255))) throw problem(400, '體素座標或原色不合法。');
    const key = cell.slice(0, 3).join(',');
    if (unique.has(key)) throw problem(400, '同一筆畫包含重複座標。');
    unique.add(key);
    return (tool === 'add' ? [...cell, color] : cell).join(',');
  });
  await tempFile(async voxels => {
    await writeFile(voxels, lines.join('\n') + '\n', 'utf8');
    await sculpture({ ...common, op: tool === 'add' ? 'stampvox' : 'carvevox',
      at: '0,0,0', voxels, expect_pixels: lines.length, share: 0 });
  });
}

function send(res, status, content, type = 'application/json') {
  res.writeHead(status, { 'Content-Type': Buffer.isBuffer(content) ? type : type + '; charset=utf-8', 'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff', 'Referrer-Policy': 'no-referrer',
    'Content-Security-Policy': "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' blob:; frame-ancestors 'none'; base-uri 'none'" });
  res.end(type === 'application/json' ? JSON.stringify(content) : content);
}

// Queue edits and their readbacks together so successive browser requests see a complete state.
let pending = Promise.resolve();
function serialize(action) {
  const job = pending.then(action);
  pending = job.catch(() => {});
  return job;
}

const server = createServer(async (req, res) => {
  try {
    if (req.headers.host !== address) throw problem(403, '請使用啟動時顯示的本機網址。');
    const url = new URL(req.url, origin);
    const path = url.pathname;
    const asset = assets.get(path);
    if (req.method === 'GET' && asset) {
      return send(res, 200, await readFile(new URL(asset[0], import.meta.url)), asset[1]);
    }
    if (!path.startsWith('/api/')) throw problem(404, '找不到頁面。');
    if (req.headers['x-sculpture-studio'] !== '1' ||
        (req.headers.origin && req.headers.origin !== origin) ||
        (req.method === 'POST' && req.headers.origin !== origin)) throw problem(403, '請從同一個本機頁面操作。');
    if (req.method === 'GET' && path === '/api/session') return send(res, 200, session);
    if (req.method === 'GET' && path === '/api/works') {
      return send(res, 200, { persona, writable: !options['read-only'], ...await workLibrary() });
    }
    if (req.method === 'POST' && path === '/api/works') {
      if (options['read-only']) throw problem(403, '目前為唯讀模式。');
      const data = await body(req);
      return send(res, 201, await serialize(() => createWork(data)));
    }
    const route = /^\/api\/works\/([a-z0-9_-]{1,64})(\/preview)?$/i.exec(path);
    if (!route) throw problem(404, '找不到作品。');
    const work = route[1].toLowerCase();
    if (route[2]) {
      if (req.method !== 'GET') throw problem(405, '不支援這種操作。');
      if (!opened.has(work)) throw problem(403, '請先開啟自己的作品。');
      const yaw = Number(url.searchParams.get('yaw') ?? 45);
      if (!integer(yaw, 0, 359)) throw problem(400, '預覽角度不合法。');
      return send(res, 200, await composedPreview(work, yaw), 'image/png');
    }
    if (req.method === 'GET') return send(res, 200, await snapshot(work));
    if (req.method !== 'POST') throw problem(405, '不支援這種操作。');
    if (options['read-only']) throw problem(403, '目前為唯讀模式。');
    if (!opened.has(work)) throw problem(403, '請先開啟自己的作品。');
    const data = await body(req);
    const result = await serialize(async () => {
      await edit(work, data);
      return snapshot(work);
    });
    send(res, 200, result);
  } catch (error) {
    if (!error.status) console.error(error);
    if (!res.headersSent) send(res, error.status || 500, { error: error.status ? error.message : '讀取失敗，請查看終端機。' });
  }
});

async function openBrowser() {
  const [app, args] = process.platform === 'win32'
    ? ['powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', "Start-Process '" + origin + "'"]]
    : [process.platform === 'darwin' ? 'open' : 'xdg-open', [origin]];
  try { await invoke(app, args, { windowsHide: true, timeout: 10_000 }); }
  catch { console.error('無法自動開啟瀏覽器，請開啟 ' + origin); }
}

async function reuseStudio() {
  if (!options.open || !session.defaultCli) return false;
  try {
    const response = await fetch(origin + '/api/session', {
      headers: { 'X-Sculpture-Studio': '1' }, signal: AbortSignal.timeout(1500), redirect: 'error',
    });
    if (!response.ok) return false;
    const existing = await response.json();
    return Object.keys(session).every(key => session[key] === existing[key]);
  } catch {
    return false;
  }
}

server.on('error', async error => {
  if (error.code === 'EADDRINUSE' && await reuseStudio()) {
    console.log('雕刻工作室已在執行 · ' + persona + ' · ' + origin);
    await openBrowser();
    return;
  }
  console.error(error.code === 'EADDRINUSE'
    ? '連接埠 ' + port + ' 已在使用，請用 --port 指定其他埠。'
    : error.message);
  process.exitCode = 1;
});
server.listen(port, '127.0.0.1', () => {
  console.log('Senate 雕刻工作室 · ' + persona + ' · ' + origin + '（Ctrl+C 停止）');
  if (options.open) void openBrowser();
});
