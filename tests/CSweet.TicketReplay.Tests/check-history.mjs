// Run inside the offline Chromium test image. Each argument is an extracted #16 revision.
import { createRequire, stripTypeScriptTypes } from 'node:module';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { spawnSync } from 'node:child_process';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { performance } from 'node:perf_hooks';

const { chromium } = createRequire('/opt/browser/package.json')('playwright');
const browser = await chromium.launch({executablePath: process.env.CHROMIUM_PATH,
  args: ['--no-sandbox', '--enable-unsafe-swiftshader']});
try {
  for (const directory of process.argv.slice(2)) {
    const started = performance.now();
    const root = resolve(directory);
    const build = spawnSync(join(root, 'node_modules/.bin/vite'), ['build'], {cwd: root, encoding: 'utf8'});
    if (build.status !== 0) throw Error(build.stderr);
    const fixtureModule = stripTypeScriptTypes(await readFile(join(root,'src/scenario/scenario-harness.ts'),'utf8'));
    const server = createServer(async (req, res) => {
      const path = new URL(req.url, 'http://localhost').pathname;
      if (path === '/installed-fixture.mjs')
        return res.writeHead(200, {'Content-Type':'text/javascript'}).end(fixtureModule);
      const file = resolve(root, 'dist', '.' + (path === '/' ? '/index.html' : path));
      if (!file.startsWith(join(root, 'dist') + '/')) return res.writeHead(403).end();
      try {
        const bytes = await readFile(file);
        res.writeHead(200, {'Content-Type': file.endsWith('.js') ? 'text/javascript' :
          file.endsWith('.css') ? 'text/css' : 'text/html'}).end(bytes);
      } catch { res.writeHead(404).end(); }
    });
    await new Promise(done => server.listen(0, '127.0.0.1', done));
    const url = 'http://127.0.0.1:' + server.address().port + '/';
    const page = await browser.newPage();
    try {
      const runner = await import(pathToFileURL(join(root, 'scripts/verify-scenario-harness.mjs')));
      await page.goto(url);
      const behavior = await page.evaluate(async () => {
        const {installScenarioHarness} = await import('/installed-fixture.mjs');
        const canvas = document.querySelector('canvas');
        const hook = installScenarioHarness(canvas,canvas.getContext('webgl2'),
          {seed:123,initialFixture:{seed:123,ball:{x:71}}});
        const installed = JSON.stringify(hook.getState().fixture);
        hook.setFixture({ball:{x:100}});
        const partial = hook.getState();
        hook.emit({type:'benchmark'});
        const event = hook.getState().events.at(-1)?.type === 'benchmark';
        hook.reset();
        const reset = JSON.stringify(hook.getState().fixture) === installed && hook.getState().events.length === 0;
        hook.setFixture({paddle:{x:10,width:96}});
        const before = JSON.stringify(hook.getState());
        let bounds;
        try {
          hook.setFixture({paddle:{width:960}});
          const {x,width} = hook.getState().paddle;
          bounds = width === 960 && x === 0;
        } catch { bounds = JSON.stringify(hook.getState()) === before; }
        return {partial:partial.seed === 123 && partial.ball.x === 100, event, reset, bounds};
      });
      const controls = {};
      const cdp = await page.context().newCDPSession(page);
      await cdp.send('Network.enable');
      const requests = [];
      cdp.on('Network.requestWillBeSent', e => {
        const resource = new URL(e.request.url);
        if (resource.protocol === 'http:' || resource.protocol === 'https:') requests.push({
          path:resource.pathname, sameOrigin:resource.origin === new URL(url).origin,
          initiatorType:e.initiator.type, source:'cdp'
        });
      });
      for (const fault of ['clean','hidden-event','boolean-coordinate','late-media']) {
        requests.length = 0;
        await page.goto(url);
        await page.evaluate(mode => {
          const original = window.prismBreakScenario;
          if (mode === 'clean') return;
          let changed = false;
          window.prismBreakScenario = new Proxy(original, {get(target,key) {
            if (key === 'getState') return () => {
              const state = target.getState();
              if (mode === 'hidden-event') return Object.freeze({...state, events:Object.freeze([])});
              if (mode === 'boolean-coordinate' && !changed) {
                const ball = Object.freeze({...state.ball, x:true});
                return Object.freeze({...state, ball, fixture:Object.freeze({...state.fixture, ball})});
              }
              return state;
            };
            if (key === 'setFixture') return (...args) => { changed = true; return target.setFixture(...args); };
            if (key === 'emit' && mode === 'late-media') return (...args) => {
              void fetch('/benchmark-audio.ogg');
              return target.emit(...args);
            };
            return Reflect.get(target,key);
          }});
        }, fault);
        const payload = await page.evaluate(runner.SCENARIO_PAGE_PROBE);
        payload.networkRequests = [...requests];
        try { runner.assertScenarioHarness(payload,url); controls[fault] = 'passed'; }
        catch (error) { controls[fault] = String(error.message).split('\n')[0].split(' at http')[0].slice(0,160); }
        if (fault === 'clean' && controls.clean !== 'passed') throw Error('Clean verifier failed: '+ controls.clean);
      }
      const cli = spawnSync(process.execPath, ['scripts/verify-scenario-harness.mjs','--page-dir','--broken-fixture'],
        {cwd:root, encoding:'utf8',timeout:10000});
      const flagRejectedAtParse = cli.status === 1 && /--page-dir requires a directory path, not the option/.test(cli.stderr);
      console.log(JSON.stringify({directory, behavior, controls, flagRejectedAtParse, seconds:(performance.now()-started)/1000}));
    } finally {
      await page.close();
      server.closeAllConnections();
      await new Promise(done => server.close(done));
    }
  }
} finally { await browser.close(); }
