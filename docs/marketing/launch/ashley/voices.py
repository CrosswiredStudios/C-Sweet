"""Local synthetic dialogue for the opening. Run from the repository root with Python 3.13."""
from pathlib import Path
import json, subprocess, wave
import numpy as np
import onnxruntime as ort
work=Path('.artifacts/ashley-opening')
work.mkdir(parents=True,exist_ok=True)
lines=[
('H',.95,'What do you do for a living?'),
('A',.94,"I answer phones at a dentist's office."),
('H',.94,'And you like working at your job?'),
('A',.76,'Uhhh...'),
('A',.90,"It's a job. It helps pay the bills."),
('A',1.14,'Ha ha ha!'),
('H',1.15,'Ha ha.'),
('H',.98,'So what do you like doing? Like, if you could be doing whatever you want.'),
('A',.87,'Anything?!'),
('A',.90,'Honestly, probably interior design.'),
('H',.91,'Interior design?'),
('A',.95,'Okay, look. Let me show you something.'),
('A',.96,"Okay, this was my sister's living room. She was ready to get rid of that couch."),
('A',.90,'And this is what I did with it.'),
('H',.91,"Oh, wow. Wait, that's the same couch?"),
('A',.95,'Same couch. We just moved it over to that wall.'),
('H',.94,"That's beautiful, Ashley."),
('A',1.0,'Thank you!'),
('H',.91,'How much did you charge her?'),
('A',.92,'Oh, I did it for free.'),
('A',1.22,'Ha!'),
]
model=Path('.artifacts/mira-cut/voice-model')
alt=Path('.artifacts/mira-cut-v2/voice-model')
vocab=json.loads((model/'tokenizer.json').read_text())['model']['vocab']
js="""const phones=require('./docs/marketing/launch/film/dialogue.cjs');Promise.all(JSON.parse(process.argv[1]).map(l=>phones(l))).then(v=>console.log(JSON.stringify(v)))"""
phones=json.loads(subprocess.check_output(['node','-e',js,json.dumps([l[2] for l in lines])]).decode('utf8'))
opts=ort.SessionOptions()
opts.log_severity_level=3
opts.intra_op_num_threads=6
opts.inter_op_num_threads=1
sess=ort.InferenceSession(str(model/'onnx/model.onnx'),opts,providers=['CPUExecutionProvider'])
for i,((who,speed,text),ipa) in enumerate(zip(lines,phones)):
    ipa={3:'ˈʌm... ɪts ə ʤˈɑb.',8:'ˈɛniθˌɪŋ?',5:'hɑ hɑ hɑ!',6:'hə hɑ!',20:'hɑ!'}.get(i,ipa)
    tokens=[vocab[c] for c in ipa if c in vocab]
    voices=[(model,'af_heart'),(alt,'af_kore')] if who=='A' else [(alt,'am_michael'),(alt,'am_fenrir')]
    style=np.average([np.fromfile(d/'voices'/(v+'.bin'),np.float32).reshape(-1,256)[len(tokens)] for d,v in voices],axis=0,weights=[.68,.32]).astype(np.float32)
    y=sess.run(None,{'input_ids':np.array([[0]+tokens+[0]],np.int64),'style':style[None],'speed':np.array([speed],np.float32)})[0].flatten()
    a=np.flatnonzero(abs(y)>.008)
    y=y[max(0,a[0]-850):a[-1]+1700]
    y[:180]*=np.linspace(0,1,180)
    y[-450:]*=np.linspace(1,0,450)
    with wave.open(str(work/f'{i}.wav'),'wb') as f:
        f.setparams((1,2,24000,0,'NONE','NONE'))
        f.writeframes((y*26000/max(.15,abs(y).max())).astype('<i2').tobytes())
    print(i,who,round(len(y)/24000,2),text,flush=True)
(work/'lines.json').write_text(json.dumps(lines))
