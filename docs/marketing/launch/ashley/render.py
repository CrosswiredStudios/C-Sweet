"""Render the 55-second Ashley opening. Run after voices.py and mix.py."""
from pathlib import Path
import subprocess, sys
import cv2 as cv, numpy as np
from PIL import Image,ImageDraw,ImageFont
cv.setNumThreads(4)
root=Path(__file__).resolve().parent
w=Path('.artifacts/ashley-opening')
out=Path('output/film')
W,H,fps=1920,1080,24
def img(name):return cv.imread(str(root/(name+'.png')))
def quad(name,n):
    a=img(name)
    h,b=a.shape[0]//2,a.shape[1]//2
    i,j=divmod(n,2)
    return a[i*h+3:(i+1)*h-3,j*b+3:(j+1)*b-3].copy()
r=[quad('reactions',i) for i in range(4)]
s=[quad('inserts',i) for i in range(4)]
k=img('kitchen')
wide=k[3:415,3:624].copy()
unsure=k[421:833,3:624].copy()
before=img('sister-v2')[:,:766].copy()
after=img('sister')[:,770:].copy()
def ease(z):
    z=max(0,min(1,z))
    return z*z*(3-2*z)
def cam(a,zoom=1,x=.5,y=.5,width=W,height=H):
    h,b=a.shape[:2]
    scale=max(width/b,height/h)*zoom
    return cv.warpAffine(a,np.float32([[scale,0,(width-b*scale)*x],[0,scale,(height-h*scale)*y]]),(width,height),flags=cv.INTER_CUBIC,borderMode=cv.BORDER_REPLICATE)
def font(fname,size):
    return ImageFont.truetype('C:/Windows/Fonts/'+fname+'.ttf',size)
def title():
    a=Image.new('RGBA',(800,238))
    d=ImageDraw.Draw(a)
    d.rounded_rectangle((0,0,602,220),radius=6,fill=(36,24,40,223))
    d.rectangle((0,0,8,220),fill='#ffbc90')
    d.text((41,18),'Ashley',font=font('georgia',85),fill='#fffaf1')
    d.text((45,135),'36    /    RECEPTIONIST',font=font('segoeuib',33),fill='#ffd9b8')
    return np.asarray(a)
def tag(msg):
    a=Image.new('RGBA',(225,64))
    d=ImageDraw.Draw(a)
    d.rounded_rectangle((0,0,211,62),radius=4,fill=(39,27,46,223))
    d.text((105,29),msg,font=font('segoeuib',29),anchor='mm',fill='#fffbef')
    return np.asarray(a)
lower=title()
labels=[tag('BEFORE'),tag('AFTER')]
def overlay(frame,layer,x,y,alpha):
    part=frame[y:y+layer.shape[0],x:x+layer.shape[1]]
    mask=layer[:,:,3:4].astype(np.float32)*(alpha/255)
    part[:]=part*(1-mask)+layer[:,:,2::-1]*mask
# The phone insert uses the screen bounds of the generated handheld prop.
ph=s[2]
scrW,scrH=174,387
thumbs=[cv.resize(a,(scrW,236),interpolation=cv.INTER_AREA) for a in [before,after]]
def phone(t):
    a=ph.copy()
    offset=round((scrW+4)*ease((t-35.32)/.51))
    photo=np.concatenate((thumbs[0],np.zeros((236,4,3),np.uint8),thumbs[1]),axis=1)[:,offset:offset+scrW]
    a[109:345,260:434]=photo
    cv.line(a,(326,406),(366,406),(166,166,166),2,cv.LINE_AA)
    return cam(a,1.025+.009*(t-30),.4,.46)
