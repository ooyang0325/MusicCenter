"""Regenerates golden/: renders gen.py signals, runs the original DLL on each. Usage: golden.py [name...]"""
import sys, os, json, hashlib, subprocess, shutil, tempfile, struct
from concurrent.futures import ThreadPoolExecutor
import gen
H = os.path.dirname(os.path.abspath(__file__)); G = os.path.join(H, 'golden'); EXE = os.path.join(H, 'oracle.exe'); os.makedirs(G, exist_ok=True)
sha = lambda b: hashlib.sha256(b).hexdigest()
def run(wav, out, *o): subprocess.run([EXE, wav, out, *o], capture_output=True, timeout=180); n = os.path.basename(wav)[:-4]; return json.load(open(os.path.join(out, n + '.json')))
def blk(j, k='89'): return j.get('results', {}).get(k, {})
def one(n):
    _, r, bits, ch, peak, raw, grp = gen.S[n]; w = gen.render(n); wav = os.path.join(G, n + '.wav'); open(wav, 'wb').write(w)
    unit = bits // ch; frame = ch * bits // 8; step = unit * frame; c = 4096 if (bits, ch) == (16, 2) else 4096 // step * step
    j = run(wav, G, '--chunk=%d' % c, '--debug=13'); T = tempfile.mkdtemp(dir=H, prefix='w_')
    try:
        plain = run(wav, T, '--chunk=%d' % c); again = run(wav, T, '--chunk=%d' % c)
        chunks = {}
        for k in (step * 4, 65536 // step * step, len(w) // step * step + step): chunks[str(k)] = blk(run(wav, T, '--chunk=%d' % k)).get('sha256') == blk(plain).get('sha256')
        loud = run(wav, T, '--chunk=%d' % c, '--loud'); shutil.copy(os.path.join(T, n + '.smfmf'), os.path.join(G, n + '.loud.smfmf'))
        extra = run(wav, T, '--chunk=%d' % c, '--debug=4'); shutil.copy(os.path.join(T, n + '.smfmf'), os.path.join(G, n + '.extra.smfmf'))
    finally: shutil.rmtree(T)
    R = j['results']; strip = lambda x: {k: v for k, v in x['results'].items() if k.isdigit()}
    return dict(name=n, group=grp, channels=ch, rate=r, bits=bits, seconds=round((len(w) - 44) / frame / r, 4), chunk=c, wavSha256=sha(w), mmer=j['mmer'], smfmfSize=blk(j).get('size'), smfmfSha256=blk(j).get('sha256'),
        loudSha256=blk(loud).get('sha256'), loudness=blk(loud, '86').get('value'), loudPeak=blk(loud, '87').get('value'), extraSha256=blk(extra).get('sha256'),
        frames=(blk(j, 'frames').get('size') or 0) // 144, framesSha256=blk(j, 'frames').get('sha256'), deterministic=strip(plain) == strip(again), debugEqualsPlain=strip(plain) == strip(j), chunkInvariant=chunks, analysisSeconds=plain['analysisSeconds'],
        results=[R[str(i)].get('value') for i in range(89)])
names = sys.argv[1:] or list(gen.S)
with ThreadPoolExecutor(4) as ex: rows = list(ex.map(one, names))
p = os.path.join(G, 'index.json'); old = {x['name']: x for x in json.load(open(p))['signals']} if os.path.exists(p) and sys.argv[1:] else {}
old.update({x['name']: x for x in rows})
json.dump(dict(dllSha256=sha(open(os.path.join(H, '..', 're_tone', 'bin', 'MMLib11.dll'), 'rb').read()), callSequence='Run, SetInputPCMFormat, SetParameter(4,VT_BOOL 1), InputPCM(4096 bytes, sync)..., GetResult, GetResultByID',
    files={'.smfmf': 'result 89, exactly as Music Center gets it', '.r90': 'result 90', '.frames': '144 bytes per frame, parameter F8E0001', '.dbg4': '64 int32, parameter F8E0003', '.loud.smfmf': 'parameter 4 = VARIANT_TRUE', '.extra.smfmf': 'parameter F8E0004', '.json': 'every result id'}, signals=list(old.values())), open(p, 'w'), indent=1)
for x in rows: print(x['name'], x['mmer'], x['smfmfSize'], x['frames'], 'det', x['deterministic'], 'dbg=', x['debugEqualsPlain'], 'chunk', all(x['chunkInvariant'].values()), x['analysisSeconds'])
