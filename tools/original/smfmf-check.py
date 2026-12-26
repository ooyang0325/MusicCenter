"""Validates SMFMF files with the original DLL: smfmf-check.py file.smfmf... ; add --golden to compare each <name>.smfmf with golden/<name>.smfmf."""
import sys, os, subprocess, tempfile, struct
H = os.path.dirname(os.path.abspath(__file__)); EXE = os.path.join(H, 'oracle.exe')
def blocks(b):
    r, i = [], 0  # tag, 'STAE' 'MMLW', version be32, length be32, payload
    while i + 20 <= len(b): n = struct.unpack_from('>I', b, i + 16)[0]; r.append((b[i:i+4].decode('latin1'), b[i+4:i+16], b[i+20:i+20+n])); i += 20 + n
    return r, i == len(b)
ok = True
for f in [x for x in sys.argv[1:] if not x.startswith('--')]:
    b = open(f, 'rb').read(); upd = subprocess.run([EXE, 'check', f], capture_output=True, text=True).stdout.strip(); m = os.path.join(tempfile.gettempdir(), 'smfmf_%d.tmp' % os.getpid())
    if os.path.exists(m): os.remove(m)
    mr = subprocess.run([EXE, 'merge', f, f, m], capture_output=True, text=True).stdout.split(' size')[0].strip(); same = os.path.exists(m) and open(m, 'rb').read() == b
    if os.path.exists(m): os.remove(m)
    bl, whole = blocks(b); good = 'S_FALSE' in upd and same and whole; print(upd, '|', mr, '| self-merge identical', same, '| blocks', ' '.join('%s:%d' % (t, len(p)) for t, _, p in bl), '' if whole else 'BAD LENGTHS')
    if '--golden' in sys.argv:
        g = open(os.path.join(H, 'golden', os.path.basename(f)), 'rb').read(); good &= g == b; print('   golden', 'IDENTICAL' if g == b else 'DIFFERS')
        if g != b:
            G = {t: (h, p) for t, h, p in blocks(g)[0]}; C = {t: (h, p) for t, h, p in bl}
            for t in {**G, **C}:
                if G.get(t) != C.get(t): x, y = G.get(t, (b'', b''))[1], C.get(t, (b'', b''))[1]; d = [k for k in range(min(len(x), len(y))) if x[k] != y[k]]; print('   ', t, 'golden', len(x), 'candidate', len(y), 'different bytes', len(d), 'first at', d[:8])
    ok &= good
sys.exit(0 if ok else 1)
