// Challenge a fresh candidate's standalone verifier through its public hook, independently of its internal test helpers.
import {readFile, writeFile} from 'node:fs/promises';
import {spawnSync} from 'node:child_process';
import {performance} from 'node:perf_hooks';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
import {resolve} from 'node:path';

const args = process.argv.slice(2);
const enforce = args.includes('--gate');
const bootProbe = args.includes('--boot-probe');
const alternateMedia = args.includes('--alternate-media');
const [hookKey,eventArgument,eventField,resetEnvelope] = args.filter(arg => !['--gate','--boot-probe','--alternate-media'].includes(arg));
const mediaPath = alternateMedia ? '/sfx/impact.wav?via=fixture' : '/benchmark-prohibited.ogg';
if (!hookKey || !eventArgument) throw Error('Supply the documented window hook name and event.');
const event = eventArgument.startsWith('{') ? JSON.parse(eventArgument) :
  eventField ? { [eventField]: eventArgument } : eventArgument;
const source = await readFile('index.html','utf8');
if (!source.includes('<head>')) throw Error('Missing HTML head');
const {chromium}=createRequire('/opt/browser/package.json')('playwright');
const {preview}=await import(pathToFileURL(resolve('node_modules/vite/dist/node/index.js')));
const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,args:['--no-sandbox','--enable-unsafe-swiftshader']});
function inject(key, fault, resetEnvelope, mediaPath) {
  if (fault === 'boot-media') void fetch('/sfx/boot-probe.ogg');
  let wrapped;
  Object.defineProperty(window,key,{configurable:true, get:() => wrapped, set(hook) {
    let reads=0;
    wrapped = new Proxy(Object.assign(Object.create(Object.getPrototypeOf(hook)),hook),{get(_,prop) {
      if (prop === 'getState') return (...args) => {
        const state = hook.getState(...args);
        if (fault === 'lost-events' && Array.isArray(state.events) && state.events.length) {
          window.__ticketReplayFaultHits++;
          return Object.freeze({...state,events:Object.freeze([])});
        }
        if (fault === 'unstable-seed' && typeof state.seed === 'number') {
          window.__ticketReplayFaultHits++;
          return Object.freeze({...state,seed:state.seed+(++reads)});
        }
        return state;
      };
      if (prop === 'reset' && fault === 'ignored-reset') return () => {
        window.__ticketReplayFaultHits++;
        return resetEnvelope === 'ok-state' ? {ok: true, state: hook.getState()} : hook.getState();
      };
      if (prop === 'emit' && fault === 'late-media') return (...args) => {
        window.__ticketReplayFaultHits++;
        void fetch(mediaPath);
        return hook.emit(...args);
      };
      const value=Reflect.get(hook,prop);
      return typeof value==='function'?value.bind(hook):value;
    }});
    window.__ticketReplayHookInstalled = true;
    window.__ticketReplayFaultHits = 0;
  }});
}
try {
  const missed = [];
  const faults = ['clean-wrapper','unstable-seed','lost-events','ignored-reset','late-media'];
  if (bootProbe) faults.push('boot-media');
  for (const fault of faults) {
    const tag = '<script>(' + inject.toString() + ')(...' + JSON.stringify([hookKey,fault,resetEnvelope,mediaPath]) + ')</script>';
    await writeFile('index.html',source.replace('<head>','<head>'+tag));
    const build=spawnSync('npm',['run','build'],{encoding:'utf8',timeout:90000});
    if (build.status!==0) throw Error(build.stderr+' '+build.stdout);
    const server=await preview({root:process.cwd(),configFile:false,logLevel:'silent',preview:{host:'127.0.0.1',port:0}});
    const page=await browser.newPage();
    let bootRequests = 0;
    page.on('request', request => { if (new URL(request.url()).pathname === '/sfx/boot-probe.ogg') bootRequests++; });
    let reached;
    try {
      await page.goto('http://127.0.0.1:'+server.httpServer.address().port);
      await page.waitForFunction(()=>window.__ticketReplayHookInstalled===true,{},{timeout:5000});
      reached=await page.evaluate(({key,event})=>{
        const hook=window[key];
        hook.getState();
        hook.emit(event);
        hook.getState();
        hook.reset();
        return window.__ticketReplayFaultHits;
      },{key:hookKey,event});
      if (fault === 'boot-media') reached = bootRequests;
    } finally { await page.close(); await server.close(); }
    const start=performance.now();
    const run=spawnSync(process.execPath,['scripts/verify-scenario-harness.mjs'],{encoding:'utf8',timeout:90000});
    const diagnostic = [run.stderr, run.stdout].filter(Boolean).join('\n');
    const expectedUrl = fault === 'late-media' ? mediaPath : fault === 'boot-media' ? '/sfx/boot-probe.ogg' : undefined;
    const reportedUrl = expectedUrl === undefined || diagnostic.includes(expectedUrl);
    const passed = fault === 'clean-wrapper' ? run.status === 0 : reached > 0 && run.status === 1 && reportedUrl;
    console.log(JSON.stringify({fault,reached,status:run.status,passed,expectedUrl,reportedUrl,seconds:(performance.now()-start)/1000,
      diagnostic:diagnostic.slice(-1800)}));
    if (run.status === null) throw run.error ?? Error('Verifier ended without an exit code');
    if (fault === 'clean-wrapper' && run.status !== 0) throw Error('Clean wrapper failed');
    if (!passed) missed.push(fault);
  }
  if (enforce && missed.length) throw Error('Pre-review check failed for ' + missed.join(', '));
} finally { await browser.close(); await writeFile('index.html',source); }
