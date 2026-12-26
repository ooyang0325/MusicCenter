# 12 TONE ANALYSIS: the analysis algorithm of MMLib11.dll

Functional specification, from PCM input to the bytes of the SMFMF blocks. Container, tags and application behaviour are in `smfmf-format.md`. The 50 regression scores are in `tone-scores.json` (section 11).

Source: MMLib11.dll 1.1.02.0643, SHA-256 `0629f59999dea2e9199354f0361bb8e170b165fdbca434796f303aff6b6ca27a`, 32-bit. RVAs below are offsets in the mapped image; for this DLL the **file offset equals the RVA**.

## 0. Evidence

A private prototype of exactly this specification was run on the 80 WAV files in `tone_oracle/golden` (3 to 340 s, 8 to 96 kHz, mono/stereo, 16/24 bit, music, noise, silence, impulses).

| checked | result |
|---|---|
| Whole `.smfmf`, `.loud.smfmf`, `.extra.smfmf` from the WAV | 80 of 80 byte-identical in all three variants |
| Raw frames (`.frames`) | 80 of 80 identical |
| Result ids 0..85, 88, 90, and the debug integers | 80 of 80 identical |
| Four longer signals, every intermediate array against the DLL's memory | no mismatch |
| Other input chunk sizes (128, 1024, 30000, 65536 bytes; 5 files) | 20 of 20 identical to the DLL at the same chunk size |
| Same prototype with plain C `double` maths (no x87) | 80 of 80 identical, with the histogram rule of 7.2 |
| Same, with an ordinary double-precision FFT | 80 of 80 identical |

Items marked **[R]** were only read in the code. Everything else was exercised by the runs above.

## 1. Numeric rules

- `f32(x)` = round to IEEE float32. State and arrays called *float* are rounded on every store. **All other arithmetic is IEEE double.** (The DLL runs the x87 with 53-bit precision.) No fused multiply-add, no reordering: evaluate left to right as written.
- In every accumulation "`s` (float) += ..." compute in double and round once per addition. "double sum" means no rounding inside the loop.
- `T(x)` = truncate toward zero to int32. Integer `/` truncates toward zero.
- Constants with an `f` suffix are float32 values widened to double.
- `ln`, `exp`, `pow`, `sqrt`, `sin`, `cos`: ordinary double functions were sufficient. The DLL uses 80-bit intermediates, so a difference of 1 ulp before a rounding or truncation is possible in principle; none occurred in the tests.
- `mean(x,n)` = f32(double sum / n).
- `sd(x,n)`: m = mean(x,n); v = double sum of (x-m)^2; if n > 2 then v /= n-1 (for n <= 2 there is no division); if v > 0 then v = sqrt(v); result f32(v).
- `post(x; m1,s1,m2,s2)`: all arguments float32. g = exp(-(x-m1)^2/(2 s1^2)), h = exp(-(x-m2)^2/(2 s2^2)); result f32(g/(h+g)); if h+g is 0 the result is x (**only when both are 0 in the 80-bit exponent range**, i.e. both exponents beyond about -11399; the DLL keeps g and h on the x87 stack, so with doubles compute 1/(1+exp(u-v)) from the exponents -u, -v when g+h underflows) [corrected: chorus score 397 of a noise signal gives 0, not 397]; if s1 or s2 is not positive the result is 0.5.
- `K[rva]` = float64 read from the DLL at that RVA; `KF[rva]` = float32.
- fpm = 0.12708880007266998f (frames per millisecond).

## 2. Tables to read from the user's DLL

Verify the DLL hash, then the table hash. The port reads the values at run time.

| name | RVA | type, size | SHA-256 of the bytes |
|---|---|---|---|
| LP: half-band prototype | 0x46138 | f64[256] | `6f1a815dae9dc5c74feae3c06fdc5f0ee4018002f84b3e54b870acb81fe3a63d` |
| GAIN: band gains | 0x47338 | f64[12] | `7be538a025615b14a2f3ec9a6e1c3ed1a5c7b9cf4142ad9a4979ee68a62b5e2a` |
| BAND: semitone band-pass filters | 0x47c38 | f64[12][47] | `cf4a42bf8723517d9319aef67f34100f8aac564ee7bc5bd2bfcb2de9eae06ba9` |
| SCORE: score coefficients, f64 and f32 mixed (addresses in `tone-scores.json`) | 0x3a000 | 15464 bytes | `50ec3c320b079f271def306b6b315202794eb59ca5118f189e148134149c0ab3` |
| MAPS: linear maps of the features | 0x3dc80 | f64[40] | `4225ac681107316edb552ad2734ce508811fcbf4feffeb52fca343aca5797185` |
| ZS: deviations of the 64 track statistics | 0x3ddc8 | f64[61] | `8dda10196718bb092a06c14cdbfc582b8ac9d42dac4e5309e852a1470a0abc00` |
| TS, RS: deviations, transitions [10] then degrees [6] | 0x3e028 | f64[16] | `82ef047d3a194b2e15c844188e615995558ddf0e17b7db9f248e6fd7dcf4f194` |
| ZM: means of the 64 track statistics | 0x3e0b8 | f64[61] | `d0d3dce4361b2d2edb18f5e88c8d64192e7aa1632dddecb5290f62219c3c16d8` |
| TM, RM: means, transitions [10] then degrees [6] | 0x3e310 | f64[16] | `8309de952740c7728584b9ae4d2bf73750feee78a4098e394c496f82aed737fb` |
| KEY: key score constants | 0x3e3a0 | f32[4] | `7957074043da07996fa3e82f5dbdc5c83fb1f2db77c845d7f7fd2b9257bd2a0e` |
| CH2: chord mode regression | 0x3e3b8 | f64[10] | `d2b1e81a5777c11b58eff29cec968952f8fc59d4e26848593fcc0c1c9203a7e6` |
| CH1: chord root regression | 0x3e410 | f64[10] | `3c7825d92d66c3106dc90bc0952147c6269bc7b3fea834d7e1134f2a2690215c` |
| DOWN: downbeat regression | 0x3e498 | f64[14] | `d2e9d1520adafb3911f9289dbb7bd7ae5b5c48f9b7e6eb59f63f46058af33bff` |
| TREG: tempo regression | 0x3e520 | f64[17] | `daa1c59b8051845a86bf1c877f1d10359f7bc2660a555f84942e84fb9efae659` |
| CHOR: chorus regression | 0x3e5f8 | f64[26] | `9a08918d75e0a5f0ca5ea323a8c872cc9cdc6a3b5437472b21f799f1ca5a0294` |