def reveal(t):
    frame=np.zeros((H,W,3),np.uint8)
    frame[:]=[40,25,37]
    for j,a in enumerate([before,after]):
        left=0 if j==0 else W//2+3
        v=cam(a,1.008+.008*(t-37),.5,.38,W//2-3,H)
        frame[:,left:left+v.shape[1]]=v
        overlay(frame,labels[j],left+56,49,ease((t-37.45)/.42))
    return frame
# Source frame, in/out optical crop, horizontal and vertical focus.
cuts=[
 (0,s[0],1.07,1.01,.55,.7),
 (2.61,r[0],1.015,1.055,.6,.34),
 (6.84,r[1],1.01,1.046,.57,.22),
 (9.04,wide,1.14,1.06,.62,.14),
 (11.32,r[2],1.015,1.07,.47,.28),
 (13.13,s[1],1.018,1.09,.72,.22),
 (17.59,unsure,1.02,1.065,.51,.07),
 (19.47,r[0],1.25,1.19,.7,.12),
 (22.73,s[1],1.125,1.075,.65,.22),
 (24.41,r[2],1.24,1.15,.50,.12),
 (26.05,r[3],1.01,1.09,.57,.36),
 (30,None,1,1,0,0),
 (37.36,None,1,1,0,0),
 (43.55,s[3],1.015,1.057,.54,.20),
 (46.76,r[3],1.14,1.04,.62,.43),
 (49.76,s[3],1.24,1.29,.59,.08),
 (52.47,None,1,1,0,0),
 (55,None,1,1,0,0)]
def frame(t):
    i=max(i for i,c in enumerate(cuts[:-1]) if c[0]<=t)
    start,a,z0,z1,x,y=cuts[i]
    f=(t-start)/(cuts[i+1][0]-start)
    if start==30:res=phone(t)
    elif start==37.36:res=reveal(t)
    elif start==52.47:res=cam(after,1+.035*f,.5,.59-.05*f)
    else:res=cam(a,z0+(z1-z0)*(.58*f+.42*ease(f)),x,y)
    if 2.71<=t<6.76:
        m=ease((t-2.71)/.44)*ease((6.76-t)/.35)
        overlay(res,lower,118,round(744+20*(1-m)),m)
    fade=ease(t/.32)*ease((55-t)/.86)
    if fade<1:res=cv.convertScaleAbs(res,alpha=fade)
    return res
if '--proof' in sys.argv:
    pairs=[1,4,8,10,12,15,18,20,23,25,27,31,35.6,36.7,39,45,48,51,53,54]
    cv.imwrite(str(w/'proof.jpg'),np.vstack([np.hstack([cv.resize(frame(t),(384,216),interpolation=cv.INTER_AREA) for t in pairs[i:i+4]]) for i in range(0,len(pairs),4)]))
    quit()
(w/'chapters.txt').write_text(';FFMETADATA1\ntitle=Saturday at Two | Interview concept\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=30000\ntitle=Kitchen table\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=30000\nEND=55000\ntitle=Her sister’s place\n',encoding='utf8')
cmd=['ffmpeg','-y','-v','error','-f','rawvideo','-pix_fmt','bgr24','-s','1920x1080','-r',str(fps),'-i','pipe:0','-i',str(w/'mix.wav'),'-i',str(out/'Ashley-opening.en.vtt'),'-f','ffmetadata','-i',str(w/'chapters.txt'),'-map','0:v','-map','1:a','-map','2:s','-map_metadata','3','-map_chapters','3','-vf','scale=in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-c:v','libx264','-preset','veryfast','-crf','16','-c:a','aac','-ar','48000','-af','loudnorm=I=-16:TP=-1.5:LRA=10','-b:a','192k','-c:s','mov_text','-metadata:s:s:0','language=eng','-disposition:s:0','0','-movflags','+faststart',str(out/'C-Sweet-Ashley-opening.mp4')]
with subprocess.Popen(cmd,stdin=subprocess.PIPE) as proc:
    for i in range(55*fps):proc.stdin.write(frame(i/fps).tobytes())
    proc.stdin.close()
    if proc.wait():raise SystemExit('Encoding failed')
