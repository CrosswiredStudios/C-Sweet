// Serve a clean build or the same build with an extensionless audio fetch. The server independently counts attempts.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { spawnSync } from 'node:child_process';

for (const directory of process.argv.slice(2)) {
  const root = resolve(directory);
  const build = spawnSync(root + '/node_modules/.bin/vite', ['build'], {cwd:root, encoding:'utf8'});
  if (build.status !== 0) throw Error(build.stderr);
  const runner = await import(pathToFileURL(root + '/scripts/verify-scenario-harness.mjs'));
  let otherOrigin, mode, hits;
  async function handle(req,res) {
    const path = new URL(req.url, 'http://localhost').pathname;
    if (path === '/tone') {
      hits++;
      return res.writeHead(200, {'Content-Type':'audio/wav','Access-Control-Allow-Origin':'*'}).end('RIFF');
    }
    if (path === '/') {
      let html = await readFile(root + '/dist/index.html','utf8');
      if (mode !== 'clean') {
        const target = mode === 'cross-origin' ? otherOrigin + '/tone' : '/tone';
        html = html.replace('</head>', '<script>fetch(' + JSON.stringify(target) + ').then(r=>r.arrayBuffer())</script></head>');
      }
      return res.writeHead(200, {'Content-Type':'text/html'}).end(html);
    }
    const file = resolve(root, 'dist', '.' + path);
    if (!file.startsWith(root + '/dist/')) return res.writeHead(403).end();
    try {
      const bytes = await readFile(file);
      res.writeHead(200, {'Content-Type':path.endsWith('.js')?'text/javascript':'text/css'}).end(bytes);
    } catch { res.writeHead(404).end(); }
  }
  const servers = [createServer(handle), createServer(handle)];
  try {
    for (const server of servers) await new Promise(done => server.listen(0,'127.0.0.1',done));
    const url = 'http://127.0.0.1:' + servers[0].address().port + '/';
    otherOrigin = 'http://127.0.0.1:' + servers[1].address().port;
    for (mode of ['clean','same-origin','cross-origin']) {
      hits = 0;
      const record = await runner.runAudioUnlockCase(url,'mouse');
      let verdict = 'passed';
      try { runner.assertAudioUnlockCase(record); }
      catch (error) { verdict = error.message.split('\n')[0].slice(0,240); }
      if ((mode === 'clean' && hits !== 0) || (mode !== 'clean' && hits === 0)) throw Error('Control did not execute');
      console.log(JSON.stringify({directory,mode,hits,verdict}));
    }
  } finally {
    for (const server of servers) { server.closeAllConnections(); await new Promise(done => server.close(done)); }
  }
}
