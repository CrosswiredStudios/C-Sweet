'use strict';
const el = id => document.getElementById(id);
const escapeText = v => String(v).replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;').replaceAll('"','&quot;');
const pad = n => String(n).padStart(2,'0');
const time = n => pad(Math.floor(n/60)) + ':' + pad(n%60);
const assets = '../../../src/CSweet.UI/wwwroot/images/';
const media = path => window.embeddedMedia?.[path] || path;
const badge = '<img src="' + media(assets+'csweet-icon.svg') + '" alt="C">';
const logo = '<span class="wordmark" aria-label="C-Sweet">' + badge + '-Sweet</span>';
const portraits = {
  chief:['chief-of-staff','Evelyn'], cmo:['chief-marketing-officer','Elena'], social:['social-media-manager','Maya'],
  affairs:['chief-business-affairs-officer','Simone'], formation:['formation-coordinator','Theo'],
  cfo:['chief-financial-officer','Priya'], tax:['finance-tax-prep','Elena'],
  pm:['product-manager','Maya'], dev:['software-developer','Daniel'], qa:['software-qa','Priya'],
  creative:['video-game-creative-director','Naomi'], producer:['video-game-producer','Gabriel'],
  artist:['video-game-artist','Clara'], engineer:['video-game-engineer','Adrian'],
  gameqa:['video-game-qa','Rohan'], youtube:['youtube-manager','Jordan']
};
function art(key) {
  const i = Number(key[1]);
  const src = key[0] === 's' ? 'studio' : key[0] === 'p' ? 'first-class' : 'founders';
  return '<div class="still" style="--col:'+(i%3)+';--row:'+Math.floor(i/3)+';background-image:url('+media('art/'+src+'.png')+')"></div>';
}
function portrait(id) {
  const [file,name] = portraits[id];
  return '<div><img src="'+media(assets+'agents/'+file+'-v1.'+(id==='tax'?'png':'jpg'))+'" alt="'+name+'"><b>'+name+'</b></div>';
}
// These frames describe Blue Kiln's proposed site. No orders or payment data are submitted.
const webScreens = ['shop','times','pay','paid','full'];
function shopVisual(type, hour='2 PM', live=false) {
  const ctl = (label, next, style='') => live
    ? '<button type="button" data-next="'+next+'" class="'+style+'">'+label+'</button>'
    : '<span class="propBtn '+style+'">'+label+'</span>';
  const price = '$65';
  const session = 'Sat, May 8 &nbsp; / &nbsp; '+hour;
  let copy;
  let tag = 'Blue Kiln Pottery';
  let photo = 's5';
  switch (type) {
    case 'shop':
      copy='<strong>Make your<br>first mug.</strong><p>Beginners · $65 with clay</p>'+ctl('Choose a class','times');
      break;
    case 'times':
    case 'full':
      photo = 's3';
      copy='<strong>Sat, May 8</strong><p>One seat · $65</p><div class="slots">'+ctl('10 AM','morning','other')+
        (type==='full'?'<span class="sold">2 PM · Full</span>':ctl('2 PM','afternoon'))+'</div>';
      break;
    case 'pay':
      tag='Payment provider';
      copy='<strong>One seat · '+price+'</strong><p>Blue Kiln Pottery<br>'+session+'</p>'+ctl('Pay $65  /  Test','paid');
      break;
    case 'paid':
      tag='Blue Kiln Pottery';
      photo='p4';
      copy='<strong>You’re in!</strong><p>'+session+'<br>One seat · $65 paid</p><em>Look for the blue door.</em>';
      break;
  }
  return '<div class="kiln"><div class="shopArt">'+art(photo)+'</div><div class="shopCopy"><small>'+tag+'</small>'+copy+
    '</div></div><div class="sample">Illustrative '+(type==='pay'?'checkout':'website')+'</div>';
}
function illustrate(key, superText) {
  const type = key.split(' ')[0];
  const data = key.slice(type.length+1);
  const [a,b,c] = data.split('|').map(escapeText);
  const title = escapeText(superText);
  let mid = '';
  let lower = title;
  switch(type) {
    case 'cast':
      mid = '<div class="cast">'+data.split(' ').map(portrait).join('')+'</div>'; break;
    case 'ticket':
    case 'paper':
      mid = '<div class="pageprop"><small>'+a+'</small><strong>'+b+'</strong><span>'+c+'</span></div>'; break;
    case 'edit':
      mid = '<div class="rewrite"><s>'+a+'</s><strong>'+b+'</strong></div>'; break;
    case 'classbrief':
      mid = '<div class="brief"><small>Blue Kiln · Saturdays</small><strong>8 seats per class</strong><div>'+Array.from({length:8},()=>'<i></i>').join('')+'</div><p>10 AM &amp; 2 PM &nbsp; / &nbsp; $65</p></div>'; break;
    case 'check':
      mid = '<div class="lines">'+[a,b,c].map(t=>'<div><i>✓</i>'+t+'</div>').join('')+'</div>'; break;
    case 'date':
      mid = '<div class="day"><b>'+b+'</b><span>'+a+'</span></div>'; break;
    case 'split':
      mid = '<div class="pair"><div>'+art('s5')+'<b>'+a+'</b></div><div>'+art('s5')+'<b>'+b+'</b></div></div>'; break;
    case 'bars':
      mid = '<div class="chart"><small>Orders  /  Example</small><strong>'+a+'</strong><div></div><strong>'+b+'</strong></div>'; break;
    case 'stack':
      mid = '<div class="stack"><b>'+a+'</b><i></i><b>'+b+'</b><i></i><b>'+c+'</b></div>'; break;
    case 'accounts':
      mid = '<div class="lines"><small>CFO  /  Read access</small><div><i>✓</i>Shop</div><div><i class="empty"></i>Reserve</div></div>'; break;
    case 'denied':
      mid = '<div class="deny"><b>×</b>New read denied</div>'; break;
    case 'diff':
      mid = '<div class="code"><small>Proposed website change</small><span>  Blue Kiln  /  12 Oak St.</span><b>+ Park by the blue door.</b></div>'; break;
    case 'site':
      mid = '<div class="site">'+art('s0')+'<div><small>Blue Kiln</small><b>Find us.</b><span>12 Oak St.<br>Park by the blue door.</span></div></div>'; break;
    case 'license':
      mid = '<div class="lic"><small>Open source  /  Free to use</small><strong>C-Sweet '+a+'</strong><span>'+b+'</span></div>'; break;
    case 'wink':
      if(title==='From “I” to “we.”'){
        mid='<img alt="C-Sweet winks. From I to we." src="'+media(brandPath+'outro-2.png')+'">';
        lower='';break;
      }
      // A proposed headline edit is a storyboard overlay until the next render.
    case 'end':
      mid = '<div class="endcopy">'+logo+'<strong>'+title+'</strong><span>Self-hosted developer preview</span><b>github.com/CrosswiredStudios/'+(data||'C-Sweet')+'</b></div>';
      lower = ''; break;
    default: mid = webScreens.includes(type) ? shopVisual(type) : art(key);
  }
  const label = lower ? '<div class="super">'+lower+'</div>' : '';
  const tail = key==='f5' ? '<div class="qualifier">Setup required. Online services need a connection.</div>' : '';
  return '<div class="visual '+type+(lower?' titled':'')+(tail?' qualified':'')+'">'+mid+label+tail+'</div>';
}

