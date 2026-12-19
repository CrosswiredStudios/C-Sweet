// Pass --study to inspect key frames without doing a full render.
const {chromium}=require('../../../../tools/csweet-promo/node_modules/playwright');
const {readFileSync:read,mkdirSync,writeFileSync:write}=require('node:fs');
const {spawn,execFileSync:run}=require('node:child_process');
const {once}=require('node:events'),path=require('node:path');
const v2=process.argv.includes('--v2');
const root=path.resolve(__dirname,'../../../..'),work=path.join(root,'.artifacts',v2?'mira-cut-v2':'mira-cut');
const ui=path.join(root,'src/CSweet.UI/wwwroot/images');
const icon=read(path.join(ui,'csweet-icon.svg'),'utf8');
const {shots,duration=92}=JSON.parse(read(path.join(work,'dialogue.json'),'utf8'));
const images={},fps=30;
for(const [k,slug] of Object.entries({chief:'chief-of-staff',cmo:'chief-marketing-officer',social:'social-media-manager',affairs:'chief-business-affairs-officer',formation:'formation-coordinator',dev:'software-developer',qa:'software-qa'})){
  images[k]='data:image/jpeg;base64,'+read(path.join(ui,'agents',slug+'-v1.jpg')).toString('base64');
}
if(v2){
  images.tax='data:image/png;base64,'+read(path.join(ui,'agents/finance-tax-prep-v1.png')).toString('base64');
  images.logo='data:image/svg+xml;base64,'+Buffer.from(icon).toString('base64');
}
for(const [k,slug] of Object.entries({...(v2?{g:'saturdays'}:{}),f:'film',s:'studio',p:'first-class'})){
  images[k]='data:image/png;base64,'+read(path.join(__dirname,'../art',slug+'.png')).toString('base64');
}
for(const [k,d] of [['intro',2],['outro',5]])require('../brand/sound.cjs')(k,d,path.join(work,k+'.s16'));
const study=process.argv.includes('--study');
async function main(){
  const browser=await chromium.launch();
  try{
    const page=await browser.newPage();
    await page.setContent('<canvas width="1920" height="1080"></canvas>');
    for(const f of ['../brand/motion.js','scenes.js',...(v2?['scenes-v2.js']:[])])await page.addScriptTag({path:path.join(__dirname,f)});
    await page.evaluate(async({images,icon,shots,study})=>{
      const canvas=document.querySelector('canvas');
      if(study){canvas.width=960;canvas.height=540}
      const im={};
      for(const k in images){const img=new Image();img.src=images[k];await img.decode();im[k]=img}
      const draw=miraFilm(canvas,im,icon,shots);
      window.render=t=>{
        draw(t);
        return canvas.toDataURL('image/jpeg',.968).split(',')[1];
      };
    },{images,icon,shots,study});
    async function frame(t){return Buffer.from(await page.evaluate(t=>window.render(t),t),'base64')}
    if(study){
      const times=v2?[1.65,...shots.flatMap(s=>[.32,.85].map(p=>s.start+p*(s.end-s.start))),101.66,124.63,131.61]:[1.7,3.6,5.3,7,9.1,13,19.6,24.2,29,31.7,36.3,38.4,40.7,43.05,46.8,49.65,51.3,52.6,53.7,57.5,60.95,65.75,71,74.4,78.6,80,82.1,85,86.95,90.75];
      for(const [i,t] of times.entries())write(path.join(work,'frame-'+String(i).padStart(2,'0')+'.jpg'),await frame(t));
      run('ffmpeg',['-loglevel','error','-y','-i',path.join(work,'frame-%02d.jpg'),'-vf','scale=432:244,tile=3x5:padding=3:color=#fffffc','-frames:v',String(times.length/15),path.join(work,'study-%d.jpg')]);
      return;
    }
    const n=duration*fps;
    const video=path.join(work,'picture.mp4');
    const ff=spawn('ffmpeg',['-loglevel','error','-y','-f','image2pipe','-framerate',String(fps),'-c:v','mjpeg','-i','pipe:0',
      '-an','-c:v','libx264','-threads','6','-crf','15','-preset',v2?'veryfast':'fast','-pix_fmt','yuv420p',
      '-vf','scale=in_range=pc:out_range=tv:out_color_matrix=bt709','-colorspace','bt709','-color_primaries','bt709','-color_trc','bt709',
      '-force_key_frames',shots.map(s=>s.start).join(','),video],{windowsHide:true,stdio:['pipe','ignore','inherit']});
    const done=once(ff,'close');
    try{
      for(let i=0;i<n;i++){
        if(i%(fps*5)===0)console.log(i/fps,'seconds of picture');
        const data=await frame(i/fps);
        if(!ff.stdin.write(data))await once(ff.stdin,'drain');
      }
    }finally{ff.stdin.end()}
    if((await done)[0]!==0)throw Error('Failed to encode');
    console.log('Rendered',n,'frames');
  }finally{await browser.close()}
}
main().catch(e=>{console.error(e);process.exitCode=1});