Some general constants lie between the coefficients and are shared with other code: 0x3bb50 = 50.0 (f64), 0x3d210 = 50 (f32, also the lower limit of the tempo loop in 7.4), 0x3dd40, 0x3dd78, 0x3dd80, 0x3dda8 (scale factors inside the MAPS range). An overflowing score becomes a negative integer, i.e. byte 0.

Also in the image, but unused by this configuration: prototypes at 0x46938 (192 taps) and 0x46f38 (128 taps), short band filters at 0x47398 (12 x 23).

## 3. Interface and limits

- Format: channels 1 or 2, rate 8000..96000 Hz (any integer), 16 or 24 bits. Otherwise E_INVALIDARG.
- An input call must hold a nonzero multiple of channels*bits/8 bytes, otherwise it fails.
- Parameter 4 (bool, default off): measure loudness. The DLL only accepts VARIANT_TRUE (-1) as "on"; Music Center passes 1, so for Music Center it is **off**.
- Parameter 5: maximum analysed length in ms, 30000..3600000, default 300000. maxFrames = T(ms*0.12672f), default 38016. maxBeats = T(ms*0.0032f), default 960. **[R]** for values other than the default.
- Read-only parameters: 0 = 6 (octaves), 1 = 256 and 2 = 47 (filter lengths), 3 = version text. Debug switches 0xF8E0001..4: raw frames, texts, 64 integers, VNDM block.
- The last input call has bLast set. Its samples are processed like any others, then the track is finalised. **Nothing is flushed:** incomplete resampler groups and incomplete 128-frame blocks are lost.
- Completion status: 0 = ok; 2 = "PCM too short" when nf < 3802 (output is still produced, section 12); 5 = failure.

### 3.1 The output depends on the call size
Because of the interpolation detail in 5.2, the size of each input call changes some low bits. To equal Music Center's output, feed the same calls: **4096 bytes per call** for 16-bit stereo (per `smfmf-format.md`'s author and the golden files; the goldens use 4032 for 24 bit). Processing must follow section 4 per call.

## 4. PCM stage (per input call)

1. Reduce to int16: 16-bit samples as they are; 24-bit samples keep the upper two bytes (arithmetic shift right by 8, no rounding).
2. Only if loudness is on, for every sample of every channel (including leading silence): count++; sumsq (float) += (s/32768)^2; peak = max(peak, s), signed, starting at 0 (negative samples never count).
3. Until the first frame with any nonzero channel has been seen (state kept across calls), drop frames and count them in `lead`.
4. Mono: stereo gives (L+R)>>1 (arithmetic shift, floor); mono is unchanged.
5. Split the remaining mono samples of this call into pieces of at most 4096. For each piece: feed it to section 5, then immediately pull every available spectral frame.
6. Discard the first 292 frames of the track (formula in 5.1). Number the others g = 0, 1, 2...
7. Collect frames in blocks of 128 for section 6. A block is ignored if nf + 128 > maxFrames. nf = 128 * accepted blocks.

Loudness value (only if on) = f32( double sum over channels of sqrt(sumsq/count)*32767 ).

## 5. Spectral front end: 72 semitone bands, 127.09 frames/s

### 5.1 Setup
- Internal rate Fi = 7040 * 2^(-1+5/24) = about 4067 Hz. r = rate/Fi, D = 1; while r >= 2: r *= 0.5, D *= 2.
- Ring buffer of size R = 16384/D floats, all zero. Write index wr = 0, read position rp = 0.0 (double).
- Six octaves o = 0 (lowest) .. 5 (highest), 12 bands each. Band index i = 12*o + k.
- Integer filters, int16 by truncation: low[i] = T(LP[i]*32768); high[i] = the same with the sign inverted for **even** i. band[k][i] = T(sqrt(GAIN[k])*BAND[k][i]*32768). Newest sample is at index 0.
- FIR output = int16( (32-bit wrapping sum of h[i]*x[i]) >> 15 ).
- Decimation of the energies: per[0] = 1, per[o] = 2^(o-1) for o >= 1.
- Smoothing: a[o][k] = f32(2^(k/12 + o - 2)) for o = 0, 1; a = 1 for o >= 2.
- Delay equalisation: c = 1, b = 0; for o = 5 down to 0: c *= 2, b += 64*c, d[o] = 23*c + b. The output queue of each band of octave o starts with (d[0]-d[o])*2/64 zeros. Frames to skip = (d[0]-d[5])*2/64 = 292.

### 5.2 Feeding samples
1. Decimate: collect D values f32(s/32768); every D values, write f32(double sum / D) into the ring at wr, advance with wrap.
2. Loop: av = wr - T(rp), plus R if negative. If T(av/r) < 64, stop. Otherwise make 64 samples: i = T(rp), f = rp - i, y = f32((1-f)*ring[i]); i = i+1 with wrap; y = f32(f*ring[i] + y); w = int16(T(y*32768)); rp = r + rp, minus R if >= R.

   Quirk: the last interpolation of a group can read ring[wr], a cell not yet written. It then holds zero or old data. This is why the call size matters. Do not correct it.