const shots = new Map();
const savedKey = 'csweet-launch-from-i-to-we-v2';
let edits = {};
let canStore = true;
try { edits = JSON.parse(localStorage.getItem(savedKey) || '{}') || {}; } catch { canStore = false; }
function shotCard(shot) {
  const {id,start,end,kind,initial} = shot;
  const draft = edits[id] || initial;
  const speech = draft.spoken.split('  /  ').map(part=>{
    const [who, line] = part.includes(' · ') ? part.split(/ · (.*)/s) : ['VO',part];
    const words = escapeText(line).replaceAll('“','‘').replaceAll('”','’');
    return '<b>'+escapeText(who)+'</b> “'+words+'”';
  }).join(' ');
  return '<article id="'+id+'">'+illustrate(kind,draft.super)+
    '<div class="meta"><b>'+id+'</b><time>'+time(start)+' – '+time(end)+'</time>'+
    (kind==='wink'?'<button data-clip="outro">Play outro</button>':'')+
    (webScreens.includes(kind)?'<button data-preview="'+kind+'">Try booking</button>':'')+
    '<button data-edit="'+id+'" aria-label="Edit '+id+'">'+(edits[id]?'Edited • Review':'Edit shot')+'</button></div>'+
    '<p class="speech">'+speech+'</p><p class="action">'+escapeText(draft.action)+'</p></article>';
}
let count = 0;
function sheet(id, label, code, content, extra='') {
  const p = pad(++count);
  el('jump').add(new Option(p+'    '+label,id));
  return '<section class="sheet '+extra+'" id="'+id+'">'+
    '<header>'+logo+'<b>Launch storyboards &nbsp; / &nbsp; 03</b><span>'+code+'</span><b>'+p+'</b></header>'+
    content+'</section>';
}
function heading(kicker, title, detail) {
  return '<div class="heading"><div class="eyebrow">'+kicker+'</div><h2>'+title+'</h2><p>'+detail+'</p></div>';
}
function footer(a,b) {
  return '<footer><div><b>Sound</b>'+a+'</div><div><b>Capture</b>'+b+'</div></footer>';
}
const brandPath='../../../output/brand/';
const clipPaths=['intro','outro','intro-vertical','outro-vertical'].map(name=>brandPath+'C-Sweet-'+name+'.mp4');
function brandPage() {
  const beats=[
    ['intro-1','00:00.00','The cue','The gold figure takes a breath and lifts one arm, then the other. The first ceramic tap belongs to the conductor.'],
    ['intro-2','00:00.59','Two answers','Mint joins from the left. Coral joins from the right. Each response adds a note to the opening chord.'],
    ['intro-3','00:01.48','One C','The navy arc wraps around the team and becomes the first letter of the name. Cut to Mira’s phone at 00:02.'],
    ['outro-1','01:27.00','The handle','Match the student’s curved handle to the first stroke of the C. The three people return as the smile.'],
    ['outro-2','01:30.76','The wink','The coral head curves into a closed eye. The smile lifts, the mark tilts and two small glints answer the last two taps.'],
    ['outro-3','01:31.20','The hold','The original mark settles beside the hyphen. Hold the campaign line and the project address through 01:32.']
  ];
  return sheet('brand','Logo intro and outro','Film A &nbsp; / &nbsp; 2s open &nbsp; • &nbsp; 5s close',
    heading('Brand motion &nbsp; / &nbsp; Landscape and portrait','The conductor and the wink','Three people become a smile. The C that brings them together also spells the first letter of C-Sweet.')+
    '<div class="motionButtons"><button data-clip="intro">Play intro · 2s</button><button data-clip="outro">Play outro · 5s</button></div>'+
    '<div class="frames">'+beats.map(([shot,t,title,desc])=>
      '<article><img class="logoFrame" alt="'+title+'" src="'+media(brandPath+shot+'.png')+'"><div class="meta">'+t+'</div><h3>'+title+'</h3><p class="action">'+desc+'</p></article>').join('')+'</div>'+
    footer('Original synthesized ceramic tones. Leave space for the final line of voiceover before the wink.',
      'Opening precedes A01. The closing logo is A18. These times include both. Use the vertical composition for portrait delivery.'),'brand');
}
function playClip(name,vertical) {
  const dialog=el('motion'), video=el('reel');
  if (!dialog.open) dialog.showModal();
  dialog.dataset.name=name;
  dialog.dataset.vertical=String(vertical);
  el('orientation').textContent=vertical?'Landscape':'Vertical';
  dialog.querySelectorAll('[data-clip]').forEach(button=>button.setAttribute('aria-pressed',String(button.dataset.clip===name)));
  video.src=media(brandPath+'C-Sweet-'+name+(vertical?'-vertical':'')+'.mp4');
  video.play().catch(()=>{}); // Native controls remain available if playback needs a second gesture.
}
el('motion').addEventListener('close',()=>{el('reel').pause();});
el('motion').onclick=e=>{
  const name=e.target.dataset.clip;
  const dialog=el('motion');
  if(name) playClip(name,dialog.dataset.vertical==='true');
  else if(e.target.id==='orientation') playClip(dialog.dataset.name,dialog.dataset.vertical!=='true');
  else if(e.target.id==='closeReel') dialog.close();
};
function cover() {
  const links = films.map(f=>'<a href="#'+f.id+'"><b>'+f.id+'</b><strong>'+f.title+'</strong><span>'+f.format.split('  ')[0]+'</span></a>').join('');
  return sheet('start','Campaign overview','Creative review &nbsp; / &nbsp; Developer preview',
    '<div class="coverBody"><div class="lead"><div class="eyebrow">One founder &nbsp; / &nbsp; An AI team</div>'+
    '<h1>From <em>“I”</em><br>to <em>“we.”</em></h1><p>You know your craft. Bring a team for the rest.</p>'+
    '<div class="coverStill">'+art('s0')+'</div><div class="strip">'+art('f0')+art('f3')+art('f6')+'</div></div>'+
    '<div class="lineup"><h2>Mira knows pottery.<br>Meet her AI team.</h2>'+
    '<p>Mira sets the class size, price and hours. Her C-Sweet team prepares the LLC paperwork, builds the booking site and plans the launch.</p>'+
    '<div class="motionButtons"><button class="walk" data-preview="shop">Try a booking</button><button data-clip="intro">Play intro</button><button data-clip="outro">Play outro</button></div><div class="index">'+links+'</div><div class="indexExtra"><a href="#brand">Logo</a><a href="#loops">GIF plans</a><a href="#proof">Feature map</a><a href="#claims">Launch copy</a></div>'+
    '<div class="highlight"><b>Open source and free to use</b>Start with C-Sweet Office and Memory. Film I names both components. The last page covers the proposed full-product claim.</div></div></div>'+
    '<div class="colophon">Fictional founders &nbsp; / &nbsp; Storyboard illustrations and editorial graphics &nbsp; / &nbsp; Film real product screens after approval</div>', 'cover');
}
function filmPages(f) {
  const frames = [];
  let seconds = f.opening || 0;
  f.shots.forEach(([duration,kind,superText,spoken,action],i)=>{
    const id = f.id+pad(i+1);
    const shot = {id,kind,start:seconds,end:seconds+duration,initial:{super:superText,spoken,action,note:''}};
    shots.set(id,shot);
    frames.push(shotCard(shot));
    seconds += duration;
  });
  if (seconds !== parseInt(f.format,10) || frames.length !== f.heads.length * 6) throw Error('Timing or pagination error in film '+f.id);
  return f.heads.map((deck,i)=>{
    const part = f.heads.length>1?' &nbsp; / &nbsp; '+(i+1)+' of '+f.heads.length:'';
    return sheet(f.id+(i||''),f.id+'   '+f.title+(i?' (continued)':''),f.format,
      heading('Film '+f.id+part+' &nbsp; • &nbsp; '+f.who, f.title,deck)+
      '<div class="frames">'+frames.slice(i*6,i*6+6).join('')+'</div>'+footer(f.sound[i],f.note[i]),'film'+(f.format.includes('9:16')?' vertical':''));
  }).join('');
}
function gifPage() {
  return sheet('loops','Six silent loops','Cutdowns &nbsp; / &nbsp; GIF concepts only',
    heading('Social &nbsp; / &nbsp; 6–8 seconds','Six stories without sound','Use the first beat as a still poster. Limit each loop to one legible idea, with a fixed C-Sweet mark. No GIFs have been rendered.')+
    '<div class="frames">'+loops.map(([id,name,...beats])=>{
      const s=shots.get(id);
      return '<article>'+illustrate(s.kind,(edits[id]||s.initial).super)+'<h3><a href="#'+id+'">'+id+'</a> '+name+'</h3>'+
        beats.map(b=>'<p class="beat"><b>'+b.split('  ')[0]+'</b>'+b.split('  ')[1]+'</p>').join('')+'</article>';
    }).join('')+'</div><footer><div><b>Format</b>Compose square and 4:5 versions separately. Use captions, high contrast and no flashing cuts.</div><div><b>Placement</b>Put the first two on the launch page, the middle pair in founder posts and the last two in technical threads.</div></footer>', 'gif');
}

