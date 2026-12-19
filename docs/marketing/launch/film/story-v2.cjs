// Each scene carries minimum seconds followed by spoken cues [speaker, text, gap before, pace].
// First run prepares local speech synthesis. Run again with --time to cut to the takes.
const fs=require('node:fs'),path=require('node:path'),phones=require('./dialogue.cjs');
const work=path.resolve(__dirname,'../../../../.artifacts/mira-cut-v2');
fs.mkdirSync(work,{recursive:true});
const voices={
  Mira:['af_heart',.91], Evelyn:['bf_emma+bf_isabella',.915],
  Jules:['af_bella',.92], 'Elena Marquez':['af_kore',.92],
  Daniel:['am_fenrir',.93], Priya:['bf_isabella',.90], Maya:['af_sky+af_bella',.97], Theo:['am_michael',.92], 'Elena Morales':['af_nova+af_sky',.92], VO:['af_sarah',.98]
};
const M='Mira',E='Evelyn',J='Jules',C='Elena Marquez',T='Theo',A='Elena Morales';
const scenes=[
  ['craft','At the wheel',4,[M,'I know how to teach someone to make a mug.',.31,.89]],
  ['reach','Out of reach',9.5,
    [M,'But building a website, marketing myself on social media, filing paperwork for the business,',.16,.944],
    [M,'or trying to afford to pay someone to help is just out of reach.',.07,.925]],
  ['signup','Finding C-Sweet',7,
    [M,'Then I found C-Sweet.',.29],[M,'I signed up and was greeted by an agent that helped me figure out how to make it happen.',.12,.94]],
  ['hello','Meet Evelyn',5.5,
    [E,'Hi, let’s help you build a team! What kind of business are you trying to build?',.26,.905]],
  ['workshops','Saturday workshops',4.5,[M,'I want to teach Saturday workshops where people make their own clay mugs.',.16]],
  ['question','Planning the class',5.5,[E,'How many people can you teach at once? And what times would you like to hold classes?',.19]],
  ['seats','Eight per class',5.5,[M,'Eight per class. Ten and two. Sixty-five dollars, including clay.',.25,.925]],
  ['web','A website for Blue Kiln',6,
    [E,'Do you need a website?',.21],
    [M,'Yes! Somewhere people can book a class and pay.',.25],
    [E,'I’ll get Daniel started.',.22]],
  ['parallel','Building the team',6.5,
    [E,'While Daniel builds your site, would you like me to set up a marketing team?',.53],
    [M,'Yes, please!',.26]],
  ['photos','Two photos',7,
    [C,'Could you send us a few photos? And which platforms would you like to post on?',.61],
    [M,'Instagram and Facebook.',.23]],
  ['options','Three ways to invite people',6.5,[C,'Here are three ideas. Which one feels like you?',2.1]],
  ['edit','In Mira’s words',8,
    [M,'The blue mug. But instead of “Throw your first vessel,” can we say, “Make your first mug”?',.22,.935],
    [C,'How’s that?',.39],[M,'Perfect!',.22,.88]],
  ['license','Business setup',5,
    [E,'Mira, do you need help filing for a business license?',.24],[M,'Yes, I do.',.23]],
  ['company','Meet Theo',5.5,[T,'What’s your company called? And which state would you like to file in?',.65]],
  ['llc','Blue Kiln Pottery',6,
    [M,'Blue Kiln Pottery. I’d like to form an LLC in Wyoming.',.22],[T,'On it!',.23,1]],
  ['network','The team at work',7.5,
    ['Daniel','Website built.',3.68],['Priya','Bookings tested.',.16],[C,'Post approved.',.18]],
  ['complete','Ready for Mira',5,
    ['Maya','Scheduled!',.08],[T,'Filing checklist ready.',.14],[E,'All set, Mira!',.18,.94]],
  ['incoming','A text from Jules',5,[J,'Hey! I heard you’re giving pottery lessons. Where can I sign up?',.64]],
  ['link','A link to share',6,
    [M,'Right here! I’d love to have you.',.18],
    [J,'Mira, your website is gorgeous!',.7]],
  ['booking','Saturday at two',6.5,
    [J,'Saturday at two. Sixty-five dollars, clay included. Perfect.',.32]],
  ['class','A seat for every student',7.5],
  ['lesson','The first handle',5,
    [J,'How do I make the handle?',.3,.815],[M,'Oh, that I can show you.',.54,.815]],
  ['season','A new season',6.5,
    [E,'Mira, it’s tax season. Would you like me to hire someone to prepare your return?',.51],[M,'Sure!',.27,.87]],
  ['access','Permission to connect',6.5,
    [A,'With your permission, I can connect to your bank accounts and review the transactions.',.58]],
  ['draft','The draft return',6.5,
    [A,'I’ve matched your deposits and expenses to your records. Your draft tax return is ready to review.',.41]],
  ['approve','Mira reviews',3.5,[M,'Looks good. I approve the draft.',.41]],
  ['love','What Mira loves',8,
    [M,'C-Sweet took care of everything else, so I could do what I love.',.26,.885],
    [M,'Teach someone to make their first mug.',.27,.885]],
  ['wink','From “I” to “we.”',5,['VO','You know your craft. Build your AI team with C-Sweet.',.03]]
];
(async()=>{
  const timed=process.argv.includes('--time');
  let t=2;const shots=[],lines=[];
  for(const [idx,[key,name,minimum,...cues]] of scenes.entries()){
    const id='M'+String(idx+1).padStart(2,'0');
    const script=cues.map(([who,words])=>who+' · '+words).join('  /  ');
    const shot={id,key,name,script,start:t};
    let local=0;
    for(const [i,[speaker,words,gap=.22,pace]] of cues.entries()){
      const [voice,speed]=voices[speaker];
      const code=id+String.fromCharCode(97+i);
      let length=0;
      if(timed){
        const wav=fs.readFileSync(path.join(work,'speech',code+'.wav'));
        length=wav.readUInt32LE(40)/48000;
      }
      local+=gap;
      const pronounce=words.replace('LLC','L L C').replace('C-Sweet','See Sweet');
      const ipa=code==='M15b'?'ˈɔn ɪt!':(await phones(pronounce,voice.startsWith('bf'))).replace('ðæt I kæn','ðˈæt ˈI kən').replaceAll(' I ',' ˈI ');
      lines.push({id:code,scene:key,speaker,words,voice:code==='M15b'?'am_michael+am_fenrir':voice,speed:pace||speed,phones:ipa,
        start:timed?t+local:0,stop:timed?t+local+length:25});
      local+=length;
    }
    const span=Math.max(minimum,Math.ceil((local+.46)*2)/2);
    t+=span;shot.end=t;shots.push(shot);
    if(timed)console.log(key,t-span,span,'voice',Math.round(local*100)/100);
  }
  if(timed&&shots.at(-1).end-shots.at(-1).start!==5)throw Error('Retake closing VO');
  fs.writeFileSync(path.join(work,'dialogue.json'),JSON.stringify({shots,lines,duration:t},null,2));
  console.log(lines.length,'takes',shots.length,'scenes',t,'seconds');
})().catch(e=>{console.error(e);process.exitCode=1});
