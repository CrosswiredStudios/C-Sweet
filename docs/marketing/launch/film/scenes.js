// Film A. Art stays on rigid plates. Motion is in the camera, light, type and drawn layers.
function miraFilm(canvas,images,svg,shots){
  const c=canvas.getContext('2d',{alpha:false}),brand=brandRenderer(canvas,svg);
  const W=1920,H=1080,pi=Math.PI;
  const paper='#fffaf3',ink='#261d39',blue='#273cb4',rose='#ffac85',gold='#ffbb33',mint='#bde9dd',lilac='#d9d3f8',navy='#162747';
  const clamp=x=>Math.min(1,Math.max(0,x)),mix=(a,b,k)=>a+(b-a)*k;
  const ease=(v,a=0,d=1)=>{let k=clamp((v-a)/d);return k*k*k*(10-15*k+6*k*k)};
  const pop=(v,a=0,d=.43)=>{let k=clamp((v-a)/d)-1;return 1+2.45*k**3+1.45*k*k};
  function place(x,y,fn,z=1,r=0,opacity=1){
    if(z<=0||opacity<=0)return;
    c.save();c.globalAlpha*=clamp(opacity);c.translate(x,y);if(r)c.rotate(r);if(z!==1)c.scale(z,z);fn();c.restore();
  }
  const fade=(a,fn)=>place(0,0,fn,1,0,a);
  function rise(t,delay,fn,dy=52,d=.5){const k=ease(t,delay,d);place(0,dy*(1-k),fn,1,0,k)}
  function rect(x,y,w,h,r=0){c.beginPath();c.roundRect(x,y,w,h,r)}
  function box(x,y,w,h,color,r=0){rect(x,y,w,h,r);c.fillStyle=color;c.fill()}
  const bg=color=>box(0,0,W,H,color);
  function mask(x,y,w,h,r,fn){c.save();rect(x,y,w,h,r);c.clip();fn();c.restore()}
  function disc(x,y,r,col){if(r<=0)return;c.beginPath();c.arc(x,y,r,0,pi*2);c.fillStyle=col;c.fill()}
  function path(col,width,draw){c.lineCap=c.lineJoin='round';c.strokeStyle=col;c.lineWidth=width;c.beginPath();draw();c.stroke()}
  function line(x,y,X,Y,col,w=3){path(col,w,()=>{c.moveTo(x,y);c.lineTo(X,Y)})}
  function type(str,x,y,size,col=ink,style='bold',align='left',spacing=0){
    c.font=({bold:'700 @ "Segoe UI",sans-serif',normal:'500 @ "Segoe UI",sans-serif',ital:'italic @ Georgia,serif',serif:'@ Georgia,serif',cap:'700 @ "Segoe UI",sans-serif'})[style].replace('@',size+'px');
    c.fillStyle=col;c.textAlign=align;c.textBaseline='middle';c.letterSpacing=spacing+'px';c.fillText(str,x,y);
  }
  const cap=(s,x,y,col=blue,a='left',size=26)=>type(s.toUpperCase(),x,y,size,col,'cap',a,3);
  const mid=(s,x,y,size,col=ink,font='bold')=>type(s,x,y,size,col,font,'center');
  function paperCard(x,y,w,h,r=24,col=paper){
    c.save();c.shadowColor='#1c123339';c.shadowBlur=46*canvas.width/W;c.shadowOffsetY=18*canvas.width/W;
    box(x,y,w,h,col,r);c.restore();
  }
  function pill(x,y,w,msg,col=ink,text=paper,h=78,size=32){
    box(x-w/2,y-h/2,w,h,col,h/2);mid(msg,x,y-2,size,text);
  }
  function check(x,y,z=1,col=blue,bg=paper){
    place(x,y,()=>{disc(0,0,30,col);path(bg,6,()=>{c.moveTo(-13,-1);c.lineTo(-3,10);c.lineTo(14,-10)})},z)
  }
  function accent(x,y,width,k,col=gold){
    if(!k)return;
    mask(x-10,y-40,(width+20)*k,80,0,()=>path(col,10,()=>{c.moveTo(x,y);c.quadraticCurveTo(x+width*.53,y-19,x+width,y-5)}));
  }
  function touch(x,y,t,at,color=paper){
    const k=clamp((t-at)/.5);
    if(k<=0||k>=1)return;
    fade(1-k,()=>{disc(x,y,17+8*k,color);path(color,5,()=>c.arc(x,y,18+87*k,0,pi*2))});
  }
  function art(key,x=0,y=0,w=W,h=H,z=1,u=.5,v=.5){
    const im=images[key[0]],n='fg'.includes(key[0])?2:3,j=+key[1],cw=im.width/n,ch=im.height/n;
    const scale=Math.max(w/(cw-8),h/(ch-8))*z,sw=w/scale,sh=h/scale;
    const sx=j%n*cw+4+(cw-8-sw)*u,sy=Math.floor(j/n)*ch+4+(ch-8-sh)*v;
    c.drawImage(im,sx,sy,sw,sh,x,y,w,h);
  }
  function portrait(id,x,y,r){
    disc(x,y,r+6,paper);mask(x-r,y-r,r*2,r*2,r,()=>c.drawImage(images[id],x-r,y-r,r*2,r*2));
  }
  const team=[['chief','Evelyn'],['affairs','Simone'],['formation','Theo'],['dev','Daniel'],['qa','Priya'],['cmo','Elena'],['social','Maya']];
  function cast(list,x,y,t,r=91,gap=238,col=ink){
    list.forEach((j,i)=>{const [id,name]=team[j];place(x+(i-(list.length-1)/2)*gap,y,()=>{
      portrait(id,0,0,r);mid(name,0,r+45,36,col)
    },pop(t,i*.09))});
  }
  function stamp(s='Illustrative workflow'){
    const w=s.length*16+64;
    box(64,60,w,53,'#241a36db',28);cap(s,64+w/2,86,paper,'center',21);
  }
  function light(t){
    c.save();c.globalCompositeOperation='screen';
    const x=600+110*Math.sin(.55*t),g=c.createRadialGradient(x,0,40,x,0,1250);
    g.addColorStop(0,'#ffba5f23');g.addColorStop(1,'#ff9a4a00');bg(g);
    for(let i=0;i<95;i++){
      const a=.19+.16*Math.sin(t*2+i**2),u=(i*346.29+t*(i%6+6))%2110-100,v=((i*177.39-t*16+2100)%1220)-50;
      c.globalAlpha=a;disc(u+13*Math.sin(i*13+t),v,1.1+(i%9)*.31,'#ffda98');
    }c.restore();
  }
  function shot(key,t,z1,z2,u=.5,v=.5){
    art(key,0,0,W,H,mix(z1,z2,clamp(t)),u,v);light(now);
  }
  function shade(from,to,alpha=.7){
    const g=c.createLinearGradient(...from,...to);g.addColorStop(0,'rgba(30,15,46,'+alpha+')');g.addColorStop(1,'#1e0f2e00');bg(g)
  }
  function seats(x,y,t,{step=.093,gap=100,r=37,filled=8,first=false}={}){
    for(let i=0;i<8;i++){
      const k=pop(t,step*i,.32);
      place(x+(i-3.5)*gap,y,()=>{
        disc(0,7,r,'#9f503f');disc(0,0,r,first&&!i?mint:rose);
        if(i<filled)mid(''+(i+1),0,-3,r*.93,ink);
      },k)
    }
  }
  // Original class invitation and a consistent product identity throughout the order.
  function kiln(x,y,col=blue){
    place(x,y,()=>{
      path(col,5,()=>{c.arc(36,0,12,-pi/2,pi/2)});
      box(-4,-16,42,33,col,[3,3,14,14]);line(1,23,36,23,col,4);
      cap('Blue Kiln Pottery',70,0,col,'left',27)
    })
  }
  function arrow(x,y,col){
    path(col,5,()=>{c.moveTo(x-18,y);c.lineTo(x+18,y);c.moveTo(x+4,y-14);c.lineTo(x+18,y);c.lineTo(x+4,y+14)})
  }
  function windowDots(x,y){[rose,gold,'#72ccb6'].forEach((v,i)=>disc(x+i*31,y,9,v))}
  const classes='Saturday, May 8';
  let now;
  function story(id,t,d){
    const f=t/d;
    switch(id){
    case 'A01':{
      shot('s1',f,1,1.11,.29,.76);
      shade([0,H],[0,570],.41);
      const k=pop(t,.38);
      place(763,811,()=>{
        paperCard(-618,-100,1236,200,48);disc(-513,0,57,rose);
        mid('J',-513,-5,56,ink,'serif');
        cap('New message',-422,-41,blue,'left',25);
        type('Can you send me the link?',-424,27,66,ink,'bold','left',-1.2)
      },k,0,1-ease(t,2.54,.32));
      if(t>=2.9)shot('s2',(t-2.9)/1.1,1.04,1.12,.66,.2);
      break}
    case 'A02':{
      if(t<1.88)shot('p0',t/1.88,1.17,1,.5,.07);
      else{
        shot('f0',(t-1.88)/2.12,1.01,1.06,.77,.63);
        shade([0,1040],[870,285],.72);
        rise(t,1.9,()=>{type('Mira',115,785,124,paper,'ital');cap('Blue Kiln Pottery',121,900,paper);accent(118,854,238,ease(t,2.18,.46))});
      }break}
    case 'A03':{
      shot('s3',f,1.37,1,.5,.5);
      fade(ease(t,0,.62)*.57,()=>bg(ink));
      rise(t,.05,()=>mid('Eight stools.',960,423,143,paper,'serif'));
      rise(t,1.01,()=>mid('Zero websites.',960,606,148,rose,'ital'));
      accent(1020,720,369,ease(t,1.46,.65));
      break}
    case 'A04':{
      shot('s4',f,1.23,1.19,.99,.44);
      const k=ease(t,.63,.71);shade([1920,560],[1010,560],.64*k);
      place(1930-761*k,293,()=>{
        paperCard(0,0,866,615,38);
        type('C-Sweet',52,81,45,navy);type('Personal Assistant',816,83,34,blue,'normal','right');
        line(50,152,816,152,'#ded7d5',3);
        for(const [i,txt] of ['I want to teach','Saturday workshops.'].entries())
          rise(t,1.12+.58*i,()=>type(txt,52,255+94*i,69,ink,'serif'));
        rise(t,3.36,()=>{box(52,454,760,108,mint,17);check(108,508,.9);type('Workshop brief ready',164,505,39)});
      },.805,0,k);
      break}
    case 'A05':{
      shot('s3',f,1.03,1.16);fade(.79,()=>bg(ink));
      const k=ease(t,-.18,.78),x=mix(965,477,k);
      place(x,458,()=>{
        disc(0,0,260+7*Math.sin(t*6),lilac);portrait('chief',0,0,239);
        mid('Evelyn',0,360,64,paper,'serif');cap('AI Chief of Staff',0,438,mint,'center');
      },.75+.25*k);
      rise(t,.48,()=>{cap('Saturday workshops',855,302,rose);type('How many people',848,449,91,paper,'serif')});
      rise(t,1.49,()=>type('can you teach',848,570,91,paper,'serif'));
      rise(t,2.29,()=>type('at once?',848,691,96,mint,'ital'));
      for(let i=0;i<38;i++){
        const h=5+ease(t,.45,.24)*(1-ease(t,3.84,.38))*Math.abs(Math.sin(t*7+i*.36))*Math.abs(35*Math.cos(t*3-i*3.5));
        box(856+i*14,860-h,7,h*2,rose,4);
      }
      break}
    case 'A06':{
      bg(ink);const k=ease(t,3.24,.71);place(960,499-183*k,()=>{
        cap('Blue Kiln   /   Saturdays',0,-205,mint,'center');
        mid('8 seats per class',0,-81,102,paper,'serif');
        seats(0,64,t-.24,{gap:132,r:48});
        rise(t,1.29,()=>mid('10 AM   &   2 PM',-272,212,49,paper));
        rise(t,2.37,()=>{line(-21,182,-21,246,rose);mid('$65 with clay',258,212,49,paper)});
      },1-k*.25);
      fade(k,()=>{cast([0,1,2,3,4,5,6],960,658,t-3.45,72,187,paper);
        const ok=t>=5.08;pill(960,916,586,ok?'Team & access approved':'Review team & access',ok?mint:lilac,ink,92,37);
        touch(1169,919,t,5.04,blue)});
      break}
    case 'A07':{
      bg(lilac);
      disc(427,1195,724+27*f,rose);
      cap('Business setup',419,274,blue,'center');
      cast([1,2],419,506,t,137,333);
      place(767+165*(1-ease(t,.1,.64)),158,()=>{
        place(498,376,()=>box(-499,-373,1000,751,'#ffdc9b',18),1,-.044);
        paperCard(0,0,998,747,18);
        cap('Wyoming LLC',71,101);type('Filing checklist',68,215,89,ink,'serif');
        line(72,302,920,302,'#e1d6ce');
        ['Business name','Office address','Registered agent details'].forEach((s,i)=>{
          rise(t,1.03+i*.88,()=>{
            const y=386+121*i;
            if(i===2){box(48,y-56,894,114,'#ffe1c6',16);disc(111,y,29,ink);mid('!',111,y-2,39,paper)}
            else check(111,y,1,blue);
            type(s,173,y-3,44);
          })
        });
      },1,0,ease(t,.08,.55));
      stamp();break}
    case 'A08':{
      shot('p1',f,1.16,1,.97,.77);
      shade([0,H],[0,630],.78);
      const k=ease(t,1.9,.46);
      fade(1-k,()=>{pill(960,886,1045,'Missing information    /    Registered agent',paper,ink,112,40)});
      place(960,877,()=>{pill(0,0,854,'Mira reviews and files',ink,paper,128,51)},.92+.08*k,0,k);
      break}
    case 'A09':{
      bg(rose);disc(1540,154,663+64*f,'#ffc9a6');
      const k=ease(t,1.27,.83);
      place(960-627*k,436-15*k,()=>{
        portrait('dev',0,0,182);
        mid('Daniel',0,267,76,ink,'serif');cap('Developer',0,352,blue,'center');
      },pop(t,0,.4)*(1-.24*k));
      place(2070-k*1470,135,()=>{
        paperCard(0,0,1225,808,28);windowDots(57,48);
        mid('Website preview',623,45,27,ink,'normal');line(0,95,1225,95,'#ded7da',2);
        mask(38,232,508,429,19,()=>art('s5',38,232,508,429,1+.01*f,.56));
        kiln(600,214);
        type('Make your',594,373,96,ink,'serif');type('first mug.',594,481,99,blue,'ital');
        type('Beginners   ·   $65 with clay',599,596,40,ink,'normal');
        rise(t,2.67,()=>{
          box(599,667,526,89,blue,15);type('Choose a class',635,710,41,paper);arrow(1063,712,paper);
          touch(1065,708,t,5.45);
        });
      });
      stamp('Sample website');break}
    case 'A10':{
      bg(lilac);disc(80,943,671+f*85,'#b7b1ee');
      place(389,451,()=>{
        portrait('qa',0,0,177);mid('Priya',0,275,82,ink,'serif');cap('Quality assurance',0,375,blue,'center')
      },pop(t,0,.43));
      paperCard(738,136,1047,800,32);
      kiln(838,239);type('Saturday at 2 PM',833,373,82,ink,'serif');
      seats(1259,526,t,{step:.067,gap:109,r:42});
      const hit=ease(t,1.84,.3);
      if(hit<1){
        const p=ease(t,.89,.91);
        place(1261+228*(1-p),729+75*(1-p),()=>{pill(0,0,440,'Try booking #9',blue,paper,101,42);touch(154,1,t,1.72)},1,0,1-hit);
      }
      place(1260+Math.sin(t*57)*12*(1-hit),715,()=>{
        mid('Class full',0,-39,72,blue,'serif');
        mid('8 of 8 seats booked',0,58,41);
      },.95+.05*hit,0,hit);
      rise(t,3.53,()=>{pill(1261,920,568,'Mira approves preview',mint,ink,89,39)});
      stamp('Capacity test');break}
    case 'A11':{
      shot('p2',f,1.04,1,.87,.4);
      const k=ease(t,1.17,.52);
      fade(k,()=>bg(mint));
      if(k){
        place(411,444,()=>{cap('Marketing',0,-185,blue,'center');cast([5,6],0,0,t-1.49,111,265);
          type('One photo.',-273,286,89,ink,'serif');type('Two invitations.',-277,389,81,blue,'ital')},1,0,k);
        for(let j=0;j<2;j++){
          const q=ease(t,1.33+j*.82,.8);
          place(1026+j*518,526+188*(1-q)+j*56,()=>{
            paperCard(-249,-359,498,718,j?30:4);
            if(j){disc(-182,-291,28,blue);type('Blue Kiln Pottery',-128,-293,29);mid('•••',193,-291,29)}
            else cap('Blue Kiln Pottery',0,-298,blue,'center',21);
            art('s5',-221,-237,442,336,1,.53);
            mid('Throw your first',0,158,44,ink,'serif');mid('vessel.',0,210,48,ink,'ital');
            if(j)pill(0,294,424,'Book a class',blue,paper,69,31);
            else mid('Saturdays  ·  $65  ·  Book online',0,289,26,blue);
            cap(j?'Social draft':'Flyer draft',0,415,ink,'center',23);
          },.82+.18*q,(j?1:-1)*(.058+.16*(1-q)),q);
        }
      }
      fade(ease(t,1.07,.105)*(1-ease(t,1.18,.28)),()=>bg(paper));
      break}
    case 'A12':{
      bg(ink);
      cap('Mira’s edit',960,218,mint,'center',29);
      mid('Throw your first vessel.',960,390,81,paper,'serif');
      const k=ease(t,.27,.59);
      if(k)line(486,393,486+k*948,378,rose,10);
      rise(t,.89,()=>mid('Make your first mug.',960,625,142,rose,'ital'),87,.63);
      const ok=t>=3.22;
      rise(t,2.15,()=>{pill(960,869,586,ok?'Flyer & post approved':'Approve flyer & post',ok?mint:paper,ink,97,40);touch(1178,870,t,3.19,blue)});
      break}
    case 'A13':{
      shot('f1',f,1,1.07,.73,.32);
      shade([0,305],[908,355],.63);
      rise(t,.19,()=>{type('We’d love to',104,339,107,paper,'serif');type('have you.',101,469,120,paper,'ital')});
      rise(t,1.19,()=>{box(108,604,649,132,paper,26);
        mask(120,616,113,108,16,()=>art('s5',120,616,113,108));
        type('Blue Kiln Pottery',262,641,37);
        type('Book a class',262,694,32,blue);
        arrow(695,666,blue);
      });
      accent(113,407,144,ease(t,2.78,.46));
      rise(t,3.23,()=>{const sent=t>3.97;pill(633,816,241,sent?'Sent':'Send',sent?mint:rose,ink,80,33);touch(676,816,t,3.93)});
      break}
    case 'A14':case 'A15':case 'A16':{
      const a=id==='A14',b=id==='A15';
      if(!a&&!b&&t>=3.36){shot('p5',(t-3.36)/1.64,1,1.12,.74,.48);break}
      const k=a?ease(t,.28,.68):1;
      const slide=a?k:b?ease(t,0,.28):ease(t,0,.31);
      const w=W-940*k;
      bg(a?rose:b?lilac:mint);
      if(b)art('s5',0,0,w,H,1+.021*f,.6,.53);
      else art('p4',0,0,w,H,a?1.03+.053*f:1.15-.17*f,.52,.5);
      light(now);
      place(1060+64*(1-slide),115,()=>{
        paperCard(0,0,786,850,33);
        if(a){
          kiln(73,93);mask(0,185,786,204,0,()=>art('s3',0,185,786,204));
          type(classes,69,484,68,ink,'serif');
          type('One seat   ·   $65',71,592,44,ink,'normal');
          const selected=t>=1.86;
          ['10 AM','2 PM'].forEach((s,i)=>{
            const x=224+333*i,yes=selected&&i;
            box(x-149,673,298,102,yes?blue:lilac,15);
            mid(s,x,719,47,yes?paper:ink)
          });
          touch(605,742,t,1.79);
          rise(t,2.34,()=>{check(492,679,.73,mint,ink)});
        }else if(b){
          cap('Payment provider',71,102);type('Checkout',67,238,93,ink,'serif');
          mask(70,350,164,164,20,()=>art('s5',70,350,164,164));
          type('Blue Kiln Pottery',264,367,43);type('Sat, May 8   /   2 PM',264,433,35,ink,'normal');type('1 seat with clay',264,484,35,ink,'normal');
          line(73,552,713,552,'#d8ced0',2);type('Total',70,613,43);type('$65',714,613,50,blue,'bold','right');
          box(70,691,643,98,blue,16);mid(t>3.44?'Processing…':'Pay $65   /   Test',390,736,44,paper);touch(579,744,t,3.28);
        }else{
          check(393,135,pop(t,.04)*2.15,blue);
          mid('You’re in!',393,307,104,ink,'serif');
          mid('Sat, May 8   /   2 PM',393,430,46);
          mid('One seat   ·   $65 paid',393,506,40,ink,'normal');
          mid('Look for the blue door.',393,617,47,blue,'ital');
          rise(t,1.41,()=>{box(53,699,680,101,mint,18);cap('Class roster',83,746,ink,'left',22);type('01   /   Jules',699,746,39,ink,'bold','right')});
        }
      },1,0,slide);
      if(k>.5)fade((k-.5)*2,()=>stamp(a?'Sample website':b?'Test checkout':'Test confirmation'));
      break}
    case 'A17':{
      if(t<2.66){
        shot('f2',t/2.66,1.045,1.13,.51,.2);
        fade(1-ease(t,2,.48),()=>pill(377,898,544,'Saturday   /   2 PM',ink,paper,108,44));
      }else if(t<4.82){
        shot('p6',(t-2.66)/2.16,1,1.18,.57,1);
      }else{
        // Reframe toward the handle to meet the C in the animated end mark.
        const k=ease(t,4.87,1.11);
        const close=ease(t,5.39,.61);
        bg(paper);
        c.save();c.beginPath();c.arc(953,414,1460-1210*close,0,2*pi);c.clip();
        const shrink=ease(t,5.64,.36);
        art('f3',453*shrink,-21*shrink,W*(1-.13*shrink),H*(1-.13*shrink),1.01+.54*k-.55*shrink,0,.51);light(now);
        c.restore();
        fade(.78*ease(t,5.81,.2),()=>bg(paper));
      }
      break}
    }
  }
  const outro=shots.at(-1).start;
  const next=shots[0].key?miraSecond({c,W,H,images,shots,paper,ink,blue,rose,gold,mint,lilac,navy,
      clamp,mix,ease,pop,place,fade,rise,box,bg,mask,disc,path,line,type,cap,mid,paperCard,pill,
      check,accent,touch,art,portrait,cast,stamp,light,shot,shade,seats,kiln,arrow,windowDots,story}):null;
  return time=>{
    now=time;
    if(time<2||time>=outro){brand(time<2?'intro':'outro',time<2?time:time-outro);return}
    const s=shots.find(q=>time>=q.start&&time<q.end);
    c.save();c.setTransform(canvas.width/W,0,0,canvas.height/H,0,0);
    c.imageSmoothingEnabled=true;c.imageSmoothingQuality='high';c.globalAlpha=1;
    (next||story)(s.key||s.id,time-s.start,s.end-s.start);
    c.restore();
  };
}