3. Process the group from the top octave down. Length L = 64, buffer w. For o = 5..0: L /= 2. For j = 0..L-1:
   - shift w[2j] into the high and the low filter; hi and lo are the outputs at that moment; then shift w[2j+1] into both without computing.
   - w[j] = lo (input of the next lower octave).
   - for each k: v = FIR(band[k], fed with hi)/32768; acc[o][k] (float) += v*v.
   - count[o]++. When it reaches per[o]: for each k, e = acc/per[o]*262144*a + (1-a)*st, with st the previous smoothed value; st = f32(e); append min(T(e), 65535) as u16 to the queue of (o,k); acc = 0. Then count = 0.

### 5.3 Pulling frames
A toggle starts at 0. Available frames = toggle + 2*(unread entries of band (0,0)). For each frame: every band of octaves 1..5 takes its next queue entry (0 if empty). Octave 0 has half the rate: when the toggle is 0 it takes a new entry and remembers it; when 1 it repeats the remembered one. Then invert the toggle.

A frame is v[0..71], u16. Band 0 is the pitch class called C in the output (key 0, chord 0).

## 6. Block stage

For each band: L = v > 0 ? f32(ln(v)*0.125) : 0; Q = f32(sqrt(v)).

### 6.1 Sixteen frame features, two configurations
"ema(s; x, a)" means s = f32((1-a)*x + a*s), float state starting at 0, kept over the whole track. Weights: W_{mu,sigma}[i] = f32(exp(-(i-mu)^2/(2 sigma^2))). iN = f32(1/72).

| item | config A | config B |
|---|---|---|
| level: input, W, a | L, (60,72), .97f | L, (42,100), 0 |
| band edges e1, e2 | 24, 48 | 20, 51 |
| peaks: input, W, a, offset | L, (81,14), .094f, .353f | L, (42,100), 0, 0 |
| correlation: input, W, a, lag P | Q, (56,72), .118f, 5 | L, (42,100), 0, 1 |
| decay: input, W, a, k | Q, (65,70.38f), .727f, -.113f | L, (42,100), 0, -0.05129329487681389f |
| valley: input, W, a, width w | Q, (26,41), .296f, 4 | L, (42,100), 0, 3 |

The smoothed input is x*W, except that for correlation with input Q the product is ((1-a)*W)*Q + a*s, and for decay with Q it is ((1-a)*Q)*W + a*s.

With A[i] the smoothed level, bands low 0..e1, mid e1+1..e2, high e2+1..71:

| feature | definition |
|---|---|
| 0 | iN * sum(A) |
| 1 | mean high - mean mid (band sums float, means float) |
| 2 | mean low - mean mid |
| 3 | 1.0 |
| 4, 5 | with fl = {f32(f32(sum low)/n), f32(f32(sum high)/n)} and pv the previous fl (0 at start): d = pv - fl; d^2 if d < 0 (rise), else 0; for low, high |
| 6, 7 | d^2 if d > 0 (fall), else 0; for low, high |
| 8 | iN * number of peaks above th, where a peak k in 1..70 has A[k] > both neighbours, and th = f32(sum(A)*iN + offset); A is the smoothed *peaks* input |
| 14 | mean over all peaks of (A[k]-A[k+1]) + (A[k]-A[k-1]); 0 if none |
| 15 | mean of A at peaks - mean of A at the other positions 1..70; 0 if either set is empty |
| 10, 11, 12 | Pearson correlation of the smoothed spectrum P frames ago over bins 1..70 with the current one over bins 0..69, 1..70, 2..71; 0 at the first frame **of each 128-frame block** |
| 13 | decay, below |
| 9 | valley, below |

- Correlation details: iv = 1/70. Mean of the old one is double; means of the current ones are float sums, then f32(iv*sum). Variance of the old one double; the three variances and covariances are float accumulators. Result f32(cov/(sqrt(v0)*sqrt(v))), 0 if a variance is not positive.
- Decay: peak hold p[i] (float, 0 at start, whole track). Config A: p = f32(f32(exp(k))*p). Config B: p = f32(p + k). Let v be the smoothed value: if v > p then p = v, else E += p - v. Feature = iN*E.
- Valley: s = smoothed input. For j = w..71-w: mn = min(100, s[j-w .. j+w-1]). Config A: if s[j] > 0 add mn/s[j]. Config B: add s[j] - mn. Divide by 72-2w.

Per block of 128 frames and configuration: feat[i].mean = mean(128), feat[i].dev = sd(128), both float. Blocks that were never filled are 0 and may be read later (short tracks).

Loudness scalar: tot (float) accumulates every Q of every accepted frame. tot = f32(tot/(nf*72)); loudness = tot > 0 ? f32((ln(tot)/ln 2)*6) : tot.

### 6.2 Track statistics
`stat(cfg, a, b)`: blocks s = a/128 .. b/128 - 1, n = max(1, difference). For i = 0..15: S[i] = mean and S[16+i] = sd of feat[i].mean; S[32+i] = mean and S[48+i] = sd of feat[i].dev.
Let SA = stat(A,0,nf) and SB = stat(B,0,nf).

### 6.3 Three chroma sets, one vector per two frames
Per band, float sums over the two frames of L (skipped when v = 0) and of Q; multiply by 0.5f. Vector index = frame/2. Fold for (mu, sigma): w[i] = f32(exp(-(i-mu)^2/(2 sigma^2))); within each pitch class c divide the six weights by their sum (multiply by its reciprocal, round to float); float accumulate w[i]*x[i] over ascending i into class i%12; store u16 T(value*scale).

