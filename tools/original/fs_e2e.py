# file -> original converter + original analyser, against the port's own file path
import subprocess,struct,glob,os,sys
from concurrent.futures import ThreadPoolExecutor
O,FS=sys.argv[1],'../fsorc.exe'; os.makedirs('e/44/out',exist_ok=True)
def one(f):
    n=os.path.basename(f)[:-4]; w=open(f,'rb').read(); ch,=struct.unpack_from('<H',w,22); r,=struct.unpack_from('<I',w,24); b,=struct.unpack_from('<H',w,34)
    open(f'e/{n}.raw','wb').write(w[44:]); subprocess.run([FS,f'e/{n}.raw',str(r),str(ch),str(b),'4608',f'e/{n}.o'],capture_output=True); d=open(f'e/{n}.o','rb').read()
    if ch==1: import numpy as np; d=np.repeat(np.frombuffer(d,'<i2'),2).tobytes()
    d=d[:len(d)//8*8]
    open(f'e/44/{n}.wav','wb').write(b'RIFF'+struct.pack('<I',36+len(d))+b'WAVEfmt '+struct.pack('<IHHIIHH',16,1,2,44100,176400,4,16)+b'data'+struct.pack('<I',len(d))+d)
    subprocess.run([O,f'e/44/{n}.wav','e/44/out','--chunk=4096'],capture_output=True); p=subprocess.run(['dotnet','h/bin/Release/net10.0/MusicCenter.Tests.dll','file',f,f'e/{n}.port'],capture_output=True,text=True).stdout.strip()
    x=open(f'e/44/out/{n}.smfmf','rb').read(); y=open(f'e/{n}.port','rb').read() if os.path.exists(f'e/{n}.port') else None
    for z in (f'e/{n}.raw',f'e/{n}.o',f'e/44/{n}.wav'): os.remove(z)
    return n,r,ch,b,x==y,len(x),p
with ThreadPoolExecutor(4) as ex: R=list(ex.map(one,glob.glob('e/in/*.wav')))
for q in R: print(*q)
print('same',sum(q[4] for q in R),'of',len(R))
