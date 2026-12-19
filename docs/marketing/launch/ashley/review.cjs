// Build an offline player for this interview using the launch review template.
const fs = require('node:fs'), path = require('node:path');
const folder = path.resolve(__dirname,'../../../../output/film');
const read = file => fs.readFileSync(path.join(folder,file),'utf8');
const third = process.argv.includes('--v3');
const edition = third ? '-v3' : '';
const name = 'Ashley-interview'+edition;
const vtt = read(name+'.en.vtt');
const cues=vtt.trim().split(/\r?\n\r?\n/).slice(1).map(chunk=>{
    const [timing,...words]=chunk.split(/\r?\n/);
    const s=words.join(' ').replace(' — ',' · ');
    const [h,m,sec] = timing.split(' ')[0].split(':').map(Number);
    return {t:h*3600+m*60+sec,s:s.startsWith('[')?'Sound · '+s:s};
});
let duration=55;
let points=[[0,'Kitchen table'],[5.625,'It pays the bills'],[12.667,'Anything?'],[22.708,'Let me show you'],[30,'Her sister’s room'],[38.708,'The same couch'],[46,'The question']];
if(third){
    const plan = JSON.parse(fs.readFileSync(path.join(__dirname,'edit-v3.json'),'utf8'));
    let frame = 0;
    points = plan.map(take=>{
        const start = Math.round(frame/24*1000)/1000;
        frame += take.end - take.start + (take.extraFrames || 0);
        return [start,take.label];
    });
    duration = frame/24;
}
const runtime = new Date(Math.round(duration)*1000).toISOString().slice(14,19);
const chapters=points.map(([start,name],i)=>{
    const end=points[i+1]?.[0]??duration;
    return {id:i<4?'Shot 01':'Shot 02',name,start,end,script:cues.filter(c=>c.t>=start&&c.t<end).map(c=>c.s).join('  /  ')};
});
const vars={
    LOGO:fs.readFileSync(path.resolve(__dirname,'../../../../src/CSweet.UI/wwwroot/images/csweet-icon.svg')).toString('base64'),
    POSTER:fs.readFileSync(path.resolve(__dirname,'../../../../.artifacts/ashley-live/poster'+edition+'.jpg')).toString('base64'),
    RUNTIME:runtime,EDITION:third?'Interview cut 3':'Interview cut 2',HEADLINE:'Saturday <em>at Two</em>',NAMESPACE:third?'opening.3':'opening.2',
    CHAPTERS:JSON.stringify(chapters),CAPTIONS:JSON.stringify(vtt),NOTES:name+'-review',
    DISCLAIMER:'The two room photos are illustrative. This is a performance study for the eventual live interview.'
};
let html=fs.readFileSync(path.resolve(__dirname,'../film/review.html'),'utf8')
    .replaceAll('Mira at Blue Kiln Pottery','Saturday at Two')
    .replaceAll('C-Sweet-Mira-@VERSION@.mp4','C-Sweet-'+name+'.mp4')
    .replace('csweet.mira.review','csweet.ashley.review')
    .replace('Film A &nbsp; / &nbsp; ','')
    .replace('Blue Kiln Pottery is fictional. This illustrated film uses synthetic voices.', 'Ashley and the interviewer are fictional. AI generated the performances and voices.')
    .replace(/@([A-Z]+)@/g,(_,k)=>vars[k]);
fs.writeFileSync(path.join(folder,name+'-review.html'),html);