| set | input | mu | sigma | scale |
|---|---|---|---|---|
| c0 | Q | 22.710531234741211f | 8.827081680297852f | 256 |
| c1 | L | 46.61824417114258f | 10.628070831298828f | 32768 |
| c2 | L | 44.82632064819336f | 7.4820399284362793f | 32768 |

The arrays have maxFrames/2 entries and are zero beyond nf/2.

### 6.4 Three onset curves
Band ranges: 0..47, 48..60, 61..71. w[i] = f32(1.4225211143493652^(i*0.0833333358168602)*12). al = 0.25892210006713867f.
For frame g: x[i] = f32(sqrt(v)*0.5). S[i] is an int32 running sum over 52 frames: S += T(x*x*10000); S += T(old*old*(-10000)), with old = x of 52 frames before (0 at the start).
For each range: sum (double) over i of ln(old^2/m)*w[i] where m = f32(S[i]*(9.999999747378752e-05f/52)), only if old^2 > m and S[i] > 0. Smooth: y = (1-al)*sum + al*previous (float state). For g >= 52 store f32(y) at index g-52. The arrays are zero elsewhere (length maxFrames).

## 7. Tempo

### 7.1 Spectra
ns = clamp(nf/4096, 1, 10) segments. For each onset curve b = 0..2 and segment s: 4096-point complex FFT (exp(-j...)) of the curve from s*4096 (0 beyond nf), scaled by 1/4096. mag[0] = re(0), mag[2048] = re(2048), mag[k] = sqrt(f32(re^2+im^2)), float.
The DLL uses a radix-4 style split-radix FFT in float32; a double FFT rounded to float at the end gave the same final bytes everywhere.

### 7.2 Spread
Only for curve 2: 256-bin float histogram; for k = 1..2047 add mag[k] to bin q = trunc(32*log2(k/8)) if 0 <= q < 256. **For k a power of two, q is exactly 32*(log2(k)-3)**; compute it with integers, since ln-based formulas may land one bin lower (this broke 2 of 80 files).
Over i = 0..245 with h = hist[10+i]: W = f32(sum h); m = f32(sum(i*h)/sum h) (0.5 if empty); v = sum((i-m)*h*(i-m)); v = sqrt(v/W). spread = f32(v/245).

### 7.3 Best period
1. Per (s,b): for k = 128..511, if mag[k] > 0, v = mag[k] + sum over h = 1..3, e = -1..1 of (0.6f - |e|*0.4f)*mag[(k>>h)+e] (terms with index 1..2047 and value > 0). First maximum (float, strictly greater, from 0); pk = 2k. **If there is no maximum (all of mag is 0, e.g. an empty high band), pk keeps the value of the previously computed (s,b), 0 before the first.** The computation order for this is b outer, s inner. [corrected: found with 240 further signals; the goldens do not show it] While pk > 2047, pk /= 2. If pk >= 4 and pk+4 < 2047, move pk to the first largest mag > 0 in pk-4..pk+4 (unchanged if all are 0). Store TT[3s+b] = pk.
2. Votes over the n = 3ns values: V = 1 if TT is nonzero, else 0. For every pair i < j of nonzero values a, b: add 1 to both for each true condition: a = b; |a/2 - b| < 2; |a - b/2| < 2 (integer halves). best = TT at the first largest V; if 0, best = 1.
3. P = 4096/best (double). While P < 20: P *= 2, best = T(4096/P).
4. Onset sum: D[i] (float) = add curve j times {0.8246406316757202f, 1.0f, 0.5270241498947144f} for j = 0, 1, 2 in turn.
5. Initial phase: for integers e = 0, 1, ... while e < nf - 15P: s = double sum of D[T(kP+e)], k = 0..14; mk = first k with the largest D (> 0). If s > best so far: ph = mk*P + e (comparison rule below). ph starts at 0.
6. `avg(ph,per)`: mean of D[T(t)] at t = ph + k*per: k = 0, 1.. while t < nf-1; then k = -1, -2.. while t > 0 (counted if t < nf-1). 0 if none.
7. Refine: for q = -210..210: per = (q/ns + 4096)/best. See the comparison rule below. In this step a sample at t = 0 exactly is not counted; in step 8 it is.
8. `phase`: with b0 = T(ph), for c = 0, 1.. while c < P: largest avg(b0+c,P), compared as in step 7; ph = b0+c.

**Comparison rule of 7.3** [corrected: found with 640 further signals]: in steps 1, 5, 7 and 8 the candidate is the *unrounded double*, while the best so far is *stored as float32* (start 0). Strictly greater therefore lets a later equal or slightly smaller candidate win when the stored value was rounded down. Comparing float with float gives another tempo in about 1 of 60 signals. (Step 1: by analogy, no signal showed it.)

### 7.4 Octave decision
bpm = f32(fpm*60000/P). Window w = T(fpm*30000) = 3812 frames; c = max(1, nf/w). For i < c, f = stat(A, i*w, (i+1)*w) and
y = f14*K[3e5a0] - (f57*K[3e598] + f56*K[3e590]) - f11*K[3e588] + f9*K[3e580] - f0*K[3e578] - f58*K[3e570] - f50*K[3e568] + f48*K[3e560] - f32*K[3e558] + f46*K[3e550] - f41*K[3e548] + f38*K[3e540] + f16*K[3e538] + f12*K[3e530] + f44*K[3e528] + K[3e520]; ac (float) += y*0.1f. tempoLog = f32(ac/c), an estimate of ln(bpm).
b = bpm, lb = ln(b), h = ln(2)/2 (K[3e510]), l2 = 0.6931471824645996f. While lb < tempoLog - h and b < 250: b *= 2, lb += l2, P /= 2. While lb > tempoLog + h and b > 50: b /= 2, lb -= l2, P *= 2. **tempoBpm = f32(b)**.
Run `phase` again. If P < 1, P = 1.

