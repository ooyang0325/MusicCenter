"""Reproducible synthetic golden signals (no recorded or commercial audio). Usage: gen.py outdir [name...]"""
import sys, os, struct, zlib, numpy as np
R = 44100
def rng(n): return np.random.Generator(np.random.PCG64(zlib.crc32(n.encode())))
def hz(m): return 440.0 * 2 ** ((m - 69) / 12)
def tt(d, r=R): return np.arange(int(round(d * r))) / r
def tone(m, d, r=R, harm=(1, .5, .33, .2, .12, .08), a=.01, rel=.05, dec=0):
    t = tt(d, r); x = sum(h * np.sin(2 * np.pi * hz(m) * (k + 1) * t) for k, h in enumerate(harm) if hz(m) * (k + 1) < r / 2.2)
    e = np.minimum(1, t / a) * np.minimum(1, (d - t) / rel).clip(0)
    return x * e * (np.exp(-dec * t) if dec else 1)
def put(b, s, x, g=1.0, r=R):
    i = int(round(s * r)); n = min(len(x), len(b) - i)
    if n > 0: b[i:i + n] += g * x[:n]
MAJ, MIN = (0, 4, 7), (0, 3, 7)
def chords(prog, dur, bpm, r=R, beats=4, oct_=60, dec=0, bass=True):
    b = np.zeros(int(dur * r)); bar = beats * 60 / bpm; k = 0; c = {}
    while k * bar < dur:
        root, q = prog[k % len(prog)]
        for n in q: 
            key = (oct_ + root + n); c.setdefault(key, tone(key, bar, r, dec=dec)); put(b, k * bar, c[key], .2, r)
        if bass: key = 36 + root % 12; c.setdefault(key, tone(key, bar, r, dec=1)); put(b, k * bar, c[key], .35, r)
        k += 1
    return b
def drums(dur, bpm, r=R, swing=0, name='d', hat=True, beats=4):
    g = rng(name); b = np.zeros(int(dur * r)); q = 60 / bpm; t = tt(.25, r)
    kick = np.sin(2 * np.pi * (50 * t + 60 / 30 * (1 - np.exp(-30 * t)))) * np.exp(-14 * t); sn = (g.standard_normal(len(t)) * .5 + .5 * np.sin(2 * np.pi * 190 * t)) * np.exp(-18 * t)
    h = np.diff(g.standard_normal(int(.05 * r) + 1)) * np.exp(-70 * tt(.05, r)[:int(.05 * r)])
    k = 0
    while k * q < dur:
        if k % beats in (0, 2): put(b, k * q, kick, .9, r)
        if k % beats in ((1, 3) if beats == 4 else (1, 2)): put(b, k * q, sn, .6, r)
        if hat: put(b, k * q, h, .2, r); put(b, (k + .5 + swing) * q, h, .15, r)
        k += 1
    return b
