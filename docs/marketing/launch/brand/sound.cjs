// A miniature score for the mark. Original synthesis, no samples or network inputs.
const {writeFileSync}=require('node:fs');
const rate=48000, tau=Math.PI*2;
module.exports=function(clip,seconds,file){
  const samples=seconds*rate, stereo=new Float64Array(2*samples);
  let seed=1723;
  function noise(){seed=(Math.imul(seed,1664525)+1013904223)>>>0;return seed/2147483648-1}
  function voice(at,duration,amplitude,pan,wave){
    const pos=Math.round(at*rate);
    const end=Math.min(samples-pos,Math.round(rate*duration));
    for(let i=0;i<end;i++){
      const t=i/rate;
      const s=amplitude*wave(t)*Math.min(1,(end-i)/1550);
      stereo[2*(i+pos)]+=s*Math.sqrt(.5-.5*pan);
      stereo[2*(i+pos)+1]+=s*Math.sqrt(.5+.5*pan);
    }
  }
  // A rounded initial impact followed by four inharmonic ceramic resonances.
  function mug(at,midi,gain,pan=0){
    const f=440*2**((midi-69)/12);
    voice(at,.86,gain,pan,t=>{
      const a=tau*f*t;
      return (1-Math.exp(-1700*t))*(Math.sin(a)*Math.exp(-7*t)+
        .31*Math.sin(2.706*a)*Math.exp(-16*t)+.12*Math.sin(4.29*a)*Math.exp(-20*t)+
        .13*Math.sin(.501*a)*Math.exp(-26*t)+.13*noise()*Math.exp(-395*t));
    });
  }
  function chord(at,gain,decay){
    [38,50,57,62,66,71].forEach((note,i)=>{
      const freq=440*2**((note-69)/12);
      voice(at+i*.021,2,gain*[.70,1,.64,.51,.44,.24][i],(i%2-.5)*.35,t=>
        (1-Math.exp(-46*t))*Math.exp(-t*decay)*
        (.62*Math.sin(tau*freq*t)+.38*Math.sin(tau*freq*1.003*t)+.12*Math.sin(tau*freq*2*t)));
    });
  }
  function brush(at,span){
    let low=0,high=0;
    voice(at,span,.049,0,t=>{
      low+=.18*(noise()-low); high+=.046*(low-high);
      return (low-high)*Math.sin(Math.PI*t/span)**2;
    });
  }
  if(clip==='intro'){
    mug(.087,74,.32);mug(.305,78,.24,-.33);mug(.495,81,.26,.33);
    brush(.48,.59);chord(.94,.28,3.65);mug(1.035,86,.17);
  }else{
    brush(.005,.49);mug(.19,74,.23);mug(.34,78,.16,-.3);mug(.48,81,.18,.3);
    chord(.68,.24,1.95);mug(.95,83,.11);
    chord(3.48,.125,2.85);mug(3.638,81,.21,.16);mug(3.816,86,.185,.28);
  }
  const buf=Buffer.alloc(4*samples);
  for(let i=0;i<stereo.length;i++){
    const gain=Math.min(1,(stereo.length-i)/(rate*.18));
    buf.writeInt16LE(Math.round(29800*Math.tanh(stereo[i]*1.25)*gain),2*i);
  }
  writeFileSync(file,buf);
};
