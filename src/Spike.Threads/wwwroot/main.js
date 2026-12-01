import { dotnet } from './_framework/dotnet.js';

globalThis.spike = {
  log: (m) => console.log('[js] ' + m),
  isWindow: () => typeof window !== 'undefined' && typeof document !== 'undefined',
};
console.log('[js] crossOriginIsolated=' + self.crossOriginIsolated);

const mode = new URLSearchParams(location.search).get('mode');
let builder = dotnet;
if (mode) builder = builder.withConfig({ jsThreadBlockingMode: mode });

const runtime = await builder.create();
window.__rt = runtime;
console.log('[js] config jsThreadBlockingMode=' + runtime.getConfig().jsThreadBlockingMode);

const mainPromise = runtime.runMain();
const exports = await runtime.getAssemblyExports(runtime.getConfig().mainAssemblyName);
window.__exports = exports;

let reported = false;
const loop = (t) => {
  try {
    exports.Program.Frame(t);
  } catch (e) {
    if (!reported) { console.log('[js] Frame threw: ' + e.message); reported = true; }
  }
  requestAnimationFrame(loop);
};
requestAnimationFrame(loop);
await mainPromise;
console.log('[js] runMain finished');