const inserts = [
  ['A04','A second business','Switch companies in Enterprise, start fresh or bring an existing codebase. Show people working alongside installed agents.'],
  ['A05','Who needs me?','Cut from Current Activity to Needs your attention. Open a hiring suggestion, review the package and choose capabilities.'],
  ['A04','How did we decide?','Follow a conversation into Documents, compare revisions and show a permitted memory entry or a recurring executive briefing.'],
  ['B06','After formation','Track a permit, renewal or IP record. Set a reminder, then open the linked Calendar event without revealing private details.'],
  ['C03','A creative department','Pair the brand guide with a media revision. Show the configured image provider, a private draft and the rights check.'],
  ['C06','From post to order','Check a scheduled post, its receipt and actual visibility. Trace a test link to attributed revenue and recorded spend.'],
  ['D03','The next 13 weeks','Switch from monthly cash movement to a dated projection and limit. Review a low-balance alert. Show assumptions.'],
  ['D05','Separate personal work','Switch scope. Show a private personal statement import, a separate sharing choice and a redacted wage draft for confirmation.'],
  ['E02','The setup tour','Show admin recovery, local versus hosted models, Office enrollment and health. Separate Compute resources from agent isolation.'],
  ['F04','Where did the budget go?','Show inference receipts, budgets and Analytics. Compare work delivery time and model usage in the same period.'],
  ['G02','Starting with no site','For a solo setup, show Namecheap domain and hosting review, external checkout, DNS and HTTPS on a starter page.'],
  ['G04','From code to review','Show internal Git or optional GitHub, repository access, toolchain, work branch, diff and approval. Show deployment separately.'],
  ['H03','More studio roles','Pick a second sprint for level design, narrative, accessibility, technical art, playtesting, build and release.'],
  ['H05','More connections','Show an approved YouTube reply and channel report. Cut to a configured Discord conversation or a plugin built with the SDK.'],
  ['A05','Specialist teams','A real estate founder reviews an acquisitions brief and outreach draft. Show the required RealtyLeadsAI plugin and grant.'],
  ['I02','What can I add?','Compare the embedded catalog and optional Marketplace. Check version, license and permissions before installing or updating.']
];
function featurePage() {
  const ref = (name,label) => '<figure><img src="'+media('../../../assets/readme/screenshots/software-'+name+'.png')+'"  alt="'+label+'"><figcaption>'+label+'</figcaption></figure>';
  return sheet('proof','Feature map and capture references','Optional inserts &nbsp; / &nbsp; Product coverage',
    heading('Director’s reference &nbsp; / &nbsp; Native Aurora samples','Follow the work','Use these real components with fresh fictional records. Each numbered insert can extend a film or open a separate product demo.')+
    '<div class="reference">'+ref('chat','Communications')+ref('employee-0','Employee directory')+ref('board','Sprint board')+ref('document-content-mobile','Document review')+'</div>'+
    '<div class="inserts">'+inserts.map(([id,t,n])=>'<div><a href="#'+id+'">'+id+'</a><h3>'+t+'</h3><p>'+n+'</p></div>').join('')+'</div>'+
    '<div class="colophon">Northstar Software sample captures &nbsp; / &nbsp; Feature ideas require the relevant build, roles, permissions and services.</div>', 'proof');
}
function claimsPage() {
  return sheet('claims','Release copy and review decisions','Internal review &nbsp; / &nbsp; 12 Dec 2026',
    heading('Campaign line &nbsp; / &nbsp; From “I” to “we.”','What we can put on screen','Lead with the founder’s result. Run the control demo beside it. Reserve the broader licensing line until the release terms support it.')+
    '<div class="claimGrid"><div class="copy"><div class="eyebrow">Scoped line &nbsp; / &nbsp; Film I</div><h3>C-Sweet Office and Memory are open source and free to use.</h3><p>Both carry Apache 2.0 licenses in the reviewed source. Check each additional package. Hardware, hosting, paid models and external services can cost extra.</p></div>'+
    '<div class="copy hold"><div class="eyebrow">Hold &nbsp; / &nbsp; Proposed full release line</div><h3>C-Sweet. Open source.<br>Free to use. Yours to host.</h3><p>Use only after confirming the core license, included packages and pricing. The local catalog lists 26 MIT, five proprietary and six unspecified agents. No root license was found in this checkout.</p></div></div>'+
    '<div class="directions">'+[
      ['Launch post','“Can you send me the link?” Mira can teach eight people to make a mug. She shouldn’t have to learn web development, marketing and business administration to fill those stools. Meet her AI team. Explore the C-Sweet developer preview.'],
      ['Self-hosting','“Run C-Sweet on your own infrastructure. With every required service and asset local, you can work offline.” Prove E03–05 on the release build. Online integrations, setup downloads and public sites need network access.'],
      ['Security','“Choose what an agent can access. Change your mind later.” Capture the grant, isolated runtime and denied read. Avoid rankings, certification claims or blanket promises about what data can leave.'],
      ['Blue Kiln','Verify the custom site, external checkout and hosting before filming. Use <a href="https://sos.wyo.gov/Business/Default.aspx">Wyoming’s official guidance</a> and <a href="https://sos.wyo.gov/Forms/Business/LLC/LLC-ArticlesOrganization.pdf">LLC form</a>. Mira handles filing and payment. Tax workpapers remain drafts.'],
      ['Distribution','Launch A with W’s booking demo. Follow with B–D as vertical posts. Pair E and I with the source link, then run F–H for technical and creator audiences. Caption every line and supply a static alternative.'],
      ['The first test','Compare A01 with “You make the mugs. Who makes the website?” Keep the rest fixed. Track preview-guide visits per 1,000 impressions with separate links. Check first-three-second retention before changing the edit.']
    ].map(([t,p])=>'<div><h3>'+t+'</h3><p>'+p+'</p></div>').join('')+'</div>'+
    '<div class="next"><b>Preview destination</b> <a href="https://github.com/CrosswiredStudios/C-Sweet#run-c-sweet-locally">github.com/CrosswiredStudios/C-Sweet</a><span>Confirm brand, access and links before distribution.</span></div>', 'claims');
}
el('book').innerHTML = cover()+brandPage()+films.map(filmPages).join('')+gifPage()+featurePage()+claimsPage();