## 8. Beats, chords, bars

F = f32(P), off = f32(fmod(ph, P)), nb = min(T((nf-off)/F)+1, maxBeats).
Beat i starts at frame t = i*F + off; compute its chord with `chord(T(t), T(F))`.

### 8.1 Chord of a frame range (st, len)
len = min(len, maxFrames-st). If len < 2: chord 0, all 24 scores 0. s = st/2, n = len/2.
`rchroma(set, k)`: per class, double sum over n vectors of f32(c*k); divide by n, float; then normalise: m = f32((1/12)*sum); var = f32(f32(1/12)*sum((x-m)^2)); factor = |var| > 1e-8 ? 1/sqrt(var) : 1; x = f32((x-m)*factor).

1. x = rchroma(c0, 1/256). For root r = 0..11, v[i] = x[(i+r)%12]:
 y = v4*K[3e458] - v11*K[3e450] + v7*K[3e448] - v9*K[3e440] - v8*K[3e438] + v3*K[3e430] - v2*K[3e428] + v0*K[3e420] - v5*K[3e418] + K[3e410]; p = post(y; 63.67926f, 6.3020105f, 36.49342f, 5.9609237f). sc[r] = sc[r+12] = p. (root, mode) = (first largest p, 0).
2. x = rchroma(c1, 1/32768). For r = 0..11:
 y = v1*K[3e400] - (v11*K[3e3f8] + v2*K[3e3f0] + v4*K[3e3e8]) + v10*K[3e3e0] + v3*K[3e3d8] + v0*K[3e3d0] + v7*K[3e3c8] + v6*K[3e3c0] + K[3e3b8]; p = post(y; 70.92759f, 8.103009f, 41.03323f, 6.2537117f), the probability of minor. sc[r] = f32((1-p)*sc[r]); sc[r+12] = f32(p*sc[r+12]). Then, in this order: if sc[r] > sc[root+12*mode], (root,mode) = (r,0); if sc[r+12] > sc[root+12*mode], (root,mode) = (r,1).
chord = root + 12*mode (0..11 major, 12..23 minor).

### 8.2 Downbeat
For i = 1..nb-2 a vector f, all 0 unless 2 <= i < nb-2. f[j], j = 0..15, = 1 if chord[q] != chord[q+1] with q = i-8+j, for 0 <= q and q+1 < nb, else 0. f16 = corr(sc_i, sc_{i-2}), f17 = corr(sc_i, sc_{i-1}).
corr over 24 values: iv = f32(1/24); m = f32(iv*f32(sum)); var = f32(iv*f32(sum(d^2))); result f32(iv*f32(sum(dx*dy))/(sqrt(var_y)*sqrt(var_x))) with x = sc_i; 0 if a variance is not positive.
y = f11*K[3e500] - f17*K[3e4f8] - f0*K[3e4f0] + f18*K[3e4e8] - f16*K[3e4e0] + f15*K[3e4d8] - f9*K[3e4d0] - f7*K[3e4c8] - f4*K[3e4c0] + f3*K[3e4b8] - f13*K[3e4b0] - f2*K[3e4a8] - f6*K[3e4a0] + K[3e498]. ac[i%4] (float) += y.
f18 is an uninitialised stack value in the DLL (observed as a tiny integer bit pattern, about 0). Use 0.
s = first largest ac (> 0), else 0. Drop the first s beats: off = f32(s*F+off), nb -= s.

### 8.3 Final beat records (i from 0)
time = f32((i*F+off)/fpm) ms (float). bar = (i+4)/4 + 1 (so the first bar is 2; only differences matter). beat = (i+4)%4 + 1.
Chords are unified over pairs: for each beat with beat = 1 or 3, take the first k maximising sc[k] + 0.5*sc_next[k] (second term absent at the end), from 0, with the comparison rule of 7.3 (unrounded double against a float32 maximum) [corrected: 3 of 450 further signals]; assign it to this beat and the next. The sc vectors are unchanged.

## 9. Structure

### 9.1 Self-similarity matrix
M = nb/2 cells of two beats; stop if M <= 0. len = M > 1 ? T((time[2]-time[0])*fpm) : 100.
- X[i][c] = f32(double sum of f32(c2/32768) over n vectors / n), from vector s = T(time[2i]*fpm)/2, n = min(len, maxFrames-s)/2; all 0 if that length is < 2 before halving.
- For a window of w = min(8, M-i) cells: mu[i] = f32(mean of the 12w values), nr[i] = f32(sqrt(sum (X-mu[i])^2)).
- sim(a,b,ma,mb,w): largest over rotation r = 0..11 of f32(s), from 0, where s = sum over q < w, c < 12 of (X[a+q][c]-mu[ma])*(X[b+q][(c+r)%12]-mu[mb]), divided by nr[b]*nr[a] if both are positive.
- S is an N x N u16 matrix, N = M-1, initially 0. K = 1.5259021893143654e-05f.
 1. Rows i = 0, 11, 22..: for j > i, S[i][j] = T(sim(i,j,i,j,min(8,M-i,M-j))*65535).
 2. For the same rows and j > i, v = S[i][j]*K; for k = 1..10: stop if v <= 0.44352856278419495f, or i-k <= 0, or S[i-k][j-k] is nonzero. Otherwise m = sim(i-k, j-k, **i, j**, w), store T(m*65535), v = m. w = 8, or M-i+k if i-k+8 > M; then M-j+k if j-k+w > M.
 3. In a second pass, after step 2 is complete for all rows: the same forward (i+k, j+k), stopping if v <= 0.2506409f, or j+k >= N, or the target is nonzero.
 The means stay those of the starting cell (i,j) while the norms are those of the moved cell. Keep this.
 4. Diagonal 65535. For j > i: v = S*K; a = exp(-52.36530685424805f*(v-0.8327847719192505f)^2); b = exp(-25.27370834350586f*(v-0.44352856278419495f)^2); S[i][j] = S[j][i] = T(a/(b+a)*65535).

