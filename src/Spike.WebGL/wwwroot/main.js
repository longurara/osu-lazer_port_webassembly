import { dotnet } from './_framework/dotnet.js';

const status = document.getElementById('status');
const { getAssemblyExports, getConfig, runMain } = await dotnet.create();
await runMain();
const exports = await getAssemblyExports(getConfig().mainAssemblyName);

let frames = 0, last = performance.now();
function loop(t) {
  exports.Program.Frame(t);
  frames++;
  if (t - last >= 1000) { status.textContent = `fps: ${frames}`; window.__fps = frames; frames = 0; last = t; }
  requestAnimationFrame(loop);
}
requestAnimationFrame(loop);
