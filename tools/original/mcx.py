import struct,sys,capstone
d=open("../re/mediacore.node","rb").read()
pe=struct.unpack_from('<I',d,60)[0]
n=struct.unpack_from('<H',d,pe+6)[0];o=pe+24+struct.unpack_from('<H',d,pe+20)[0]
S=[struct.unpack_from('<IIII',d,o+40*i+8) for i in range(n)]
B=0x10000000
def off(a):
    for vs,va,rs,ro in S:
        if va<=a-B<va+rs: return a-B-va+ro
vs,va,rs,ro=S[0]; T=d[ro:ro+rs]; tb=B+va
def callers(t):
    r=[];i=0
    while True:
        i=min([x for x in (T.find(b'\xe8',i),T.find(b'\xe9',i)) if x>=0] or [-1])
        if i<0 or i+5>len(T): return r
        if (tb+i+5+struct.unpack_from('<i',T,i+1)[0])&0xffffffff==t: r.append(tb+i)
        i+=1
def fstart(a):
    j=a-tb
    while not(T[j]==0x55 and T[j+1:j+3]==b'\x8b\xec' and T[j-1] in(0xcc,0xc3,0)): j-=1
    return tb+j
m=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
def dis(a,n):
    k=off(a)
    for i in m.disasm(d[k:k+n],a): 
        x=''
        for t in i.op_str.replace('[','').replace(']','').split(', '):
            try:v=int(t.split()[-1],16)
            except:continue
            if v>=0x109fd000 and off(v):
                b=d[off(v):off(v)+160]
                if b[1:2]==b'\0' and b[0]>31 and b[2]>31:x=' ; L"'+b.split(b'\0\0')[0].replace(b'\0',b'').decode('latin1')+'"'
                elif all(31<c<127 for c in b[:4]): x=' ; "'+b.split(b'\0')[0].decode('latin1')+'"'
        print(hex(i.address),i.mnemonic,i.op_str,x)
if __name__=='__main__':
    if sys.argv[1]=='c':
        for t in sys.argv[2:]:
            for c in callers(int(t,16)): print(t,'<-',hex(c),'in',hex(fstart(c)))
    else: dis(int(sys.argv[2],16),int(sys.argv[3]))
