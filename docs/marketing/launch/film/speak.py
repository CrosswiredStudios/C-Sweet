"""Render the local synthetic voice tracks, using the same lines as the storyboard."""
from pathlib import Path
import wave, json, hashlib, sys
import numpy as np
import onnxruntime as ort
work=Path(__file__).resolve().parents[4]/'.artifacts/mira-cut'
model=work/'voice-model'
if '--v2' in sys.argv: work=work.with_name('mira-cut-v2')
voices=work/'speech'
voices.mkdir(exist_ok=True)
vocab=json.loads((model/'tokenizer.json').read_text())['model']['vocab']
data=json.loads((work/'dialogue.json').read_text(encoding='utf8'))
o=ort.SessionOptions()
o.intra_op_num_threads=5
o.inter_op_num_threads=1
ort.set_default_logger_severity(3)
sess=ort.InferenceSession(str(model/'onnx/model.onnx'),o,providers=['CPUExecutionProvider'])
rate=24000
def speak(line):
    phone=line['phones']
    tokens=[vocab[c] for c in phone if c in vocab]
    if set(phone)-vocab.keys(): print('Unmapped',line['id'],ascii(set(phone)-vocab.keys()))
    def profile(s):
        file=model/'voices'/(s+'.bin')
        if not file.exists(): file=work/'voice-model/voices'/(s+'.bin')
        return np.fromfile(file,np.float32).reshape(-1,256)[len(tokens)]
    row=np.mean([profile(s) for s in line['voice'].split('+')],axis=0)
    feed={'input_ids':np.array([[0]+tokens+[0]],np.int64),'style':row[None]}
    duration=line['stop']-line['start']
    speed=line['speed']
    for attempt in range(3):
        feed['speed']=np.array([speed],np.float32)
        y=sess.run(None,feed)[0].flatten()
        active=np.flatnonzero(np.abs(y)>.008)
        y=y[max(0,active[0]-1050):active[-1]+2200]
        if len(y)/rate<=duration:break
        speed*=len(y)/rate/duration*1.012
    y[:200]*=np.linspace(0,1,200)
    y[-450:]*=np.linspace(1,0,450)
    print(line['id'],line['speaker'],round(len(y)/rate,3),'speed',round(speed,2),'max',round(duration,2),flush=True)
    with wave.open(str(voices/(line['id']+'.wav')),'wb') as f:
        f.setparams((1,2,rate,0,'NONE','NONE'))
        f.writeframes((y*29000/max(np.max(np.abs(y)),.25)).astype('<i2').tobytes())
for line in data['lines']:
    cache=voices/(line['id']+'.sha')
    key=hashlib.sha256(json.dumps(line).encode()).hexdigest()
    if not cache.exists() or cache.read_text()!=key or not (voices/(line['id']+'.wav')).exists():
        speak(line)
        cache.write_text(key)
