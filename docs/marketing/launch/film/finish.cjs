// Mux the review copy. The picture and the soundtrack can be revised independently.
const {readFileSync:read,writeFileSync:write,existsSync}=require('node:fs');
const path=require('node:path'),{execFileSync:run}=require('node:child_process');
const v2=process.argv.includes('--v2'),version=v2?'v2':'v1';
const title=v2?'Mira’s first pottery class':'Can you send me the link?';
const root=path.resolve(__dirname,'../../../..'),work=path.join(root,'.artifacts',v2?'mira-cut-v2':'mira-cut');
const destination=path.join(root,'output/film');
const {shots,duration=92}=JSON.parse(read(path.join(work,'dialogue.json'),'utf8'));
const names=v2?shots.map(s=>s.name):['The message','At the wheel','Eight stools','Mira’s brief','Evelyn’s question','Meet the team','Wyoming LLC','Mira files','Blue Kiln online','The ninth seat','One photo','Mira’s edit','“We.”','Saturday at two','Checkout','The blue door','The handle','The wink'];
const chapters=[{id:'Intro',start:0,end:2,name:'The conductor',script:'The yellow figure cues the team.'},
  ...shots.map(({id,start,end,script},i)=>({id,start,end,name:names[i],script:script||'Eight students check in, bringing class sales to $520.'}))];
if(chapters.length!==(v2?29:19)||chapters.at(-1).end!==duration)throw Error('Check chapter map');
const metadata=path.join(work,'chapters.txt');
write(metadata,';FFMETADATA1\ntitle='+title+'\nartist=C-Sweet\ncomment=Mira at Blue Kiln Pottery. Illustrated concept film with synthetic voices and simulated workflows. Review '+version+'.\n'+
  chapters.map(x=>'[CHAPTER]\nTIMEBASE=1/1000\nSTART='+x.start*1000+'\nEND='+x.end*1000+'\ntitle='+x.id+'   '+x.name+'\n').join(''));
const mp4=path.join(destination,'C-Sweet-Mira-'+version+'.mp4');
const vtt=path.join(destination,'Mira-'+version+'.en.vtt');
const args=['-loglevel','error','-y'];
run('ffmpeg',[...args,'-i',path.join(work,'picture.mp4'),'-i',path.join(work,'mix.wav'),'-i',vtt,'-i',metadata,
   '-map','0:v:0','-map','1:a:0','-map','2:s:0','-map_metadata','3','-map_chapters','3',
   '-c:v','copy','-c:a','aac','-b:a','256k','-af','volume=-0.5dB','-c:s','mov_text','-metadata:s:s:0','language=eng','-metadata:s:s:0','handler_name=English CC',
   '-metadata:s:a:0','language=eng','-disposition:s:0','0','-movflags','+faststart',mp4]);
const {streams,chapters:markers,format}=JSON.parse(run('ffprobe',['-v','error','-show_streams','-show_format','-show_chapters','-of','json',mp4]));
const [v,a,s]=streams;
if(v.width!==1920||v.height!==1080||+v.nb_frames!==30*duration||+a.sample_rate!==48000||a.channels!==2||s.codec_name!=='mov_text'||
  markers.length!==chapters.length||[v,a,format].some(q=>Math.abs(+q.duration-duration)>.01))throw Error('Check streams');
console.log(mp4,v.codec_name,v.width,v.height,v.nb_frames,'frames',a.codec_name,a.sample_rate,s.codec_name,markers.length,'chapters',format.duration,format.size);
const still=run('ffmpeg',[...args,'-ss',v2?'167.86':'9.2','-i',mp4,'-frames:v','1','-vf','scale=1280:720','-q:v','2','-f','image2pipe','-c:v','mjpeg','pipe:1']);
const template=path.join(__dirname,'review.html');
if(existsSync(template)){
  const mmss=[Math.floor(duration/60),duration%60].map(n=>String(n).padStart(2,'0')).join(':');
  const page=read(template,'utf8').replaceAll('@VERSION@',version)
    .replaceAll('@EDITION@',v2?'Second cut':'First cut').replaceAll('@RUNTIME@',mmss)
    .replaceAll('@NAMESPACE@',version[1]).replaceAll('@NOTES@',v2?'Mira-v2-review-notes':'Mira-review-notes')
    .replace('@HEADLINE@',v2?'Mira’s first <em>pottery class</em>':'Can you send me <em>the link?</em>')
    .replace('@DISCLAIMER@',v2?'The team, filing checklist, social posts, bookings, receipts, bank connection and tax draft are illustrative. No accounts were connected and nothing was submitted.':'The website and checkout are illustrative. No booking or filing took place.');
  const body=page.replace('@POSTER@',still.toString('base64'))
    .replace('@LOGO@',read(path.join(root,'src/CSweet.UI/wwwroot/images/csweet-icon.svg')).toString('base64'))
    .replace('@CHAPTERS@',JSON.stringify(chapters)).replace('@CAPTIONS@',JSON.stringify(read(vtt,'utf8')));
  write(path.join(destination,'Mira-review-'+version+'.html'),body);
}
