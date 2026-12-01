// Minimal static server for .NET browser-wasm builds.
// Usage: node tools/serve.mjs <port> <root> [<root2> ...]  (first root that has the file wins)
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';

const [, , portArg, ...roots] = process.argv;
const port = Number(portArg) || 8080;
const types = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.mjs': 'text/javascript',
  '.wasm': 'application/wasm', '.json': 'application/json', '.dll': 'application/octet-stream',
  '.pdb': 'application/octet-stream', '.dat': 'application/octet-stream', '.css': 'text/css',
  '.png': 'image/png', '.mp3': 'audio/mpeg', '.ogg': 'audio/ogg', '.wav': 'audio/wav',
};

http.createServer((req, res) => {
  let rel = decodeURIComponent(new URL(req.url, 'http://x').pathname);
  if (rel.endsWith('/')) rel += 'index.html';
  for (const root of roots) {
    let abs = path.resolve(root, '.' + rel);
    if (!abs.startsWith(path.resolve(root))) break;
    if (!(fs.existsSync(abs) && fs.statSync(abs).isFile()) && fs.existsSync(abs + '.html')) abs += '.html'; // like Vercel cleanUrls
    if (fs.existsSync(abs) && fs.statSync(abs).isFile()) {
      res.writeHead(200, {
        'Content-Type': types[path.extname(abs)] ?? 'application/octet-stream',
        'Cache-Control': 'no-store',
      });
      fs.createReadStream(abs).pipe(res);
      return;
    }
  }
  res.writeHead(404); res.end('not found');
}).listen(port, () => console.log(`serving ${roots.join(', ')} on http://localhost:${port}`));
