import capstone,sys,struct
d=open(r"../re_tone/bin/MMLib11.dll",'rb').read()
m=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
def r(a,n):
    o=a-0x10000000; return d[o:o+n]
for a in sys.argv[1:]:
    a=int(a,16); print('==',hex(a))
    end=0
    for i in m.disasm(r(a,3000),a):
        print(hex(i.address),i.mnemonic,i.op_str)
        if i.mnemonic[0]=='j':
            try: end=max(end,int(i.op_str,16))
            except: pass
        if i.mnemonic=='ret' and i.address>=end: break
        if i.mnemonic=='int3': break
