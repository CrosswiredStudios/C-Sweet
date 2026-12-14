// Run from any working directory after installing tools/csweet-promo's Playwright.
const { chromium } = require('../../../tools/csweet-promo/node_modules/playwright');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const assert = require('node:assert/strict');
const root = path.resolve(__dirname,'../../..');
const pdf = path.join(root,'output/pdf/C-Sweet-launch-storyboards-v3.pdf');

// Collect the exact local art used by the boards, including CSS contact sheets.
async function standalone(page) {
  const paths = await page.evaluate(()=>[...new Set([
    ...clipPaths,
    ...Array.from(document.images,i=>i.getAttribute('src')),
    ...Array.from(document.querySelectorAll('.still'),s=>s.style.backgroundImage.slice(5,-2))
  ])]);
  const files = {};
  const mime = {'.svg':'svg+xml','.jpg':'jpeg','.png':'png'};
  for (const p of paths) {
    const file = path.resolve(__dirname,p);
    assert.ok(file.startsWith(root+path.sep));
    if (p.endsWith('.mp4')) {
      files[p]='data:video/mp4;base64,'+fs.readFileSync(file).toString('base64');
      continue;
    }
    assert.ok(mime[path.extname(file)]);
    files[p]='data:image/'+mime[path.extname(file)]+';base64,'+fs.readFileSync(file).toString('base64');
  }
  const read = name=>fs.readFileSync(path.join(__dirname,name),'utf8');
  const html = read('index.html')
    .replace('<link rel="stylesheet" href="board.css">',()=>'<style>'+read('board.css')+'</style>')
    .replace('<script src="boards.js"></script>',()=>'<script>window.embeddedMedia='+JSON.stringify(files)+';\n'+read('boards.js')+'</script>')
    .replace('<script src="review.js"></script>',()=>'<script>'+read('review.js')+'</script>')
    .replace('../../../src/CSweet.UI/wwwroot/images/csweet-icon.svg',files['../../../src/CSweet.UI/wwwroot/images/csweet-icon.svg']);
  const dest = path.join(root,'.artifacts/launch-review/C-Sweet-launch-storyboards-v3.html');
  fs.mkdirSync(path.dirname(dest),{recursive:true});
  fs.writeFileSync(dest,html);
  const requests = [];
  const uri = pathToFileURL(dest).href;
  page.on('request',r=>{ if (r.url()!==uri) requests.push(r.url().slice(0,90)); });
  await page.goto(uri);
  assert.deepEqual(requests,[]);
  assert.equal(await page.locator('.film article').count(),72);
  assert.ok(await page.evaluate(()=>Array.from(document.images).every(img=>img.naturalWidth>0)));
  await page.emulateMedia({media:'screen'});
  await checkBooking(page);
  await checkClips(page);
  assert.deepEqual(requests,[]);
  console.log('Verified standalone page with '+paths.length+' embedded assets',dest);
}

async function checkClips(page) {
  const player=page.locator('#reel');
  for(const clip of ['intro','outro']){
    await page.click('.lineup [data-clip="'+clip+'"]');
    if(await player.evaluate(v=>!!v.canPlayType('video/mp4; codecs="avc1.42E01E"'))){
      for(const width of [1920,1080]){
        if(width===1080) await page.click('#orientation');
        await page.waitForFunction(w=>{const v=document.querySelector('#reel');return v.videoWidth===w && v.readyState>=2},width,{timeout:8000});
        assert.ok(Math.abs(await player.evaluate(v=>v.duration)-(clip==='intro'?2:5))<.05);
        console.log('Loaded',clip,width);
      }
    }else console.log('Codec unavailable in test browser');
    await page.click('#closeReel');
  }
}

