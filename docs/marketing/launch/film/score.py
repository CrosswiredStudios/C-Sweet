"""Original score, Foley, dialogue mix and captions. All timing uses seconds at 48 kHz."""
from pathlib import Path
import json, wave, math, sys
import longcut
import numpy as np

root = Path(__file__).resolve().parents[4]
long = '--v2' in sys.argv
work = root / ('.artifacts/mira-cut-v2' if long else '.artifacts/mira-cut')
data = json.loads((work/'dialogue.json').read_text(encoding='utf8'))
out = root / 'output/film'
out.mkdir(parents=True, exist_ok=True)
R, D = 48000, int(data.get('duration',92))
N = D * R
music, fx, dialog = [np.zeros((N, 2), dtype='f') for _ in range(3)]
rng = np.random.default_rng(206)
tau = 2 * math.pi
sin, exp = np.sin, np.exp
def at(d): return round(R*d)
def clock(d): return np.arange(at(d))/R
def hz(n): return 440*2**((n-69)/12)
def lay(track, when, mono, gain, pan=0):
    x = np.asarray(mono, dtype='f') * gain
    end = min(950, len(x)//7)
    x[-end:] *= np.linspace(1, 0, end)
    track[at(when):at(when)+len(x)] += x[:,None] * np.sqrt([1-pan,1+pan])

# A softly struck electric piano, a felt bass and an overtone from the pottery.
def note(when, midi, gain, length, pan=0, voice='keys', track=music):
    t = clock(length)
    p = t*tau*hz(midi)
    if voice == 'keys':
        x = (sin(p+.73*exp(-7*t)*sin(2*p))*.7 + .31*sin(p*1.0029) + .08*sin(p*2.003))
        x *= (1-exp(-110*t))*exp(-2.45*t/length)
    elif voice == 'pluck':
        x = (sin(p)+.36*sin(2*p+.3)+.09*sin(3.004*p))*exp(-6*t/length)*(1-exp(-480*t))
    elif voice == 'bass':
        x = (sin(p+.1*sin(p))+.34*sin(2*p)+.125*sin(3*p))*(1-exp(-59*t))*exp(-2.1*t/length)
    elif voice == 'clink':
        x = (sin(p)*exp(-6*t)+.24*sin(2.71*p)*exp(-14*t)+.08*sin(4.31*p)*exp(-22*t))*(1-exp(-950*t))
    elif voice == 'wood':
        x = (sin(p)+.42*sin(p*1.63)+.16*sin(p*3.041))*exp(-29*t)*(1-exp(-1300*t))
    lay(track,when,x,gain,pan)

def brush(when,d,gain,pan,track=fx,width=10):
    t=clock(d)
    u=rng.normal(size=len(t))
    x=np.convolve(u,np.ones(width)/math.sqrt(width),'same')-np.convolve(u,np.ones(6*width)/math.sqrt(width)/6,'same')
    lay(track,when,x*np.sin(np.pi*t/d)**2,gain,pan)
def beat(when,which,amp,pan=0):
    if which=='kick':
        t=clock(.42)
        x=sin(tau*(54*t+2.6*(1-exp(-41*t))))*exp(-12*t)*(1-exp(-490*t))
    if which=='shaker':
        t=clock(.11)
        x=np.diff(rng.normal(size=len(t)+1))*exp(-37*t)*(1-exp(-240*t))
    if which=='rim':
        t=clock(.17)
        x=(sin(tau*365*t)*.59+sin(tau*550*t)*.17+rng.normal(size=len(t))*.27)*exp(-32*t)*(1-exp(-730*t))
    lay(music,when,x,amp,pan)

voicings = {
    'D': (38,[54,57,61,64,69]), 'A':(37,[52,57,59,64,69]),
    'Bm':(35,[50,54,57,61,66]), 'G':(31,[50,54,57,59,62]),
    'Em':(40,[55,59,62,66,71]), 'As':(33,[52,55,59,62,64]),
    'F':(42,[52,57,61,64,69]), 'D6':(38,[54,59,62,64,69])}
progression = ('D A Bm G Em As D G F Bm Em As G A D Bm '
               'G A F Bm Em As D G D6 A Bm G Em As D6 G').split()
lead = [(0,2.5,69),(0,3,74),(1,.5,73),(1,2.5,69),(1,3,64),(2,3,66),
        (3,.5,67),(3,1,71),(3,2.5,69),(4,3,64),(5,3,69),(5,3.5,73),
        (6,.5,74),(6,2.5,78),(7,3,74),(8,.5,73),(8,1,69),(9,2.5,66),
        (10,3,71),(11,3,69),(11,3.5,71),(12,1.5,74),(13,2.5,73),
        (14,.5,69),(14,2,74),(15,3,71),(15,3.5,73),(16,.5,74),(16,1,78),
        (17,3,76),(18,.5,73),(18,1.5,69),(19,3,74),(20,2.5,71),(21,1,69),
        (21,2.5,64),(22,1,69),(23,2,71),(25,2,73),(25,2.5,76),
        (26,1,74),(26,3,69),(27,2,71),(27,3,74),(28,2,71),(29,3,69)]
if long: lead, progression=longcut.long_score((lead,progression))
quarter=.625
for j,chord in enumerate(progression):
    down=2+j*4*quarter
    bass,keys=voicings[chord]
    groove=j in [5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,25,26,27,28,29]
    if long:
        groove=longcut.groove_bar(j)
        if j in (53,54,55,67): continue
    elif j==31: continue
    for b,l,g in ([(0,1.36,.035),(1.53,.68,.019),(2.54,1.14,.022)] if groove else [(0,2.63,.03)]):
        for i,pitch in enumerate(keys):
            note(down+quarter*b+i*.016,pitch,g*(.87**i),l,(i-2)*.23)
    if j!=24:
        note(down,bass,.073,1.3 if groove else 2.36,-.05,'bass')
    if groove:
        note(down+quarter*2,bass+7,.05,.75,-.05,'bass')
        if j%2:note(down+quarter*3.5,bass+12,.044,.44,-.05,'bass')
        for b in [0,2 if j%4 else 2.5]:beat(down+b*quarter,'kick',.079)
        for b in [1,3]:beat(down+b*quarter+.012,'rim',.053,-.19)
        for i in range(8):
            beat(down+i*quarter/2+(i%2)*.022,'shaker',.007 if i%2==0 else .012,.3)
        for i,n in enumerate([2,3,4,1]):
            if i==3 and j%2:continue
            note(down+(i+.52)*quarter,keys[n]+(12 if j%4==0 else 0),.029,.64,.32,'pluck')
    elif j==3 or j==4 or j==23:
        for i in range(4):note(down+.625*i,keys[i]+12,.024,.87,.25,'pluck')
    if long and 36<=j<=42:
        for i in range(4):
            note(down+quarter*i,keys[i]+12,.019,.76,-.24,'pluck')
for j,b,n in lead:
    note(2+quarter*(j*4+b)+.013,n,.034,1.1,-.26,'clink' if j%4==0 else 'pluck')
for i,(delay,g) in enumerate([(.039,.11),(.083,.089),(.163,.061),(.31,.053),(.47,.043)]):
    offset=at(delay)
    music[offset:] += music[:-offset,::-1]*g

# Effects hit the drawn cues. The payment success and door bell share a pitch.
def clink(s,n,g=.047,pan=0): note(s,n,g,1.2,pan,'clink',fx)
def tap(s,n=60,g=.059,pan=0): note(s,n,g,.28,pan,'wood',fx)
if long:
    longcut.cues(fx,clink,tap,brush,lay,clock,tau,sin,np)
else:
    for dt in [2.26,2.49]:
        t=clock(.173)
        lay(fx,dt,(sin(2*tau*86*t)+.42*sin(3*tau*86*t))*np.sin(np.pi*t/t[-1])**1.6,.094,-.28)
    clink(2.499,81,.065);clink(2.661,86,.033)
    t=clock(8.02)
    turn=1-((t-5).clip(0,3)/3)**2
    phase=(tau/R)*np.cumsum(104*turn)
    lay(fx,4.15,(sin(phase)+.4*sin(phase*2))*(1+.24*sin(t*10))*turn*np.sin(np.pi*t/t[-1]),.016,.17)
    brush(5.79,4.7,.006,.12,width=64)
    brush(15.67,.56,.014,.24)
    for i in range(8): tap(26.31+.093*i,[57,62,66,69,62,66,69,74][i],.095,(i-3.5)/7)
    for s in [19,31.05,33.33,34.21,35.09,47.45,61.2,66,68.86,75.29]:tap(s,71,.059,.17)
    brush(32.23,.49,.014,.13,width=6);brush(37.11,.63,.012,-.29,width=4)
    brush(43.28,.7,.018,.1);tap(49.86,48,.1);tap(49.98,48,.073)
    tap(54.1,59,.108);tap(54.197,62,.097);brush(54.09,.106,.04,.2,width=3)
    brush(58.37,.4,.01,-.1,width=5)
    clink(66.05,76,.035);clink(66.17,81,.046)
    clink(76.16,78,.056);clink(76.36,81,.056);clink(76.52,86,.047)
    clink(79.39,81,.06,-.3);clink(79.57,86,.063,-.31);clink(79.86,81,.033,-.3)
    brush(79.29,1.22,.01,-.24,width=49)
    # Soft, nonperiodic room tone under the lesson.
    for i in range(5): brush(80+i*.92,3,.0035,.22*(-1)**i,width=93)
    tap(83.5,57,.024,-.22)
    clink(85.91,74,.092);clink(86.38,81,.082,.16)
for segment,pos,g in [('intro',0,.76),('outro',D-5,.62)]:
    logo=np.fromfile(work/(segment+'.s16'),'<i2').reshape(-1,2).astype('f')/32768
    fx[at(pos):at(pos)+len(logo)]+=g*logo

# Balance at the phrase level. Let the final "We" breathe.
entries = []
duck = np.ones(N, np.float32)
def cue(time):
    ms=round(1000*time)
    return '00:%02d:%02d.%03d'%(ms//60000,ms//1000%60,ms%1000)
for idx,line in enumerate(data['lines']):
    key,words,start=line['id'],line['words'],line['start']
    with wave.open(str(work/'speech'/(key+'.wav')),'rb') as w:
        assert w.getframerate()==24000 and w.getnchannels()==1
        raw=np.frombuffer(w.readframes(w.getnframes()),'<i2').astype(float)/32768
    y=np.interp(np.arange(len(raw)*2)*.5,np.arange(len(raw)),raw)
    if key=='A13':
        brk=at(1.79)
        y=np.concatenate([y[:brk],np.zeros(at(.49)),y[brk:]])
    stop=start+len(y)/R
    assert stop<line['stop']+.005,key
    gain=.137/np.sqrt(np.mean(y**2))
    y=.83*np.tanh(gain*y/.83)
    lay(dialog,start,y,1)
    for delay,g in [(.016,.032),(.026,.026),(.041,.02),(.069,.015),(.109,.009)]:
        lay(dialog,start+delay,y,g,.63*(-1)**int(delay*1000))
    left,right=at(start-.215),at(stop+.425)
    t=np.arange(left,right)/R
    duck[left:right]=np.minimum(duck[left:right],1-.41*np.minimum((t-start+.215)/.212,(stop+.425-t)/.421).clip(0,1))
    end=min(stop+.245,line['stop'])
    if long:
        following=data['lines'][idx+1]['start'] if idx<len(data['lines'])-1 else D
        longcut.caption(entries,line,stop,following)
    elif key=='A01':
        entries.append((2.24,end,'[Phone buzzes]\n'+words))
    elif key=='A13':
        entries.append((start,start+2.16,words[:-4].rstrip()))
        entries.append((start+2.35,stop+.58,'We.'))
    else:
        if len(words)>41:
            choices=[i for i,c in enumerate(words) if c==' ']
            split=min(choices,key=lambda i:abs(i-len(words)/2)-(8 if words[i-1] in '.?!,' else 0))
            words=words[:split]+'\n'+words[split+1:]
        if key in ['A04','A07','A09','A11','A12']:
            words=line['words'].replace(', ' if key=='A04' else '. ', ',\n' if key=='A04' else '.\n',1)
        entries.append((start,end,words))
if long:
    entries.extend([(110.45,111.08,'[Phone buzzes]'),(127.89,129.1,'[Doorbell rings]'),
                    (130.3,134.79,'[A chime for each student]'),(170.79,171.91,'[Two mug taps]')])
else: entries.extend([(79.84,81.24,'[Doorbell rings]'),(85.78,86.92,'[Two mug taps]')])
entries.sort()
assert all(e[1]<=n[0] for e,n in zip(entries,entries[1:]))
vtt='WEBVTT\n\n'+'\n\n'.join(cue(a)+' --> '+cue(b)+'\n'+words for a,b,words in entries)+'\n'
(out/('Mira-v2.en.vtt' if long else 'Mira-v1.en.vtt')).write_text(vtt,encoding='utf8')
def write(name,data):
    print(name,'peak',round(float(np.max(abs(data))),3),'rms',round(float(np.mean(data**2)**.5),3))
    with wave.open(str(work/(name+'.wav')),'wb') as f:
        f.setparams((2,2,R,0,'NONE','NONE'))
        f.writeframes((data.clip(-1,1)*32760).astype('<i2').tobytes())
music*=duck[:,None]
write('score',music)
write('effects',fx)
write('dialogue',dialog)
write('mix',dialog+music+fx)
