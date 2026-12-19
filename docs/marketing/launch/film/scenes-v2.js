// The studio, agent conversation, project activity and customer story share one clock.
function miraSecond({c,W,H,images,shots,paper,ink,blue,rose,gold,mint,lilac,navy,clamp,mix,ease,pop,place,fade,rise,box,bg,mask,disc,path,line,type,cap,mid,paperCard,pill,check,accent,touch,art,portrait,cast,stamp,light,shot,shade,seats,kiln,arrow,windowDots,story}){
  const people={
    chief:['Evelyn','AI Chief of Staff'],dev:['Daniel','Website developer'],qa:['Priya','Quality assurance'],
    social:['Maya','Social media'],cmo:['Elena Marquez','Marketing lead'],formation:['Theo','Business formation'],tax:['Elena Morales','Tax preparer']
  };
  function person(id,x,y,r=62,white=false,desc=''){
    portrait(id,x,y,r);
    type(people[id][0],x+r+30,y-24,47,white?paper:ink);
    cap(desc||people[id][1],x+r+31,y+37,white?mint:blue,'left',22);
  }
  function dots(x,y,t,col){
    for(let i=0;i<3;i++)disc(x+35*i,y-12*Math.sin(Math.max(0,t*7-i*.7)),10,col)
  }
  function signal(x,y,t,amount,col=blue){
    for(let i=0;i<29;i++){
      const h=5+amount*Math.abs(32*Math.sin(t*6+i*.33)*Math.cos(i*2.3+t*8));
      box(x+i*14,y-h,8,h*2,col,4)
    }
  }
  function speak(id,t,rows,{start=0,until=4.6,x=115,y=194,w=850,h=685,sz=74,slow=.64}={}){
    rise(t,start,()=>{
      paperCard(x,y,w,h,38);
      person(id,x+122,y+126,66);
      line(x+52,y+238,x+w-52,y+238,'#ded3d6',2);
      rows.forEach((r,i)=>rise(t,start+.18+i*slow,()=>{
        const italic=i===rows.length-1;
        type(r,x+53,y+326+i*(sz+18),sz,italic?blue:ink,italic?'ital':'serif');
      },29,.46));
      signal(x+55,y+h-76,t,ease(t,start+.1,.32)*(1-ease(t,until,.4)));
    },36,.38)
  }
  function wordmark(x,y,z=1){
    place(x,y,()=>{c.drawImage(images.logo,-6,-67,131,131);type('-Sweet',119,-10,146,navy,'bold','left',-4)},z)
  }
  function active(x,y,label,t,at,done,complete){
    const p=ease(t,at,.32);if(!p)return;
    place(x,y+32*(1-p),()=>{
      const yes=t>=done;
      pill(0,0,578,yes?complete:label,yes?mint:ink,yes?ink:paper,90,38);
      touch(191,8,t,done,blue)
    },1,0,p)
  }
  function section(x,y,s,detail){
    cap(s,x,y,rose);type(detail,x-4,y+86,68,paper,'serif')
  }
  function frame(key,x,y,w,h,r=20,z=1,u=.5,v=.5){
    mask(x,y,w,h,r,()=>art(key,x,y,w,h,z,u,v));
  }
  // Build the same page that Jules will see at checkout.
  function site(t,x,y,z=1,draft=false){
    place(x,y,()=>{
      paperCard(0,0,950,616,27);windowDots(48,50);
      mid('Blue Kiln Pottery',510,48,29,ink,'normal');
      line(0,97,950,97,'#e1dad7',2);
      frame('s5',39,146,399,422,11,1,.58);
      cap(draft?'Blue Kiln':'Saturdays',489,188,blue,'left',24);
      type(draft?'Saturday':'Make your',485,279,75,ink,'serif');
      type(draft?'classes':'first mug.',483,363,82,blue,'ital');
      rise(t,.32,()=>type('$65 including clay',488,447,37,ink,'normal'));
      rise(t,1.58,()=>{box(486,494,413,72,blue,12);type('Choose a class',512,527,35,paper);arrow(855,530,paper)});
    },z);
  }
  function msg(x,y,texts,t,at,who,right=false,w=764){
    const h=117+texts.length*68;
    rise(t,at,()=>{
      paperCard(x,y,w,h,39,right?mint:paper);
      cap(who,x+49,y+55,blue,'left',24);
      texts.forEach((s,i)=>type(s,x+48,y+128+i*67,47,ink,'normal'));
    },57,.39);
  }
  function graph(t){
    const q=ease(t,.04,1.63);
    bg(ink);
    // Pull out from Theo so the company structure becomes visible.
    const nodes=[
      [960,228,'chief','Coordinating',11.31],
      [340,551,'dev','Website',3.67],
      [960,551,'cmo','Marketing',6.54],
      [1580,551,'formation','Filing checklist',9.52],
      [340,874,'qa','Booking test',4.84],
      [960,874,'social','Social post',8.55]
    ];
    const scale=3.9-2.9*q;
    place(mix(960,1580,q),mix(511,551,q),()=>{
      c.translate(-1580,-551);
      for(const [i,j] of [[0,1],[0,2],[0,3],[1,4],[2,5]]){
        const [x,y]=nodes[i],[X,Y]=nodes[j],k=(t*.65+j*.29)%1;
        const hh=(y+Y)/2;
        path('#7c7192',5,()=>{c.moveTo(x,y+68);c.bezierCurveTo(x,hh+52,X,hh-52,X,Y-68)});
        const a=1-k;
        const bx=x*a*a*(1+2*k)+X*k*k*(3-2*k);
        const by=(y+68)*a**3+3*(hh+52)*a*a*k+3*(hh-52)*a*k*k+(Y-68)*k**3;
        disc(bx,by,10,t>=nodes[j][4]?mint:gold)
      }
      for(const [x,y,id,role,at] of nodes){
        const done=t>=at,dock=pop(t,at,.39);
        place(x,y,()=>{
          box(-267,-98,534,196,done?mint:paper,27);
          portrait(id,-184,-1,60);
          type(id==='cmo'?'Elena':people[id][0],-96,-35,43,ink);
          type(role,-96,27,33,ink,'normal');
          if(done)place(120,-87,()=>{pill(0,0,244,'Complete',blue,paper,62,31);check(-90,0,.55,mint,blue)},dock);
          else dots(162,-37,t,'#9379b5');
        },1+.04*Math.max(0,Math.sin((t-at)*9))*(t>at&&t<at+.36?1:0))
      }
      // The safe failure of a ninth booking is part of the QA work.
      place(1580,874,()=>{
        box(-267,-98,534,196,'#433551',26);
        if(t<6.68){
          cap('Booking test',-223,-48,rose,'left',21);
          type('8 seats. No ninth booking.',-223,25,34,paper);
        }else if(t<11.25){
          cap('Wyoming LLC',-223,-48,rose,'left',21);
          type('Mira reviews and files.',-223,25,37,paper,'serif');
        }else{
          cap('Blue Kiln Pottery',-223,-48,mint,'left',21);
          type('Ready for Mira',-223,25,47,paper,'serif');check(197,26,.94,blue)
        }
      })
    },scale);
    fade(q,()=>{
      cap('Blue Kiln Pottery',78,94,rose);
      disc(1513,95,10+2*Math.sin(t*6),mint);cap('Team activity',1545,94,mint,'left',23);
    });
    rise(t,1.4,()=>cap('Illustrative workflow',960,1036,'#c6bdd4','center',20),7)
  }
  function post(x,y,i,t){
    const p=ease(t,1.32+i*.29,.61);
    if(!p)return;
    const chosen=i===1&&t>=4.98;
    place(x,y+65*(1-p)-(chosen?17:0),()=>{
      if(chosen)box(-275,-335,550,670,blue,27);
      paperCard(-264,-324,528,648,22);
      cap('Blue Kiln   /   0'+(i+1),-227,-269,blue,'left',22);
      frame(['p0','s5','p7'][i],-232,-215,464,304,12);
      const lines=[['Get your','hands muddy.'],['Throw your','first vessel.'],['Bring a friend.','Make a pair.']][i];
      mid(lines[0],0,158,60,ink,'serif');mid(lines[1],0,228,63,blue,'ital');
      if(chosen)check(236,-305,1.28,blue);
    },.93+.07*p,0,p)
  }
  return (key,t,d)=>{
    const f=t/d;
    switch(key){
      case 'craft':{
        if(t<1.96)shot('p0',t/2,1.14,1,.5,.2);
        else{
          shot('f0',(t-1.96)/2,1,1.055,.74,.55);
          shade([0,1030],[830,285],.73);
          rise(t,1.94,()=>{type('Mira',113,762,132,paper,'ital');cap('Blue Kiln Pottery',121,890,paper);accent(115,836,256,ease(t,2.15,.5))})
        }
        break}
      case 'reach':{
        if(t<5.78){
          shot('s3',f,1.06,1.2,.54,.5);fade(.73,()=>bg(ink));
          const labels=['Build a website','Market my classes','File the paperwork'];
          labels.forEach((l,i)=>rise(t,[.1,1.71,3.98][i],()=>{
            cap('0'+(i+1),269,328+i*206,rose,'left',37);
            type(l,390,318+i*206,119,paper,'serif');
          }));
        }else{
          shot('s6',f,1.04,1.19);shade([0,890],[1760,130],.95);fade(.18,()=>bg(ink));
          rise(t,5.93,()=>type('Pay for help?',122,466,124,paper,'serif'));
          rise(t,8,()=>type('Out of reach.',122,648,143,rose,'ital'));
          accent(133,775,751,ease(t,8.5,.68));
        }
        break}
      case 'signup':{
        shot('g0',f,1.01,1.1,.71,.56);
        const q=ease(t,.55,.64);
        place(1930-939*q,210,()=>{
          paperCard(0,0,818,631,40);
          wordmark(163,150,.9);
          rise(t,1.31,()=>{mid('Welcome, Mira.',409,324,75,ink,'serif');
            const yes=t>2.4;
            pill(409,491,644,yes?'Account created':'Sign up',yes?mint:blue,yes?ink:paper,112,42);touch(592,488,t,2.35,blue);
          });
          const e=ease(t,3.46,.63);
          fade(e,()=>{box(15,23,788,590,paper,28);portrait('chief',409,207,135);mid('Evelyn',409,404,83,ink,'serif');cap('AI Chief of Staff',409,490,blue,'center');dots(375,563,t,blue)});
        },1,0,q);break}
      case 'hello':{
        shot('s4',f,1.22,1.12,.98,.51);
        shade([1920,450],[755,545],.7);
        speak('chief',t,['Hi, let’s help you','build a team!'],{x:1014,y:181,w:795,h:660,sz:73,slow:.36});
        const q=ease(t,1.95,.43);
        fade(q,()=>{box(1044,438,726,303,paper);
          type('What kind of business',1064,519,65,ink,'serif');
          type('are you building?',1064,614,79,blue,'ital')});break}
      case 'workshops':{
        bg(rose);disc(1718,780,775+44*f,'#ffc29e');
        place(1060,104,()=>{
          paperCard(0,0,711,863,6);
          art('s5',28,28,655,648,1+.015*f,.57);
          mid('Blue Kiln Pottery',355,764,61,ink,'ital');
        },1,.04-.06*f);
        rise(t,.11,()=>type('Saturday',127,423,146,ink,'serif'));
        rise(t,.52,()=>type('workshops',124,580,154,blue,'ital'));
        rise(t,2.68,()=>{cap('Make your own clay mug',140,775,ink,'left',32);accent(140,710,622,ease(t,2.34,.55),paper)});
        break}
      case 'question':{
        shot('s3',f,1.17,1,.54,.42);fade(.48,()=>bg(ink));
        speak('chief',t,['How many people?','What times?'],{x:495,y:192,w:930,h:688,sz:84,slow:2.04});break}
      case 'seats':{
        bg(ink);disc(1820,-180,615+36*f,'#3f2c4c');disc(76,1385,672-55*f,'#3f2c4c');
        cap('Blue Kiln    /    Saturdays',960,204,mint,'center',32);
        rise(t,.05,()=>mid('8 seats per class',960,350,129,paper,'serif'));
        seats(960,556,t-.24,{gap:162,r:60});
        rise(t,1.26,()=>{pill(563,807,302,'10 AM',paper,ink,112,47);pill(900,807,302,'2 PM',paper,ink,112,47)});
        rise(t,2.45,()=>{line(1103,736,1103,880,rose);type('$65',1176,788,86,paper,'serif');type('including clay',1177,864,36,mint)});
        break}
      case 'web':{
        shot('g0',f,1.08,1,.52,.5);shade([1910,400],[779,530],.7);
        speak('chief',t,['Do you need','a website?'],{x:1000,y:126,w:797,h:616,sz:80,slow:.3,until:1.48});
        rise(t,1.93,()=>pill(1397,847,795,'Yes, with booking and payment',mint,ink,117,39));
        const k=ease(t,4.55,.56);fade(k,()=>{
          bg(lilac);disc(960,1127,674+23*t,rose);
          rise(t,4.76,()=>{portrait('dev',960,360,188);mid('Daniel',960,660,101,ink,'serif');
            cap('Website developer',960,766,blue,'center',31);pill(960,909,610,'Hired by Evelyn',ink,paper,103,42)});
        });break}
      case 'parallel':{
        bg(lilac);person('dev',172,213,67);
        const k=ease(t,1.68,.58);
        site(t,97,364,.959,true);
        box(97,315,903,11,'#c3b8e8',8);box(97,315,903*(.13+.7*f),11,blue,8);
        fade(1-k,()=>{box(536,489,444,406,paper);for(let i=0;i<4;i++)box(560,555+i*80,Math.max(1,(366-59*(i%2))*ease(t,i*.23,.44)),36,lilac,8)});
        const h=ease(t,4.6,.56);
        fade(1-h,()=>speak('chief',t,['Shall I set up a','marketing team?'],{x:1062,w:768,y:158,h:708,sz:74,slow:.73}));
        fade(h,()=>{cap('Marketing team',1444,232,blue,'center',32);cast([5,6],1444,476,t-4.55,123,310);
          pill(1444,841,650,t<5.43?'Hire Elena and Maya?':'Elena and Maya hired',t<5.43?paper:mint,ink,106,43);touch(1711,837,t,5.42,blue)});
        break}
      case 'photos':{
        shot('p2',f,1.06,1.16,.9,.26);shade([0,555],[1030,530],.82);
        speak('cmo',t,['A few photos?','Which platforms?'],{w:817,sz:74,y:140,slow:2.43});
        const k=ease(t,4.68,.42);fade(k,()=>{
          bg(ink);cap('Mira   /   Shared with marketing',960,125,mint,'center',28);
          ['s5','p0'].forEach((a,i)=>rise(t,4.77+.28*i,()=>{
            frame(a,166+i*812,227,769,465,18);
            check(874+i*812,289,1.2,mint,blue);
          }));
          rise(t,5.25,()=>pill(651,866,535,'Instagram',paper,ink,118,50));
          rise(t,5.99,()=>pill(1269,866,535,'Facebook',paper,ink,118,50))
        });break}
      case 'options':{
        bg(mint);
        fade(1-ease(t,1.23,.45),()=>{
          cast([5,6],960,425,t,158,415);dots(925,743,t,blue);
          cap('Drafting your posts',960,845,blue,'center');
        });
        rise(t,1.45,()=>{person('cmo',221,137,53);type('Which one feels like you?',1775,142,61,ink,'ital','right')});
        for(let i=0;i<3;i++)post(377+583*i,615,i,t);
        touch(1053,651,t,4.94,blue);
        break}
      case 'edit':{
        bg(ink);disc(385,1111,660+23*f,'#43314c');
        place(135,113,()=>{
          paperCard(0,0,724,845,18);
          kiln(57,80);frame('s5',33,151,658,439,4,1.02,.56);
          const p=ease(t,3.05,.42);
          fade(1-p,()=>{mid('Throw your first',362,681,64,ink,'serif');mid('vessel.',362,757,76,ink,'ital')});
          fade(p,()=>{mid('Make your',362,681,75,ink,'serif');mid('first mug.',362,757,81,blue,'ital')})
        });
        cap('Mira’s edit',970,207,rose);
        type('Throw your first vessel.',966,342,73,paper,'serif');
        const k=ease(t,1.94,.67);if(k)line(959,350,959+756*k,331,rose,11);
        rise(t,3.04,()=>type('Make your first mug.',962,536,82,mint,'ital'));
        rise(t,5.22,()=>{portrait('cmo',1027,735,57);type('How’s that?',1137,729,54,paper,'serif')});
        rise(t,6.38,()=>pill(1413,900,690,'Perfect!   ·   Approved by Mira',mint,ink,91,38));break}
      case 'license':{
        shot('s4',f,1.12,1.25,.99,.53);
        shade([1920,440],[922,564],.67);
        speak('chief',t,['Help filing for a','business license?'],{x:979,w:835,h:633,y:109,sz:77,until:3.17});
        active(1393,871,'Yes, please',t,3.22,3.92,'Hire a specialist');break}
      case 'company':{
        bg(lilac);disc(408,1142,774+45*f,rose);
        place(455,421,()=>{
          portrait('formation',0,0,204);
          mid('Theo',0,308,93,ink,'serif');cap('Business formation',0,407,blue,'center');
          pill(0,522,498,'Hired by Evelyn',ink,paper,77,36)
        },pop(t,0,.49));
        rise(t,.55,()=>{
          paperCard(903,144,877,800,28);cap('Business setup',981,251,blue);
          type('Company name?',977,424,82,ink,'serif');
          line(981,533,1686,533,'#d4cdd9',3);
          rise(t,2.43,()=>type('Which state?',976,676,92,blue,'ital'));
          signal(979,841,t,1-ease(t,4.49,.32));
        });break}
      case 'llc':{
        shot('g0',f,1.14,1.06,.83,.35);
        place(920,112,()=>{
          paperCard(0,0,880,846,35);
          person('formation',120,119,63);
          ['Blue Kiln Pottery','LLC','Wyoming'].forEach((s,i)=>{
            rise(t,[.06,2.02,3.02][i],()=>{
              cap(['Company name','Business type','State'][i],65,281+i*164,blue,'left',21);
              type(s,65,351+i*164,59,ink,'serif');
              check(777,335+164*i,.79,blue)
            });
          });
          rise(t,4.12,()=>pill(439,794,749,'On it!',mint,ink,90,42))
        });break}
      case 'network':case 'complete':graph(key==='network'?t:t+shots.find(s=>s.key==='network').end-shots.find(s=>s.key==='network').start);break;
      case 'incoming':{
        if(t<1.36){shot('s1',f,1.02,1.21,.42,.79)}
        else shot('f1',f,1,1.065,.76,.25);
        shade([0,540],[1105,527],.7);
        msg(121,298,['Hey! I heard you’re giving','pottery lessons, where','can I sign up?'],t,.41,'Jules   ·   Friend',false,782);
        break}
      case 'link':{
        const j=t>2.52;
        if(!j)shot('f1',f,1.065,1.135,.76,.25);
        else{art('p4',865,0,1055,H,1.015+.065*f,.53);box(0,0,866,H,ink);light(t)}
        msg(90,101,['Right here! I’d love','to have you.'],t,.03,'Mira',true,722);
        rise(t,.88,()=>{
          paperCard(90,393,722,204,32);
          frame('s5',110,413,166,164,16,1,.59);
          type('Blue Kiln Pottery',313,456,45);type('Book a class',313,526,41,blue);arrow(746,525,blue);
          touch(728,501,t,5.3,blue)
        });
        msg(90,654,['Mira, your website','is gorgeous!'],t,2.62,'Jules',false,722);
        break}
      case 'booking':{
        bg(rose);
        if(t<3.98){
          site(t+2,110,230);
          place(1105,140+42*(1-ease(t,0,.5)),()=>{
            paperCard(0,0,704,801,36);
            cap('Blue Kiln Pottery',65,96);
            type('Saturday, May 8',60,218,66,ink,'serif');
            const k=t>=1.06;
            [0,1].forEach(i=>{box(64+i*302,310,273,109,i&&k?blue:lilac,13);mid(i?'2 PM':'10 AM',201+i*302,360,42,i&&k?paper:ink)});
            touch(600,369,t,.99);
            type('1 seat with clay',66,502,41);type('$65',632,502,49,blue,'bold','right');
            line(65,579,639,579,'#dccfd1',2);
            rise(t,1.73,()=>{box(66,641,571,98,blue,18);mid(t<3.48?'Pay $65':'Processing…',350,685,45,paper);touch(518,689,t,3.32)});
          });stamp('Simulated checkout')
        }else{
          bg(mint);art('p4',0,0,898,H,1.04,.53,.42);
          rise(t,3.96,()=>{
            check(1400,259,2.16);
            mid('You’re in!',1400,469,112,ink,'serif');
            mid('Saturday   /   2 PM',1400,610,56);
            mid('1 seat   ·   $65 paid',1400,718,49,ink,'normal');
            mid('Look for the blue door.',1400,878,53,blue,'ital')
          });
        }break}
      case 'class':{
        if(t<2.25)shot('p5',t/2.25,1.02,1.1,.79,.32);
        else if(t<4.21)shot('g1',(t-2.25)/1.96,1,1.12,.51,.12);
        else shot('g2',(t-4.21)/3.29,1.11,1,.51,.54);
        const times=[.46,2.34,3.07,4.28,4.77,5.26,5.75,6.24],n=times.filter(a=>a<t).length;
        shade([960,1080],[960,679],.83);
        rise(t,.02,()=>{
          cap('Saturday    /    2 PM',108,775,paper);
          type('Class sales',103,903,78,paper,'serif');
          for(let i=0;i<8;i++){
            const k=pop(t,times[i],.37);
            disc(558+i*98,911,36,'#ffffff50');
            if(k>0)check(558+i*98,911,k*1.25,mint,ink);
          }
          type('$'+65*n,1799,891,110,paper,'bold','right');
          type(n+' of 8 checked in',1797,996,38,paper,'normal','right');
          if(n){
            let delta=t-times[n-1];fade(1-ease(delta,.38,.56),()=>type('+$65',1797,769-54*delta,53,mint,'bold','right'))
          }
        });break}
      case 'lesson':{
        if(t<2.24)shot('f2',t/2.24,1.015,1.076,.51,.26);
        else shot('p6',(t-2.24)/2.76,1,1.17,.57,1);
        break}
      case 'season':{
        shot('g3',f,1,1.078,.74,.37);shade([0,421],[1140,562],.66);
        rise(t,.03,()=>cap('Months later',116,107,rose,'left',32));
        speak('chief',t,['It’s tax season.','Shall I bring in','a tax preparer?'],{x:108,y:207,w:824,h:678,sz:69,start:.43,slow:.95,until:5.05});
        rise(t,5.25,()=>pill(704,946,364,'Sure!',mint,ink,109,53));break}
      case 'access':{
        bg(lilac);disc(297,1156,685+63*f,rose);
        place(438,377,()=>{
          portrait('tax',0,0,181);mid('Elena Morales',0,291,76,ink,'serif');
          cap('Tax preparer',0,384,blue,'center',28);
          pill(0,503,490,'Hired by Evelyn',ink,paper,87,37)
        },pop(t,0,.47));
        place(894,129,()=>{
          paperCard(0,0,893,826,37);cap('Mira’s permission',77,96,blue);
          type('Bank accounts',72,214,83,ink,'serif');
          ['Business checking','Business savings'].forEach((s,i)=>rise(t,1.39+i*.46,()=>{
            const y=343+109*i;
            box(72,y-45,744,92,'#e8e6f5',14);
            check(131,y,.81,blue);type(s,190,y,42)
          }));
          rise(t,2.79,()=>{mid('Read-only access to transactions',448,584,39,ink,'normal')});
          rise(t,4.15,()=>{const yes=t>=5.26;pill(447,710,738,yes?'2 accounts connected':'Allow and connect',yes?mint:blue,yes?ink:paper,108,41);touch(751,710,t,5.23,blue)});
        });
        stamp('Illustrative workflow');break}
      case 'draft':{
        shot('s6',f,1.03,1.13);fade(.7,()=>bg(ink));
        rise(t,0,()=>{person('tax',209,266,77,true);section(137,516,'Blue Kiln Pottery','Preparing your return');
          box(137,710,639,12,'#857b8b',8);box(137,710,639*ease(t,.2,4.06),12,mint,8);
          rise(t,4.68,()=>type('Draft ready',136,857,73,mint,'ital'));
        });
        place(920,118,()=>{
          place(431,426,()=>box(-423,-424,864,849,lilac,14),1,-.038);
          paperCard(0,0,861,847,16);
          cap('For Mira’s review',70,102,blue);
          type('Draft tax return',68,220,80,ink,'serif');
          line(71,298,788,298,'#d5cddb');
          ['Class payments','Studio expenses','Supporting records'].forEach((s,i)=>{
            rise(t,.62+i*1.03,()=>{check(105,398+i*105,pop(t,.62+i*1.03,.36));type(s,175,394+i*105,44)})
          });
          rise(t,4.26,()=>pill(429,736,720,'Ready for review',mint,ink,98,42))
        });
        break}
      case 'approve':{
        shot('g3',f,1.115,1.18,.81,.36);
        rise(t,0,()=>{
          paperCard(109,268,777,546,37);
          cap('Mira   /   Blue Kiln Pottery',166,365,blue,'left',24);
          type('Draft return',161,481,86,ink,'serif');
          const yes=t>1.75;
          pill(493,652,659,yes?'Draft approved':'Approve draft',yes?mint:blue,yes?ink:paper,119,51);
          touch(688,648,t,1.7,ink);
          mid('Filing is a separate step.',492,757,31,ink,'normal')
        });break}
      case 'love':{
        if(t<2.69)shot('p8',t/2.69,1,1.095,.18,.18);
        else if(t<4.63)shot('g2',(t-2.69)/1.94,1,1.1,.48,.24);
        else if(t<6.82)shot('f2',(t-4.63)/2.19,1.17,1,.57,.89);
        else story('A17',t-2,6);
        break}
    }
  }
}
