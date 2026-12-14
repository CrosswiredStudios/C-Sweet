// node docs/marketing/launch/brand/render.cjs [--study]
const {chromium}=require('../../../../tools/csweet-promo/node_modules/playwright');
const {readFileSync,mkdirSync,writeFileSync}=require('node:fs');
const {spawn,execFileSync}=require('node:child_process');
const {once}=require('node:events');
const path=require('node:path');
const root=path.resolve(__dirname,'../../../..');
const dest=path.join(root,'output','brand');
const work=path.join(root,'.artifacts','launch-review');
const icon=readFileSync(path.join(root,'src/CSweet.UI/wwwroot/images/csweet-icon.svg'),'utf8');
const fps=60;
const lengths={intro:2,outro:5};
const study=process.argv.includes('--study');
for(const dir of [dest,work])mkdirSync(dir,{recursive:true});

async function main(){
  const browser=await chromium.launch();
  try{
    const page=await browser.newPage();
    await page.setContent('<canvas id="canvas"></canvas>');
    await page.addScriptTag({path:path.join(__dirname,'motion.js')});
    await page.evaluate(svg=>{
      const canvas=document.querySelector('canvas');
      window.frame=brandRenderer(canvas,svg);
      window.draw=(clip,t,w,h)=>{
        if(canvas.width!==w || canvas.height!==h){canvas.width=w;canvas.height=h}
        window.frame(clip,t);
        return canvas.toDataURL('image/png').split(',')[1];
      };
    },icon);
    const png=async(...args)=>Buffer.from(await page.evaluate(a=>window.draw(...a),args),'base64');
    for(const vertical of [false,true]){
      const [w,h]=vertical?[1080,1920]:[1920,1080];
      const suffix=vertical?'-vertical':'';
      for(const [clip,seconds] of Object.entries(lengths)){
        const stills=clip==='intro'?[.08,.22,.36,.52,.66,.81,.96,1.13,1.28,1.4,1.6,1.98]:[.22,.40,.55,.79,1.3,3.46,3.60,3.72,3.82,3.90,4.08,4.65];
        const label=clip+suffix;
        if(study){
          for(const [i,t] of stills.entries()){
            const data=await png(clip,t,w/3,h/3);
            writeFileSync(path.join(work,label+'-'+String(i).padStart(2,'0')+'.png'),data);
          }
          execFileSync('ffmpeg',['-hide_banner','-loglevel','error','-y','-i',path.join(work,label+'-%02d.png'),'-vf',
            vertical?'scale=212:378,tile=6x2:padding=3:color=#beb7c6':'scale=416:234,tile=3x4:padding=3:color=#beb7c6',
            '-frames:v','1',path.join(work,label+'-sheet.png')]);
          continue;
        }
        if(!vertical){
          for(const [i,t] of (clip==='intro'?[.23,.59,1.71]:[.68,3.76,4.8]).entries()){
            writeFileSync(path.join(dest,clip+'-'+(i+1)+'.png'),await png(clip,t,960,540));
          }
        }
        const sound=path.join(work,clip+'.s16');
        require('./sound.cjs')(clip,seconds,sound);
        const file=path.join(dest,'C-Sweet-'+label+'.mp4');
        const encoder=spawn('ffmpeg',['-hide_banner','-loglevel','error','-y','-f','image2pipe','-framerate',String(fps),
          '-i','pipe:0','-f','s16le','-ar','48000','-ac','2','-i',sound,
          '-c:v','libx264','-threads','4','-preset','fast','-crf','14','-pix_fmt','yuv420p',
          '-vf','scale=out_color_matrix=bt709','-colorspace','bt709','-color_primaries','bt709','-color_trc','bt709',
          '-c:a','aac','-b:a','192k','-movflags','+faststart',file],{windowsHide:true,stdio:['pipe','ignore','inherit']});
        const done=once(encoder,'close');
        for(let i=0;i<seconds*fps;i++){
          const t=i/fps;
          if(!encoder.stdin.write(await png(clip,t,w,h)))await once(encoder.stdin,'drain');
        }
        encoder.stdin.end();
        if((await done)[0]!==0)throw Error('Encode failed');
        const {streams}=JSON.parse(execFileSync('ffprobe',['-v','error','-show_streams','-of','json',file]));
        if(streams[0].width!==w || streams[0].height!==h || Number(streams[0].nb_frames)!==seconds*fps ||
           streams[1].channels!==2 || streams.some(s=>Math.abs(+s.duration-seconds)>.01))throw Error('Check video or audio duration');
        console.log(label,w,h,streams[0].nb_frames,'frames',streams[1].sample_rate,'Hz');
      }
    }
  }finally{await browser.close()}
}
main().catch(e=>{console.error(e);process.exitCode=1});
