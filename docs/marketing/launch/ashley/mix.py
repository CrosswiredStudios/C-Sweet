"""Assemble the stereo concept mix and captions. The seconds below follow the storyboard."""
import json, numpy as np
from scipy import signal
from scipy.io import wavfile
from pathlib import Path
w=Path('.artifacts/ashley-opening')
out=Path('output/film')
out.mkdir(exist_ok=True,parents=True)
rate=24000
def sec(t):return round(rate*t)
rng=np.random.default_rng(2711)
mix=np.zeros((sec(55),2))
def filt(a,lo,hi):return signal.sosfilt(signal.butter(2,[lo,hi],fs=rate,btype='band',output='sos'),a)
def norm(a):return a/(1e-8+np.sqrt(np.mean(a**2)))
def put(t,a,gain,pan=0):
    i=sec(t)
    for j in range(2):
        p=i+int(max(0,(1-2*j)*pan)*12)
        n=min(len(a),len(mix)-p)
        if n>0:mix[p:p+n,j]+=gain*(1+pan*(2*j-1))*a[:n]
def noise(length,low,high):
    return norm(filt(rng.normal(size=sec(length)),low,high))
def brush(t,d,g,lo=220,hi=2100):
    z=np.linspace(0,1,sec(d))
    put(t,noise(d,lo,hi)*np.sin(np.pi*z)**1.5*(1-z)*1.65,g,.14)
put(0,noise(55,55,410),.00185)
for side in [-1,1]:put(0,noise(55,450,5800),.00055,.6*side)
for t in [.28,2.65,12.1,16.4,23.95,27.25,28.1,29.7,36.15,44.2,48.1]:
    brush(t,.3,.0023,160,1750)
brush(8.46,.48,.0075,440,2500)
brush(35.42,.33,.009)
# Light, breathy overlap on the laugh beats.
for t,d,g in [(11.42,.75,.019),(11.8,.88,.012),(12.2,.65,.009),(24.51,.5,.015)]:
    brush(t,d,g*.25,290,1850)
lines=json.loads((w/'lines.json').read_text())
starts=[1,2.92,5.83,8,9.21,11.39,11.67,13.05,17.94,19.53,22.82,25.33,30.19,35.58,38.09,40.58,43.76,45.59,47.68,50.51,24.48]
captions=[]
for i,(who,_,text) in enumerate(lines):
    x=wavfile.read(w/f'{i}.wav')[1].astype(float)/32768
    if i==3:x=x[:sec(.52)]
    if i in [5,6,20]:
        x=signal.resample(x,round(len(x)*(.83 if i!=6 else .9)))
        x=filt(x,170,5200)
        x*=np.sin(np.linspace(0,np.pi,len(x)))**.7
    elif i in [16,19]:x=signal.resample(x,round(len(x)*1.05))
    t=starts[i]
    vol={3:.056,5:.024,6:.016,20:.008}.get(i,.093 if who=='H' else .105)
    x=norm(filt(x,85,9600))
    x=np.tanh(x*.39)*2.56
    pan=-.095 if who=='H' else .066
    put(t,x,vol,pan)
    for dt,g in [(.014,.056),(.027,.042),(.045,.025),(.071,.018),(.112,.009)]:
        put(t+dt,x,vol*g,-pan*3)
    if i in [6,20]:continue
    if i==5:captions.append((11.45,12.84,'[Both laugh]'));continue
    if i==3:text='Um…'
    if i==12:text=text.replace('room. She','room.\nShe')
    if i==7:text=text.replace('doing? Like','doing?\nLike')
    captions.append((t,min(t+max(.96,len(x)/rate+.16),55),('Host' if who=='H' else 'Ashley')+' — '+text))
def stamp(t):
    return f'00:00:{t:06.3f}'
vtt='WEBVTT\n\n'+'\n\n'.join(stamp(t)+' --> '+stamp(end)+'\n'+txt for t,end,txt in captions)+'\n'
(out/'Ashley-opening.en.vtt').write_text(vtt,encoding='utf8')
# Sparse, original fingerpicked theme.
def note(t,m,g,pan):
    a=np.arange(sec(2.9))/rate
    f=440*2**((m-69)/12)
    tone=0
    for k,amp in enumerate([1,.42,.175,.095,.06,.06,.033,.021],1):
        tone+=amp*np.sin(2*np.pi*f*k*(1+.000035*k*k)*a)*np.exp(-a*(1.64+.39*k))
    tone*=1-np.exp(-a*370)
    put(t,tone,g,pan)
    put(t+.039,tone,g*.16,-pan)
for i,(base,ch) in enumerate([(0,[45,52,59,61]),(3.05,[42,49,57,61]),(13,[38,45,54,61]),(16.15,[40,47,56,59]),(19.48,[45,52,59,61]),(22.63,[42,49,57,61]),(25.78,[38,45,54,61]),(28.93,[40,47,54,59]),(32.08,[45,52,56,61]),(35.23,[38,45,54,61]),(38.38,[42,49,57,61]),(41.53,[40,47,56,59]),(44.68,[45,52,59,61])]):
    for j,offset in enumerate([0,.39,.82,1.18,1.99,2.39]):
        if (i in [1,12] and j>2) or (i%3==1 and j==4):continue
        note(.08+base+offset,ch[[0,1,3,2,1,2][j]],(.023 if j==0 else .014)*(1.22 if i in [6,9] else .84),.22 if j%2 else -.28)
mix[:sec(.3)]*=np.linspace(0,1,sec(.3))[:,None]
mix[-sec(.8):]*=np.linspace(1,0,sec(.8))[:,None]
wavfile.write(w/'mix.wav',rate,(np.clip(mix,-.97,.97)*32767).astype('<i2'))