async function checkBooking(page) {
  const click = step => page.click('#booking [data-next="'+step+'"]');
  await page.click('.walk');
  for (const [start,choice,session] of [['times','afternoon','2 PM'],['times','morning','10 AM'],['full','morning','10 AM']]) {
    await click(start);
    if(start==='full') {
      assert.equal(await page.locator('#booking .sold').innerText(),'2 PM · Full');
      assert.equal(await page.locator('#booking [data-next="afternoon"]').count(),0);
    }
    await click(choice);
    assert.ok((await page.locator('#booking .pay').innerText()).includes(session));
    await click('paid');
    const receipt = await page.locator('#booking .paid').innerText();
    assert.ok(receipt.includes(session) && receipt.includes('$65 paid'));
    await click('shop');
  }
  await page.click('#booking [data-close]');
}
async function verifyAndPrint() {
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ viewport:{width:1440,height:1152} });
    const errors = [];
    page.on('pageerror',e => errors.push(e.message));
    page.on('requestfailed',req => errors.push(req.url()));
    await page.goto(pathToFileURL(path.join(__dirname,'index.html')).href);
    await page.evaluate(() => document.fonts.ready);
    assert.deepEqual(errors,[]);
    assert.equal(await page.locator('.film article').count(),72);
    assert.equal(await page.locator('.gif article').count(),6);
    assert.equal(await page.locator('.sheet').count(),17);
    assert.equal(await page.locator('#A01 time').textContent(),'00:02 – 00:06');
    assert.equal(await page.locator('#A18 time').textContent(),'01:27 – 01:32');
    assert.ok(await page.evaluate(()=>[...document.querySelectorAll('.wordmark')].every(w=>w.textContent==='-Sweet' && w.querySelector('img').alt==='C')));
    assert.deepEqual(await page.evaluate(()=>Array.from(document.querySelectorAll('a[href^="#"]')).filter(a=>!document.getElementById(a.hash.slice(1))).map(a=>a.hash)),[]);
    for (const width of [390,768,1024,1440]) {
      await page.setViewportSize({width,height:1152});
      if (width===390) await checkBooking(page);
      const overflow = await page.evaluate(()=>{
        const bad = [];
        for (const box of document.querySelectorAll('.visual')) {
          const rect = box.getBoundingClientRect();
          for (const item of box.querySelectorAll('img, .pair>div, .super, .qualifier, b, span, strong, small, .pageprop')) {
            const r = item.getBoundingClientRect();
            if (r.left<rect.left-1 || r.right>rect.right+1 || r.top<rect.top-1 || r.bottom>rect.bottom+1)
              bad.push([box.closest('article').id,item.className,item.innerText]);
          }
          const title = box.querySelector('.super');
          if (title && box.querySelector('.pair,.cast')) {
            for (const b of box.querySelectorAll('.pair b,.cast b')) {
              if (b.getBoundingClientRect().bottom>title.getBoundingClientRect().top) bad.push([box.closest('article').id,'label overlap']);
            }
          }
        }
        if (document.body.scrollWidth>innerWidth) bad.push('horizontal scroll');
        return bad;
      });
      assert.deepEqual(overflow,[],'Review layout at '+width+'px. '+JSON.stringify(overflow));
    }
    await page.click('[data-edit="A01"]');
    await page.fill('#super','An edited opening');
    await page.fill('#note','Read it again');
    await page.click('#editor button[type=submit]');
    await page.reload();
    assert.equal(await page.locator('#A01 .super').innerText(),'An edited opening');
    const download = page.waitForEvent('download');
    await page.click('#export');
    assert.match(fs.readFileSync(await (await download).path(),'utf8'),/Read it again/);
    await page.click('[data-edit="A01"]');
    await page.click('#original');
    assert.equal(await page.locator('#A01 .super').innerText(),'Can you send me the link?');
    await page.emulateMedia({media:'print'});
    const heights = await page.evaluate(()=>Array.from(document.querySelectorAll('.sheet')).map(s=>[s.id,s.getBoundingClientRect().height]));
    console.log('Sheet heights', heights);
    await page.evaluate(()=>window.scrollTo(0,0));
    fs.mkdirSync(path.dirname(pdf),{recursive:true});
    await page.pdf({path:pdf,preferCSSPageSize:true,printBackground:true,outline:true,tagged:true});
    console.log('Printed',pdf);
    assert.ok(heights.every(([,h])=>h<=1152),'Review page overflow');
    await standalone(page);
    assert.deepEqual(errors,[]);
  } finally { await browser.close(); }
}
verifyAndPrint().catch(err=>{ console.error(err);process.exitCode=1; });