### 9.2 Repeated sections
All beat labels start at -1. thr = T(0.2506408989429474*65535). Repeat for id = 0, 1, ...:
1. Run matrix R (u16, 0). For d = 0..N-2: R[d][d] = 65535; run = 0; for L = N-2-d down to 1, j = L+d: v = S[L][j]; if v < thr or v <= S[L-1][j] or v <= S[L+1][j] then run = 0, else run++; R[L][j] = R[j][L] = run. (The order matters on the diagonal: d = 0 writes runs there, later d overwrite them with 65535.)
2. Make R binary: R >= 11. pos = first row with the largest number of ones, count = best. If best < 2, stop.
3. Offsets = column - pos of the ones in row pos, ascending, at most 100.
4. Extend upward: for a = pos-1 down to 1, count offsets with S[a][a+off] >= thr (stop counting at the first a+off < 0); end if count < best. The section starts at the last accepted row (a+1). Extend downward in the same way for b = pos+1..N-1 (stop counting at the first column >= N); b is the exclusive end.
5. In beats: s = snap(2a+5); e = 2b+5; if e-s < 23, e = s+23; e = snap(e). snap(c): among beats c-8..c+7 inside the track with beat = 1, the nearest to c, the later one on ties; c if none.
6. For i = s..e-1 and each offset: beat q = 2*off+i, if inside the track and still -1, gets label id.
7. Set rows and columns off+i of S to 0 for all offsets, i = a..b-1 (inside 0..N-1).

Clean-up, from the last beat to the first, with run length cnt = 0, extent ext = 0, prev = -1: l = label[q]. If l != prev: if cnt < 23 then beats q+1..q+ext get label l, else ext = 0; cnt = 0; prev = l. Then cnt++, ext++.
Renumber labels in order of first appearance; -1 stays. n = number of labels.

### 9.3 Chorus
If n < 1: chorusLabel = 0, chorusBeat = 0.
- occ[l] = number of runs of label l; mx = max(1, largest occ).
- Position and length sums over runs (labelled runs, closed when the label changes or at the last beat): pos[l] (float) += (time[s]+time[i])*0.5/time[nb-1]; dur[l] (float) += (time[i]-time[s])*0.0010000000474974513f, i = first beat after the run (or the last beat). Divide both by occ.
- For each labelled run that ends before the end of the track (a run reaching the end is never scored): a = T(time[s]*fpm), l = T((time[i]-time[s])*fpm); F = stat(A, a, a+l); G[k] = SA[k] > 0 ? f32(F[k]/SA[k]) : 0; o = f32(occ/mx);
 y = G48*K[3e6c0] - G42*K[3e6b8] + G36*K[3e6b0] + G13*K[3e6a8] - F60*K[3e6a0] - G54*K[3e698] + G0*K[3e690] - F11*K[3e688] + F10*K[3e680] - G9*K[3e678] + G8*K[3e670] - F0*K[3e668] + G43*K[3e660] - G30*K[3e658] - F49*K[3e650] + F45*K[3e648] - F36*K[3e640] - F21*K[3e638] - F5*K[3e630] + dur*K[3e628] + pos*K[3e620] + o*K[3e618] + F48*K[3e610] + F33*K[3e608] - F40*K[3e600] + K[3e5f8]; p = post(y; 66.57563f, 5.633374f, 45.141922f, 8.4311905f). sum[label] (float) += p. The first largest p (> 0) sets **chorusBeat = s**.
- **chorusLabel** = first label with the largest sum/occ (float). It need not be the label at chorusBeat.

## 10. Keys

For each run of equal labels (including -1): h[24] = f32(count of each chord * 1000 / run length). For r = 0..11, a[k] = h[(r+k)%12], b[k] = h[12+(r+k)%12]:
- p1 = ((b3+b2) + ((b2+a8)+b3)) + (a10+a5) + a5 + b10
- u = b0+a4; q1 = (f32(b4+a7) + u) + a4
- q2 = ((((u+a4)+a9)+b11) + (((b7*KF[3e3ac]+a7)+b8)+b4) + a4) + a7
- p2 = ((q1+q2)+a4)+a4
- y = f32(p1*p2*(b9+a0)*KF[3e3a8]*KF[3e3a4] + KF[3e3a0]); ks[r] = post(y; 94.590096f, 13.996138f, 45.904926f, 4.763799f)

key = first largest ks. All beats of the run get this key and ks. (Keys are major tonics 0..11; minor is not distinguished.)

## 11. Derived features and scores

rel = (chord%12 - key + 12) % 12, mode = chord/12, t = rel + 12*mode, p = the t of the previous beat (none for the first beat). II means t in {2,14}, III means t in {4,16}. All results are int32.

**Counts.** Degrees R0..R5: beats with t = 0, 5, 7, 21, II, III. Transitions X0..X9 (previous, current): (0,5), (0,7), (5,7), (5,0), (7,0), (21,II), (21,III), (II,III), (II,21), (III,21).
**Normalised** value z(v,M,S) = T(v*(100/(S*6)) + (50 - M*100/(S*6))), v = count/nb*10000:
- deg_i = z(.., M = K[3e388 - 8i], S = K[3e0a0 - 8i]); trans_i = z(.., M = K[3e358 - 8i], S = K[3e070 - 8i]).
- z_i, i = 0..63: v = SA[i]*1e8. M runs downward from K[3e298] and S from K[3dfa8], 8 bytes per i, **but i = 19, 35, 51 are skipped in both sequences** and use M = 50.0, S = 16.66666 (K[3bb50], K[3dfd0]).