const pages = [...document.querySelectorAll('.sheet')];
el('jump').onchange = e => {location.hash = e.target.value;};
function updateNav() {
  el('jump').value = (pages.findLast(p=>p.getBoundingClientRect().top < innerHeight*.35) || pages[0]).id;
}
addEventListener('scroll',updateNav,{passive:true});
updateNav();
el('print').onclick = () => window.print();
function status() {
  const count = Object.keys(edits).length;
  el('status').textContent = (count?count+' edited':'Select any shot to edit')+(canStore?'':' · Session only');
}
status();
let current;
// Rehearse the same storyboard frames with either Saturday session.
let hour = '2 PM';
function previewStep(step) {
  if (step==='morning' || step==='afternoon') {
    hour = step==='morning' ? '10 AM' : '2 PM';
    step = 'pay';
  }
  const back = {times:'shop',pay:'times',paid:'shop',full:'shop'}[step];
  el('previewFrames').innerHTML = '<div class="visual '+step+'">'+shopVisual(step,hour,true)+'</div>'+
    '<div class="buttons">'+(back?'<button data-next="'+back+'">'+(step==='paid'||step==='full'?'Start over':'Back')+'</button>':'')+
    (step==='shop'?'<button data-next="full">Test a full class</button>':'')+
    '<button data-close>Close preview</button></div>';
  el('previewFrames').querySelector('button').focus({preventScroll:true});
}
el('previewFrames').onclick = e=>{
  if (e.target.hasAttribute('data-close')) el('booking').close();
  else if (e.target.dataset.next) previewStep(e.target.dataset.next);
};
el('book').onclick = e => {
  if (e.target.dataset.clip) { playClip(e.target.dataset.clip,false); return; }
  const demo = e.target.closest('[data-preview]');
  if (demo) {
    hour = '2 PM';
    el('booking').showModal();
    previewStep(demo.dataset.preview);
    return;
  }
  const btn = e.target.closest('[data-edit]');
  if (!btn) return;
  current = shots.get(btn.dataset.edit);
  el('editTitle').textContent = 'Shot '+current.id+'   /   '+time(current.start)+' – '+time(current.end);
  for (const k of Object.keys(current.initial)) el(k).value = (edits[current.id]||current.initial)[k];
  el('review').showModal();
};
el('cancel').onclick = () => el('review').close();
function update() {
  try { localStorage.setItem(savedKey,JSON.stringify(edits)); } catch { canStore = false; }
  status();
  el('review').close();
  el(current.id).outerHTML = shotCard(current);
  el('loops').querySelectorAll('article').forEach((card,i)=>{
    if (loops[i][0] === current.id) card.querySelector('.visual').outerHTML = illustrate(current.kind,(edits[current.id]||current.initial).super);
  });
  el(current.id).querySelector('button').focus({preventScroll:true});
}
el('original').onclick = () => { delete edits[current.id]; update(); };
el('editor').onsubmit = e => {
  e.preventDefault();
  const draft = Object.fromEntries(Object.keys(current.initial).map(k=>[k,el(k).value.trim()]));
  if (JSON.stringify(draft)===JSON.stringify(current.initial)) delete edits[current.id];
  else edits[current.id] = draft;
  update();
};
el('export').onclick = ()=>{
  const lines = ['# C-Sweet launch storyboard review',''];
  for (const [id,s] of shots) {
    if (!edits[id]) continue;
    lines.push('## '+id+'  /  '+time(s.start)+' to '+time(s.end),'');
    for (const [k,label] of Object.entries({super:'On screen',spoken:'Voice',action:'Direction',note:'Note'})) {
      if (s.initial[k]!==edits[id][k]) lines.push('**'+label+'**  '+(edits[id][k]||'(remove)'),'');
    }
  }
  if (lines.length===2) for (const id of shots.keys()) lines.push('- '+id+'  ');
  const a = document.createElement('a');
  a.href = URL.createObjectURL(new Blob([lines.join('\n')],{type:'text/markdown;charset=utf-8'}));
  a.download = 'C-Sweet-review.md';
  a.click();
  setTimeout(()=>URL.revokeObjectURL(a.href),2000);
};