def melody(scale, dur, bpm, root=60, r=R, harm=(1, .5, .33, .2), name='m', div=2):
    g = rng(name); b = np.zeros(int(dur * r)); s = 60 / bpm / div; i = 7; k = 0; c = {}
    while k * s < dur:
        i = int(np.clip(i + g.integers(-2, 3), 0, 14)); m = root + 12 * (i // 7) + scale[i % 7]
        c.setdefault(m, tone(m, s, r, harm, dec=3)); put(b, k * s, c[m], .3, r); k += 1
    return b
MA, MI = (0, 2, 4, 5, 7, 9, 11), (0, 2, 3, 5, 7, 8, 10)
I_V_vi_IV = lambda k: [(k, MAJ), (k + 7, MAJ), (k + 9, MIN), (k + 5, MAJ)]
i_VI_III_VII = lambda k: [(k, MIN), (k + 8, MAJ), (k + 3, MAJ), (k + 10, MAJ)]
def pop(k, bpm, dur, minor=False, name='p', r=R):
    return chords((i_VI_III_VII if minor else I_V_vi_IV)(k), dur, bpm, r) + .8 * drums(dur, bpm, r, name=name) + melody(MI if minor else MA, dur, bpm, 72 + k % 12 - 12 * (k > 6), r, name=name)
def noise(d, n, r=R): return rng(n).standard_normal(int(d * r))
def pink(d, n, r=R):
    N = int(d * r); f = np.fft.rfft(noise(d, n, r)); f[1:] /= np.sqrt(np.arange(1, len(f))); f[0] = 0; x = np.fft.irfft(f, N); return x / x.std()
def impulse(d, at, amp=1.0):
    x = np.zeros(int(d * R)); x[(np.atleast_1d(at) * R).astype(int)] = amp; return x
def sweep(d, a, b): t = tt(d); L = np.log(b / a); return .5 * np.sin(2 * np.pi * a * d / L * (np.exp(t / d * L) - 1))
S = {}
def sig(name, f, r=R, bits=16, ch=2, peak=.7, raw=False, group='music'): S[name] = (f, r, bits, ch, peak, raw, group)
# --- music-like
for nm, k, mi, bpm, d in (('pop_c_120', 0, 0, 120, 60), ('pop_g_100', 7, 0, 100, 90), ('pop_eb_132', 3, 0, 132, 60), ('pop_a_minor_90', 9, 1, 90, 60), ('pop_fs_minor_150', 6, 1, 150, 60), ('pop_d_minor_76', 2, 1, 76, 120), ('pop_b_174', 11, 0, 174, 60)):
    sig(nm, lambda k=k, mi=mi, bpm=bpm, d=d, nm=nm: pop(k, bpm, d, mi, nm))
sig('pop_long_240s', lambda: np.concatenate([pop(0, 118, 80, 0, 'l1') * .5, pop(9, 118, 80, 1, 'l2'), pop(5, 118, 80, 0, 'l3')]))
sig('waltz_f_96', lambda: chords(I_V_vi_IV(5), 60, 96, beats=3) + .5 * drums(60, 96, name='w', beats=3))
sig('ballad_ab_60', lambda: chords(I_V_vi_IV(8), 60, 60, dec=.7) + melody(MA, 60, 60, 68, name='b'))
sig('chords_c_pad', lambda: chords(I_V_vi_IV(0), 60, 60, bass=False))
sig('chords_12keys', lambda: chords([(k * 7 % 12, MAJ) for k in range(12)], 72, 80))
sig('chords_7ths', lambda: chords([(2, (0, 3, 7, 10)), (7, (0, 4, 7, 10)), (0, (0, 4, 7, 11)), (9, (0, 3, 7, 10))], 60, 110))
sig('scale_c_major', lambda: np.concatenate([tone(60 + (MA + (12,) + MA[::-1])[i % 15], .5) for i in range(120)]))
sig('scale_a_minor_slow', lambda: np.concatenate([tone(57 + (MI + (12,) + MI[::-1])[i % 15], 1.0) for i in range(60)]))
sig('scale_chromatic', lambda: np.concatenate([tone(48 + i % 37, .4) for i in range(150)]))
sig('tone_440_60s', lambda: np.sin(2 * np.pi * 440 * tt(60)) * .5)
sig('tone_a_harmonics', lambda: tone(57, 60))
for b in (70, 100, 128, 180): sig('drums_%d' % b, lambda b=b: drums(60, b, name='dr%d' % b))
sig('drums_swing_110', lambda: drums(60, 110, swing=.17, name='sw'))
sig('drums_accel_80_160', lambda: np.concatenate([drums(12, b, name='ac') for b in (80, 100, 120, 140, 160)]))
sig('kick_only_128', lambda: drums(60, 128, hat=False, name='k'))
sig('click_120', lambda: impulse(60, np.arange(120) * .5, .9), group='signal')
# --- signals
sig('noise_white', lambda: noise(60, 'w'), peak=.5, group='signal')
sig('noise_pink', lambda: pink(60, 'p'), peak=.5, group='signal')
sig('silence_60s', lambda: np.zeros(60 * R), raw=True, group='signal')
sig('silence_dc1', lambda: np.full(60 * R, 1 / 32768.), raw=True, group='signal')
sig('lead_silence_10s', lambda: np.concatenate([np.zeros(10 * R), pop(0, 120, 50, name='pop_c_120')]), group='signal')
sig('mid_silence', lambda: np.concatenate([pop(0, 120, 20, name='q1'), np.zeros(20 * R), pop(0, 120, 20, name='q1')]), group='signal')
sig('impulse_single', lambda: impulse(60, 30, .99), raw=True, group='signal')
sig('sweep_30_16k', lambda: sweep(60, 30, 16000), group='signal')
# --- levels / formats of the same music
P = lambda r=R, d=60: pop(0, 120, d, name='pop_c_120', r=r)
sig('level_minus60db', P, peak=.001, group='level'); sig('level_minus30db', P, peak=.0316, group='level'); sig('level_clipped', P, peak=4., group='level')
sig('fmt_mono_44k16', P, ch=1, group='format'); sig('fmt_stereo_44k24', P, bits=24, group='format'); sig('fmt_mono_44k24', P, bits=24, ch=1, group='format')
for r in (8000, 11025, 16000, 22050, 32000, 48000, 88200, 96000): sig('fmt_stereo_%d_16' % r, lambda r=r: P(r), r=r, group='format')
sig('fmt_stereo_48000_24', lambda: P(48000), r=48000, bits=24, group='format')
sig('stereo_wide', lambda: np.stack([pop(0, 120, 60, name='pop_c_120'), np.roll(pop(0, 120, 60, name='pop_c_120'), 700) * .6], 1), group='format')
sig('stereo_antiphase', lambda: np.stack([P(), -P()], 1), group='format')
# --- lengths
for d in (20, 30, 32, 33, 34, 35, 40): sig('len_%ds' % d, lambda d=d: P(R, d), group='length')
sig('len_340s', lambda: P(R, 340), group='length')
sig('mono_odd_frames', lambda: P(R, 40)[:-3], ch=2, group='length')
# --- unit probes (short; the DLL reports error, but the frame features stay readable with --debug)
sig('probe_impulse_t0', lambda: impulse(6, 0.0, .9), raw=True, group='probe'); sig('probe_impulse_4s', lambda: np.concatenate([np.full(1, 1 / 32768.), impulse(6, 4.0, .9)]), raw=True, group='probe')
for m in range(24, 109, 7): sig('probe_sine_m%d' % m, lambda m=m: np.sin(2 * np.pi * hz(m) * tt(3)) * .5, raw=True, group='probe')
sig('probe_sine_440_q', lambda: np.sin(2 * np.pi * 440 * tt(3)) * .01, raw=True, group='probe')
sig('probe_two_tones', lambda: .3 * np.sin(2 * np.pi * hz(60) * tt(3)) + .3 * np.sin(2 * np.pi * hz(67) * tt(3)), raw=True, group='probe')
sig('probe_chromatic', lambda: np.concatenate([.5 * np.sin(2 * np.pi * hz(m) * tt(.25)) for m in range(21, 109)]), raw=True, group='probe')
sig('probe_noise_5s', lambda: .2 * noise(5, 'pn').clip(-4, 4), raw=True, group='probe')
sig('probe_dc_step', lambda: np.concatenate([np.full(4 * R, .1), np.full(2 * R, .5)]), raw=True, group='probe')

def render(name):
    f, r, bits, ch, peak, raw, _ = S[name]; x = np.asarray(f(), float)
    if not raw: x = x / np.abs(x).max() * peak
    if x.ndim == 1 and ch == 2: x = np.stack([x, x], 1)
    fs = 1 << bits - 1; q = np.clip(np.rint(x * fs), -fs, fs - 1).astype('<i4').reshape(-1)
    d = q.astype('<i2').tobytes() if bits == 16 else q.view('u1').reshape(-1, 4)[:, :3].tobytes(); ba = ch * bits // 8
    return b'RIFF' + struct.pack('<I', 36 + len(d)) + b'WAVEfmt ' + struct.pack('<IHHIIHH', 16, 1, ch, r, r * ba, ba, bits) + b'data' + struct.pack('<I', len(d)) + d
if __name__ == '__main__':
    o = sys.argv[1]; os.makedirs(o, exist_ok=True)
    for n in sys.argv[2:] or S: open(os.path.join(o, n + '.wav'), 'wb').write(render(n))
