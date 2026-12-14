// Seconds are local to each bumper. The final frame uses the original unmoved paths.
function brandRenderer(canvas, svg) {
  const ctx = canvas.getContext('2d', { alpha: false });
  const raw = new DOMParser().parseFromString(svg, 'image/svg+xml');
  const layers = [...raw.querySelectorAll('path')].map(node => {
    const path = new Path2D();
    const [x,y] = node.getAttribute('transform').match(/[-.0-9]+/g).map(Number);
    path.addPath(new Path2D(node.getAttribute('d')),new DOMMatrix().translate(x,y));
    return {path,fill:node.getAttribute('fill')};
  });
  if (layers.map(x=>x.fill).join() !== '#162747,#FFBB33,#FE5768,#84DDBA,#FFBB34,#FF5767,#83DDB9,#797D8F')
    throw Error('Review the layer order of the source logo');
  const [navy,gold,,,,coral] = layers.map(o=>o.fill);
  const paper='#FFFAF3';
  const clamp = t=>Math.max(0,Math.min(1,t));
  const progress = (t,a,b)=>clamp((t-a)/(b-a));
  const ease = (t,a,b)=>{const p=progress(t,a,b);return p*p*p*(p*(6*p-15)+10)};
  const pop = (t,a,b)=>{const p=progress(t,a,b)-1;return 1+2.35*p**3+1.35*p**2};
  const pulse = (t,start,peak,stop)=>ease(t,start,peak)*(1-ease(t,peak,stop));
  const lerp = (a,b,k)=>a+(b-a)*k;
  const {PI} = Math;
  function place(x,y,angle,sx,sy,draw) {
    ctx.save(); ctx.translate(x,y); ctx.rotate(angle); ctx.scale(sx,sy);
    draw();ctx.restore();
  }
  function piece(i,x,y,dx=0,dy=0,angle=0,sx=1,sy=sx) {
    if(sx<=0 || sy<=0)return;
    place(x+dx,y+dy,angle,sx,sy,()=>{
      ctx.translate(-x,-y);ctx.fillStyle=layers[i].fill;ctx.fill(layers[i].path);
    });
  }
  function line(col,width,draw) {
    ctx.strokeStyle=col;ctx.lineWidth=width;ctx.lineCap='round';ctx.beginPath();draw();ctx.stroke();
  }
  function glint(x,y,size,color,angle) {
    if(size<.01)return;
    place(x,y,angle,size,size,()=>{
      ctx.fillStyle=color;ctx.beginPath();ctx.moveTo(0,-1.15);
      for(let i=0;i<4;i++){
        ctx.quadraticCurveTo(.09,-.09,1.15,0); ctx.rotate(PI/2);
      }
      ctx.fill();
    });
  }
  function ring(reveal) {
    if (reveal<=0) return;
    ctx.save();
    if(reveal<1) {
      // Round brush clipped to the actual outer and inner edges of the C.
      const mid=-.80, end=mid-4.73*reveal;
      const mask=new Path2D();
      mask.arc(280,256,305,mid+.25,end,true);
      mask.lineTo(280,256);mask.closePath();
      mask.moveTo(280+218*Math.cos(end)+43,256+218*Math.sin(end));
      mask.arc(280+218*Math.cos(end),256+218*Math.sin(end),43,0,2*PI,true);
      ctx.clip(mask);
      ctx.globalAlpha*=Math.min(1,reveal*15);
    }
    piece(0,0,0);piece(7,0,0);ctx.restore();
  }
  function drawMark(t,wink,time,intro) {
    // The close starts with the C so the student's mug handle can cut straight to it.
    ring(intro?ease(t,.44,1.09):ease(time,-.23,.55));
    const leanL=pulse(t,.17,.29,.47), leanR=pulse(t,.35,.47,.66);
    const dip=pulse(t,.09,.215,.33), nod=pulse(t,.57,.67,.86);
    const director=pop(t,.025,.29);
    const arms=pop(t,.075,.31);
    // A small upbeat, a cue to the left, then the right. The arms double as the smile.
    piece(1,286,338,0,12*(1-arms)+8*dip-6*(leanL+leanR)-3*wink,
          .253*(leanL-leanR)-.035*wink,arms*(1+.025*wink),arms*(1+.07*wink));
    piece(4,286,256,10*(leanR-leanL),-32*(1-director)+10*dip-4*(leanL+leanR)+5*nod-2*wink,
          0,director,director*(1-.09*dip));
    for (const side of [-1,1]) {
      const right=side>0, x=right?396:188, at=right?.445:.26;
      const head=pop(t,at,at+.25), shoulder=pop(t,at+.028,at+.26);
      const greeting=pulse(t,at+.12,at+.235,at+.405);
      piece(right?2:3,x,288,side*42*(1-shoulder),22*(1-shoulder)-5*greeting+4*wink,
        side*(.14*(1-shoulder)+.035*greeting),shoulder,shoulder*(1-.1*wink));
      if(!right || wink<1) {
        piece(right?5:6,x,207,side*62*(1-head),-12*(1-head)-7*greeting+2*wink,0,
          head,head*(right?1-wink:1+.028*wink));
      }
      if(right && wink>.01) {
        ctx.save();ctx.globalAlpha=wink;
        line(coral,16,()=>{ctx.moveTo(368,214);ctx.quadraticCurveTo(396,214-34*wink,424,214)});
        ctx.restore();
      }
    }
    const spark=pulse(time,3.61,3.79,4.075);
    const travel=progress(time,3.60,4.10);
    glint(462+46*travel,181-47*travel,25*spark,gold,travel*.65);
    glint(495+40*travel,223-34*travel,11*pulse(time,3.70,3.88,4.16),coral,-.12);
  }
  function type(text,x,y,size,font,tracking=0,color=navy,alpha=1) {
    ctx.save();ctx.globalAlpha=alpha;ctx.font=font.replace('@',size+'px');
    ctx.textAlign='center';ctx.textBaseline='alphabetic';ctx.letterSpacing=tracking+'px';
    ctx.fillStyle=color;ctx.fillText(text,x,y);ctx.restore();
  }
  const bold='800 @ "Segoe UI", Arial, sans-serif';
  // The navy arc carries the initial. Use the actual S cap height to align the artwork.
  const word='-Sweet';
  function render(clip,t) {
    const vertical=canvas.height>canvas.width, w=vertical?1080:1920,h=vertical?1920:1080;
    const intro=clip==='intro', dock=intro?ease(t,.915,1.48):ease(t,.57,1.15);
    ctx.setTransform(canvas.width/w,0,0,canvas.height/h,0,0);
    ctx.fillStyle=paper;ctx.fillRect(0,0,w,h);
    const fontSize=vertical?219:intro?305:336;
    const tracking=-fontSize*.031;
    ctx.font=bold.replace('@',fontSize+'px');
    ctx.letterSpacing=tracking+'px';
    const cap=ctx.measureText('S');
    const capHeight=cap.actualBoundingBoxAscent+cap.actualBoundingBoxDescent;
    const text=ctx.measureText(word), wordWidth=text.actualBoundingBoxRight+text.actualBoundingBoxLeft;
    const markSize=lerp(vertical?620:520,capHeight*1.21,dock);
    const gap=fontSize*.042, x=lerp(w/2,(w-wordWidth-gap)/2,dock);
    const y=intro?h/2:lerp(vertical?722:375,vertical?720:370,dock);
    const wink=intro?0:ease(t,3.515,3.67)*(1-ease(t,3.825,4.005));
    const tilt=intro?0:pulse(t,3.32,3.655,4.16);
    const slide=intro?ease(t,1.025,1.52):ease(t,.65,1.17);
    const left=x+.43*markSize+gap;
    ctx.save();
    ctx.textBaseline='alphabetic';ctx.textAlign='left';ctx.fillStyle=navy;
    ctx.beginPath();ctx.rect(left-2,0,(wordWidth+6)*slide,h);ctx.clip();
    ctx.globalAlpha=Math.min(1,slide*2.25);
    ctx.fillText(word,left+text.actualBoundingBoxLeft,y+(cap.actualBoundingBoxAscent-cap.actualBoundingBoxDescent)/2);
    ctx.restore();
    if(!intro) {
      const quote=ease(t,.79,1.25),link=ease(t,1,1.49);
      type('From “I” to “we.”',w/2,(vertical?1025:675)+28*(1-quote),vertical?96:113,'italic @ Georgia, serif',-3,navy,quote);
      const ink=ease(t,1.07,1.55);
      if(ink>0) {
        const left=w/2+(vertical?121:143),top=vertical?1059:709;
        ctx.save();ctx.beginPath();ctx.rect(left-10,top-18,230*ink,44);ctx.clip();
        line(gold,10,()=>{ctx.moveTo(left,top);ctx.quadraticCurveTo(left+85,top-13,left+(vertical?174:198),top-2)});
        ctx.restore();
      }
      type('SELF-HOSTED DEVELOPER PREVIEW',w/2,vertical?1366:875,vertical?31:28,'700 @ "Segoe UI", Arial',3.6,'#615470',link);
      type('github.com/CrosswiredStudios/C-Sweet',w/2,vertical?1440:949,vertical?39:42,'600 @ "Segoe UI", Arial',-.25,navy,link);
    }
    const z=markSize/512*(1+.025*tilt);
    place(x,y-6*tilt,-.065*tilt,z,z,()=>{
      ctx.translate(-246,-256);
      drawMark(intro?t:Math.max(0,(t-.12)*1.38),wink,intro?0:t,intro);
    });
  }
  return render;
}