**Linear maps** T(x*scale*K[a] +/- K[b]):

| name | x | scale | a | b |
|---|---|---|---|---|
| tempoReg | tempoLog | 10 | 3ddb8 | -3ddb0 |
| tempoSpread | spread | 1e4 | 3dda0 | -3dd98 |
| majorRatio | (beats with mode 0)/nb | 1e4 | 3dd90 | -3dd88 |
| chordVariety | number of distinct (previous chord, chord) pairs, each as (mode, rel), counted when rel or mode changes | 1e4 | 3dd70 | +3dd68 |
| chordClarity | 1 - average over beats of sd(sc,24) | 1e4 | 3dd60 | -3dd58 |
| keyClarity | 1 - average over beats of sd(ks,12) | 1e4 | 3dd50 | -3dd48 |
| peakCount | SB[8] | 1e5 | 3dd38 | -3dd30 |
| valleyB | SB[9] | 1e4 | 3dd28 | +3dd20 |
| corrSame | SB[11] | 1e4 | 3dd18 | -3dd10 |
| decayB | 1 - SB[13] | 1e4 | 3dd08 | -3dd00 |
| corrShift | SB[12] + SB[10] | 1e4 | 3dcf8 | +3dcf0 |
| fluxBalance | (p - r)/SB[0]; p = sqrt SB4 + sqrt SB5; r = sqrt SB6 + sqrt SB4 + sqrt SB7 + sqrt SB5; the result is 0 if SB0 <= 0 | 1e4 | 3dce8 | +3dce0 |
| peakSharp | SB[14] | 1e4 | 3dcd8 | -3dcd0 |
| constB | 1 - SB[3] (always 0) | 1e4 | 3dcc8 | -3dcc0 |
| peakHeight | 1 - SB[15] | 1e4 | 3dcb8 | -3dcb0 |
| levelVar | SB[16] | 1e4 | 3dca8 | +3dca0 |
| highMid | SB[1] | 1e4 | 3dc98 | +3dc90 |
| lowMid | SB[2] | 1e4 | 3dc88 | +3dc80 |

The averages in chordClarity and keyClarity accumulate in float and are divided by nb in float. chordVariety is T((count*10000)*K+K).

**Scores.** `tone-scores.json` gives scores 25..74 as ordered expressions over the names above, tempoBpm (double), and coefficient addresses. It was evaluated against the DLL for 55 files x 50 scores without a mismatch. Structure: 25..64 are linear regressions, some with Gaussian terms of a feature; 65..74 are linear regressions followed by threshold rules that force the value -1, then T((((x-0.5)*0.3333333432674408f)+0.5)*100). Condition order is part of the definition.

**Highlight times.** first = T(time[chorusBeat]). List, at most 32 entries, scanning q from nb-1 to 0 with last = -1, prevLabel = -2, nx = 0:
1. if q = chorusBeat and T(time[nx]) != last: last = T(time[q]), append it;
2. if q != nb-1, and (label[q] != prevLabel or q = 0), and prevLabel = chorusLabel, and T(time[nx]) != last: last = T(time[nx]), append it;
3. prevLabel = label[q], nx = q.

(The DLL also counts chord and mode histograms, with an out-of-range index on the first beat. No output uses them.)

## 12. Values handed to the writer

byte(x) = clamp(x, 0, 254). enough = nf >= 3802. Blocks in this order:

| block | content |
|---|---|
| GBPM (if enough) | f32(max(tempoBpm, 0)) |
| GVNM (if loudness on) | f32 peak, f32 loudness value of section 4 |
| STBF | if not enough, 36 x 0xFF. Otherwise byte() of: T(loudness of 6.1), T(tempoBpm), tempoReg, tempoSpread, majorRatio, deg0..5, trans0..9, chordVariety, chordClarity, keyClarity, peakCount, valleyB, fluxBalance, peakSharp, **0xFF**, peakHeight, levelVar, corrSame, decayB, corrShift, highMid, lowMid |
| STSA (if the list is not empty) | i32: `first`, then the list in reverse order of appending; to each add T(lead/(rate*0.0010000000474974513f)), clamp to >= 0 |
| STNM (if loudness on) | f32 loudness value, i16 peak |
| STMO (if enough) | i = 0..9, quarter 0..3: u16 0x0100+i, u8 quarter, byte(score 65+i) |
| STHF (if enough) | i = 0..39: u16 0x0800+i, byte(score 25+i), u8 0. **Plain ascending order** |
| STMM (if nb >= 1) | below |
| VNDM (debug switch 4) | "application/timeraws\0", then z_0..z_63 as f32, not clamped |

