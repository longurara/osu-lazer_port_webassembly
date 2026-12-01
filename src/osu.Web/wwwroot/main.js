import { dotnet } from './_framework/dotnet.js';
import { installOsuWeb, runFrameLoop } from './osu-web.js';

installOsuWeb(document.getElementById('canvas'));

// ---- split resources ---------------------------------------------------
// Static hosts cap file size, so tools/package-site.ps1 splits big runtime files into parts and lists them in
// split-manifest.json ({ "<name>": ["<name>.part0", ...] }). Locally there is no manifest and nothing changes.
const statusEl = document.getElementById('status');
const split = await fetch('split-manifest.json', { cache: 'no-store' })
  .then((r) => (r.ok ? r.json() : {}))
  .catch(() => ({}));

const joinParts = (parts) => {
  let i = 0;
  const stream = new ReadableStream({
    async pull(controller) {
      if (i >= parts.length) return controller.close();
      const part = parts[i++];
      const response = await fetch('_framework/' + part);
      if (!response.ok) return controller.error(new Error(`missing ${part} (${response.status})`));
      if (statusEl) statusEl.textContent = `loading… ${part}`;
      controller.enqueue(new Uint8Array(await response.arrayBuffer()));
    },
  });
  const type = parts[0].includes('.wasm') ? 'application/wasm' : 'application/octet-stream';
  return new Response(stream, { headers: { 'Content-Type': type } });
};

const builder = Object.keys(split).length
  ? dotnet.withResourceLoader((type, name, defaultUri) => {
      const parts = split[name] ?? split[String(defaultUri).split('/').pop().split('?')[0]];
      return parts ? Promise.resolve(joinParts(parts)) : null;
    })
  : dotnet;

const runtime = await builder.create();
const { getAssemblyExports, getConfig, runMain } = runtime;

// ---- persistence -------------------------------------------------------
// osu!'s storage root (WebGameHost.STORAGE_ROOT) lives on IDBFS, so imported beatmaps, settings and the
// database (Realm shim JSON) survive reloads. Changes are flushed to IndexedDB periodically and on page hide.
const FS = runtime.Module.FS;
window.__fs = FS; // debugging aid: inspect logs / storage from devtools
const STORAGE_ROOT = '/osu-web';
let syncing = false;
const sync = (populate) => new Promise((resolve) => {
  if (syncing && !populate) return resolve();
  syncing = true;
  FS.syncfs(populate, (err) => {
    syncing = false;
    if (err) console.warn('[storage] sync failed', err);
    resolve();
  });
});

try {
  FS.mkdir(STORAGE_ROOT);
  FS.mount(FS.filesystems.IDBFS, {}, STORAGE_ROOT);
  await sync(true);
} catch (e) {
  console.warn('[storage] persistent storage unavailable, using memory only', e);
}

setInterval(() => sync(false), 5000);
window.addEventListener('pagehide', () => sync(false));
document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden') sync(false); });

await runMain();
const exports = await getAssemblyExports(getConfig().mainAssemblyName);

runFrameLoop(() => exports.osu.Web.Program.Frame(), statusEl);

// ---- importing ---------------------------------------------------------
const importFile = async (name, blob) => {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  exports.osu.Web.Program.ImportFile(name, bytes);
};

window.addEventListener('dragover', (e) => e.preventDefault());
window.addEventListener('drop', async (e) => {
  e.preventDefault();
  for (const file of e.dataTransfer?.files ?? [])
    await importFile(file.name, file);
});

// Development helper: ?import=<file served by the dev server>
const toImport = new URLSearchParams(location.search).get('import');
if (toImport) {
  const response = await fetch(encodeURIComponent(toImport));
  if (response.ok) await importFile(toImport, await response.blob());
  else console.error(`[import] could not fetch ${toImport}: ${response.status}`);
}
