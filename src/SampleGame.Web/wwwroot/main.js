import { dotnet } from './_framework/dotnet.js';
import { installOsuWeb, runFrameLoop } from './osu-web.js';

installOsuWeb(document.getElementById('canvas'));

const params = new URLSearchParams(location.search);
const count = params.get('n') ?? '1000';
const map = params.get('map') ?? '';

const { getAssemblyExports, getConfig, runMain } = await dotnet
  .withApplicationArguments(count, map, new URL('.', location.href).href)
  .create();

await runMain();
const exports = await getAssemblyExports(getConfig().mainAssemblyName);

runFrameLoop(() => exports.SampleGame.Web.Program.Frame(), document.getElementById('status'));
