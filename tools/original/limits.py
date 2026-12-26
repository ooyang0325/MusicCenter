import subprocess,json,numpy as np,gen,struct,os,sys
os.makedirs('tmp/l',exist_ok=True)
def wav(p,x): 
    d=x.astype('<i2').tobytes(); open(p,'wb').write(b'RIFF'+struct.pack('<I',36+len(d))+b'WAVEfmt '+struct.pack('<IHHIIHH',16,1,2,44100,176400,4,16)+b'data'+struct.pack('<I',len(d))+d)
base=np.frombuffer(gen.render('pop_c_120')[44:],'<i2').reshape(-1,2)
def run(n,*o,x=None):
    x=np.tile(base,(n//len(base)+1,1))[:n] if x is None else x; wav('tmp/l/a.wav',x); subprocess.run(['./oracle.exe','tmp/l/a.wav','tmp/l',*o],capture_output=True); return json.load(open('tmp/l/a.json'))
print('first nonzero frame of base',np.flatnonzero(base.any(1))[0])
lo,hi=32*44100,33*44100
while hi-lo>8:
    m=(lo+hi)//2//4*4; j=run(m); lo,hi=(m,hi) if j['mmer']==2 else (lo,m)
print('min ok length (stereo frames, 44.1k) in (%d,%d] = %.4f s'%(lo,hi,hi/44100))
for s in (300,330,600,1500):
    j=run(s*44100); r=j['results']; print(s,'s: mmer',j['mmer'],'t',j['analysisSeconds'],'size',r['89']['size'],r['89']['sha256'][:12],'readyErr',j['readyErrors'])
j=run(120*44100,'--maxms=30000'); print('120 s with maxms 30000: mmer',j['mmer'],j['results']['89']['size'],j['results']['89']['sha256'][:12])
j=run(120*44100); print('120 s default',j['mmer'],j['results']['89']['size'],j['results']['89']['sha256'][:12])
os.remove('tmp/l/a.wav')
