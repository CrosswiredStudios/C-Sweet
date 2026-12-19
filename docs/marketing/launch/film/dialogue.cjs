// Make a shot list directly from the reviewed film A. Only spoken pronunciation is adjusted.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const work=path.resolve(__dirname,'../../../../.artifacts/mira-cut');
const {phonemize}=require(path.join(work,'node_modules/phonemizer/dist/phonemizer.cjs'));
const film=vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../boards.js'),'utf8')+';films[0]');
const voices={Mira:'af_heart',Evelyn:'bf_emma',Student:'af_bella',Customer:'af_bella',VO:'af_sarah'};
const pace=[.92,.89,.935,.915,.92,.925,.965,.90,.92,.89,.953,.90,.86,.90,.93,.90,.815,.98];
const delay=[.68,.2,.3,.32,.53,.45,.26,.4,.26,.53,.2,.2,.48,.67,.47,.32,.5,.03];
async function phones(str,uk){
  const words=str.replaceAll('C-Sweet','See Sweet').replaceAll('LLC','L L C').replaceAll('’',"'").replace(/[“”]/g,'').replace('Priya','Pree-ya');
  const parts=words.split(/([?!,.])/);
  const results=[];
  for(const p of parts) {
    if(!p.trim()) continue;
    if(/^[?!,.]$/.test(p)) results.push(p);
    else results.push(' '+(await phonemize(p.trim(),uk?'en-gb':'en-us')).join(' '));
  }
  return results.join('').trim().replaceAll('ɚ','əɹ').replaceAll('ɝ','ɜɹ').replaceAll('ɹ̩','əɹ').replaceAll('g','ɡ')
    .replaceAll('tʃ','ʧ').replaceAll('dʒ','ʤ').replaceAll('aɪ','I').replaceAll('aʊ','W').replaceAll('eɪ','A')
    .replaceAll('oʊ','O').replaceAll('əʊ','Q').replaceAll('ɔɪ','Y').replaceAll('r','ɹ').replaceAll('ɫ','l')
    .replaceAll('ᵻ','ɪ').replaceAll('ɜːɹ','ɜɹ').replaceAll('ɜː','ɜɹ').replaceAll('ɹɹ','ɹ').replaceAll('ʔ','t').replace(/(^|[.?!,] )I /g,'$1ˈI ').replace('ðæt I kæn','ðˈæt ˈI kən');
}
module.exports=phones;
if(require.main===module)(async()=>{
  let t=film.opening;const lines=[],shots=[];
  for(const [i,[seconds,kind,title,script,action]] of film.shots.entries()){
    const id='A'+String(i+1).padStart(2,'0');
    shots.push({id,start:t,end:t+seconds,kind,title,script,action});
    const parts=script.split('  /  ');
    for(const [j,d] of parts.entries()){
      const [speaker,words]=d.split(' · ');
      const start=t+(j?3.02:delay[i]);
      const stop=t+(i===16&&!j?2.75:i===17?3.59:seconds-.16);
      lines.push({id:id+(j?'b':''),speaker,words,voice:voices[speaker],speed:pace[i],start,stop,phones:await phones(words,speaker==='Evelyn')});
    }
    t+=seconds;
  }
  if (t!==92)throw Error('Review the score timing.');
  fs.writeFileSync(path.join(work,'dialogue.json'),JSON.stringify({shots,lines},null,2));
})().catch(e=>{console.error(e);process.exitCode=1});