### 12.1 STMM
Record layouts and event codes are in `smfmf-format.md` 1.10. Here is the data.
- Sample time of ms value t: T(rate*0.0010000000474974513f*t), using the float time. Event time = that + lead.
- Section list, from the beat labels: scan i = nb-1..0 with prev = -2, cnt = 0. If i != nb-1 and (label[i] != prev or i = 0): the section starting at beat i+1 has label prev and time = sample time of beat i+1. Its kind, first match: prev = chorusLabel or i+1 = chorusBeat: 8; prev = -1: 1 if i = 0, else 31 if cnt = 0, else 10; i = 0: 1; prev in 0..5: prev+2; otherwise the entry is dropped. For kind 1 the time is set to 0. Insert at the front; cnt++ even if dropped. Then prev = label[i].
- bar = bar[i] - bar[0] + 1; nm = 1 if the bar differs from the previous beat's bar (1 for the first beat).
- At the first beat: meta 1 (value 0), meta 0x10, meta 2 (key), meta 3 (T(tempoBpm)), meta 4, all with nm = 1; the first section with nm = 1 if its time + lead <= the beat's time (and drop it from the list); the chord.
- For every beat i = 0..nb-1: count the measure if nm (counter starts at 1); if the key changed: meta 1 (segment index+1), close the segment, counter = 1, meta 2 (new key) (this meta 1 is both the last event of the closed segment and the first event of the new one); if chord%12 changed: chord event; beat event; if the first remaining section time + lead equals the beat's time: section event **with this beat's nm**; remove it if its time <= the beat's.
- After the last beat: meta 0x11, meta 1 with value 0xFFFF (nm of the last beat), close the segment.
- Chord event degree and accidental by interval 0..11: (1,0) (1,2) (2,0) (3,1) (3,0) (4,0) (4,2) (5,0) (5,2) (6,0) (7,1) (7,0); accidental 1 = flat, 2 = sharp.

### 12.2 Result ids
0..35 = the STBF bytes; 36..45 = byte(scores 65..74); 46..85 = byte(scores 25..64); all 255 if not enough. 86 = loudness value, 87 = peak (error if loudness is off). 88 = first STSA value (ms). 89 = the whole SMFMF. 90 = the STMM block alone.

## 13. Two corrections to format.md (since applied there)
Checked against the golden files or the table bytes:
1. STHF is **not** permuted. The order list in `smfmf-format.md` 1.7 must not be applied: record 0x0800+i holds score 25+i = result id 46+i.
2. Interval 1 is (1,2), not (1,1): the table at RVA 0x398a0 holds {semitone, degree, accidental} triples and the second one reads 1,1,2.

## 14. Limits of this specification
- The C# port was compared on about 1000 further random signals. This showed the points marked [corrected]. **The original is not fully deterministic:** one signal (313 s, over the length limit) gave a different section list once, while the machine was busy, and the same bytes as the port in 24 of 24 repeats. Uninitialised memory is the likely cause, not proven.
- 9.1 stores similarities as u16 without a limit: a value above 1 (possible, since the means belong to the starting cell) wraps to about 0. Keep this.
- Tested only on synthetic signals and Windows system sounds. Real recordings should be compared with the oracle before release.
- Not run: parameter 5 other than the default; asynchronous input; failure paths.
- The musical names of the scores (moods, STHF ids) and of the features are not in the DLL logic. The names used here are descriptive labels chosen for this document.

## 15. Conversion in front of the analyser (OmgFsConvFilter.ax)
Sony.Earth/OmgFsConvFilter.ax, 86,592 bytes, SHA-256 671e495d7848356a871ed6c6e85457973daf546704600eece2518d59d0cb3983. mediacore only calls SetOutputFormat(16, 44100, 2); quality stays 0. No coefficient table: everything is computed. Doubles unless noted; x87 control word at its default (53 bits).
- Input to float32: 8 bit (b-128)/128, 16 bit /32768, 24 bit /2^23, 32 bit /2^31, float as it is. More than two channels: only the first two are kept, no mixing. Mono stays mono and is copied to both outputs at the end.
- Output: clamp(floor(f32(v*32768)), -32768, 32767). **No dithering**: the ditherers belong to the output codes 0x74/0x75, which SetOutputFormat never selects. Input that already is 44.1 kHz/16 bit/2 ch is copied; other 44.1 kHz input only gets this rounding.
- g = common factor of both rates built from 2, 3, 5, 7 only. up = 44100/g, down = rate/g. half = min(rates)/2 (integer).
- band = floor(half*0.95+0.5), attenuation A = 60. For 8-bit input: band = trunc(half*0.96), A = 48.
- N = trunc(ceil((A-7.95)*0.06963788300835655*rate/(2*half-2*band)))+1, L = N/2 (integer).
- beta (f32) = (A-8.7)*0.1102 if A >= 50, else (A-21)^0.4*0.5842+(A-21)*0.07886. I0(x) = sum over k = 0..29 of ((x/2)^k/k!)^2.
- Window w[i] (f32), i = 1..up*L: I0(f32(sqrt(1-(i/n)^2)*beta))/f32(I0(beta)), n = up*L.
- fc = 2*band/(rate*up), **the product in int32, which overflows** for example at 95999 Hz. a = i*3.14159265359. h_i (f32) = up*(sin(a*fc)/a*w[i]). Centre tap (f32) = fc*up.
- Output k: position p = k*down/up in input frames, phase = its remainder. Sum in double: for j = 0..L-1 (farthest first) h[up-phase side]*newer + h[phase side]*older; phase 0 adds f32(x*centre) last. Result to f32. The input is preceded by 2L zeros and followed by L zeros, so there is no delay. The result does not depend on the block size.
- Sources, by reading: OmgMp3Src delivers 16 bits rounded to nearest; OmgAacDecoder 16 bits; OmgFlacSrc and OmgAlacDecoder the file's own depth, 1, 2 or 6 channels. OmgDsdSrc delivers 44.1 kHz/16 bit itself through DSDProcessUnit.dll (about 1.8 MB of read-only data): **not specified and not reimplemented**.

## 16. Merge and update rules with repeated block ids
MergeSmfmf compares each block of b only with the entries that came from a (replaced entries count with their new content), never with blocks appended from b. IsSmfmfUpdatable walks all blocks: any matching block below 0x8000 means yes; the last STBF whose size has the low byte 36 decides "too short".
