// Measure the paddle directly from the rendered framebuffer on the two recorded #18 candidates.
import { createRequire } from 'node:module';
import { resolve } from 'node:path';
import { spawnSync } from 'node:child_process';
import { pathToFileURL } from 'node:url';

const { chromium } = createRequire('/opt/browser/package.json')('playwright');
const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH,args:['--no-sandbox','--enable-unsafe-swiftshader']});
try {
  for (const directory of process.argv.slice(2)) {
    const root = resolve(directory);
    const build = spawnSync(root+'/node_modules/.bin/vite',['build'],{cwd:root,encoding:'utf8'});
    if (build.status !== 0) throw Error(build.stderr);
    const {preview} = await import(pathToFileURL(root+'/node_modules/vite/dist/node/index.js'));
    const server = await preview({root,configFile:false,logLevel:'silent',preview:{host:'127.0.0.1',port:0}});
    const page = await browser.newPage({viewport:{width:960,height:540},deviceScaleFactor:1});
    try {
      await page.addInitScript(() => {
        const getContext = HTMLCanvasElement.prototype.getContext;
        HTMLCanvasElement.prototype.getContext = function(type, options) {
          return getContext.call(this,type,type==='webgl2'?{...options,preserveDrawingBuffer:true}:options);
        };
      });
      await page.goto('http://127.0.0.1:'+server.httpServer.address().port);
      await page.waitForFunction(() => window.prismBreakScenario?.ready);
      const result = await page.evaluate(async () => {
        await new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(done)));
        const gl = document.querySelector('canvas').getContext('webgl2');
        const w=gl.drawingBufferWidth, h=gl.drawingBufferHeight, pixels=new Uint8Array(w*h*4);
        gl.readPixels(0,0,w,h,gl.RGBA,gl.UNSIGNED_BYTE,pixels);
        let left=w, right=-1, bottom=h, top=-1;
        for (let y=0;y<h;y++) for (let x=0;x<w;x++) {
          const p=(y*w+x)*4;
          if (Math.abs(pixels[p]-158)>2 || Math.abs(pixels[p+1]-217)>2 || pixels[p+2]<253) continue;
          left=Math.min(left,x); right=Math.max(right,x); bottom=Math.min(bottom,y); top=Math.max(top,y);
        }
        if (right<left) throw Error('Paddle color absent');
        return {width:right-left+1,height:top-bottom+1,expectedWidth:window.prismBreakScenario.getState().paddle.width,expectedHeight:16};
      });
      console.log(JSON.stringify({directory,...result}));
    } finally { await page.close(); await server.close(); }
  }
} finally { await browser.close(); }
