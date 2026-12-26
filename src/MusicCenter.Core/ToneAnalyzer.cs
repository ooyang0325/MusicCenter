using System.Buffers.Binary;
namespace MusicCenter.Core;

/// <param name="Smfmf">The data for Walkman players. Short tracks still get the beat blocks, as in the original.</param>
/// <param name="TooShort">Fewer than about 30 seconds of sound.</param>
public sealed record ToneResult(byte[] Smfmf, bool TooShort, float Bpm);

/// <summary>12 TONE ANALYSIS: the algorithm of Music Center's MMLib11, reimplemented. Feed PCM, then <see cref="Finish"/>.</summary>
public sealed class ToneAnalyzer
{
    /// <summary>Bytes Music Center passes per call. The original's resampler makes the result depend on it.</summary>
    public const int CallBytes = 4096;
    const int MinFrames = 3802;
    readonly ToneTables _t; readonly ToneFeatures _f = new(); readonly ToneFrontEnd _in; readonly int _rate, _channels, _bits;

    public ToneAnalyzer(ToneTables tables, int rate, int channels, int bits, Action<ushort[]>? frames = null)
    {
        (_t, _rate, _channels, _bits) = (tables, rate, channels, bits);
        _in = new(rate, channels, bits, tables, frames == null ? _f.Add : v => { frames(v); _f.Add(v); });
    }

    /// <summary>True once further input cannot change the result (300 seconds of sound).</summary>
    public bool Full => _f.Full;
    /// <summary>One input call of the original: little-endian interleaved PCM.</summary>
    public void Feed(ReadOnlySpan<byte> pcm) => _in.Feed(pcm);

    /// <summary>Analyse a whole PCM buffer in calls of the size Music Center uses.</summary>
    public static ToneResult Analyze(ToneTables tables, ReadOnlySpan<byte> pcm, int rate, int channels, int bits, int callBytes = CallBytes)
    {
        var a = new ToneAnalyzer(tables, rate, channels, bits); callBytes -= callBytes % (channels * bits / 8);
        for (var p = 0; p < pcm.Length && !a.Full; p += callBytes) a.Feed(pcm.Slice(p, Math.Min(callBytes, pcm.Length - p)));
        return a.Finish();
    }

    /// <summary>Decode a file to what Music Center feeds its analyser (44.1 kHz, 16 bit, stereo) and return the SMFMF data.</summary>
    /// <exception cref="ToneException">Too short, not decodable, or DSD.</exception>
    public static byte[] Analyze(string path, ToneTables tables, CancellationToken ct = default, IProgress<double>? progress = null)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".dsf" or ".dff") throw new ToneException(ToneError.Unsupported, "12 TONE ANALYSIS is not available for DSD files.");
        const int rate = 44100; var a = new ToneAnalyzer(tables, rate, 2, 16); var call = new byte[CallBytes]; int fill = 0; long done = 0;
        try
        {
            using var src = new ToneSource(path); var len = Math.Min(src.Duration, 300); var buf = new float[4096 * src.Channels]; var conv = new ToneResampler(src.Rate, src.Channels, src.EightBit);
            for (var n = 1; n > 0 && !a.Full;)
            {
                ct.ThrowIfCancellationRequested(); n = src.Read(buf); done += n / src.Channels;
                foreach (var v in conv.Process(buf.AsSpan(0, n)))
                {
                    BinaryPrimitives.WriteInt16LittleEndian(call.AsSpan(fill), v);
                    if ((fill += 2) == CallBytes) { a.Feed(call); fill = 0; }
                }
                if (len > 0) progress?.Report(Math.Min(.95, .95 * done / src.Rate / len));
            }
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { throw new ToneException(ToneError.Unreadable, e.Message, e); }
        if (done == 0) throw new ToneException(ToneError.Unreadable, "No sound could be read from " + Path.GetFileName(path));
        // The original cuts a call to whole pairs of stereo frames.
        a.Feed(call.AsSpan(0, fill & ~7)); ct.ThrowIfCancellationRequested();
        var r = a.Finish(); progress?.Report(1);
        return r.TooShort ? throw new ToneException(ToneError.TooShort, "12 TONE ANALYSIS needs about 33 seconds of sound.") : r.Smfmf;
    }

    /// <summary>Results 0..85 of the original, for tests.</summary>
    internal byte[] Bytes { get; private set; } = [];
    internal int[] Statistics { get; private set; } = [];

    public ToneResult Finish()
    {
        var nf = _f.Frames; var enough = nf >= MinFrames; var rhythm = new ToneRhythm(_f, _t);
        float[] sa = _f.StatA(0, nf), sb = _f.StatB(0, nf); var s = new ToneStructure(rhythm, _f, _t, sa);
        var v = Derive(rhythm, s, sa, sb); var scores = ToneScores.Evaluate(_t, v);
        byte B(double x) => (byte)Math.Clamp((int)x, 0, 254);

        var bf = new byte[36]; Array.Fill(bf, (byte)255);
        if (enough)
        {
            string[] names = ["", "tempoBpm", "tempoReg", "tempoSpread", "majorRatio", "deg0", "deg1", "deg2", "deg3", "deg4", "deg5", "trans0", "trans1", "trans2", "trans3", "trans4", "trans5", "trans6", "trans7", "trans8", "trans9",
                "chordVariety", "chordClarity", "keyClarity", "peakCount", "valleyB", "fluxBalance", "peakSharp", "", "peakHeight", "levelVar", "corrSame", "decayB", "corrShift", "highMid", "lowMid"];
            for (var i = 0; i < 36; i++) if (names[i] != "") bf[i] = B(v[names[i]]);
            bf[0] = B(_f.Loudness());
        }
        Bytes = [.. bf, .. scores[40..].Select(x => enough ? B(x) : (byte)255), .. scores[..40].Select(x => enough ? B(x) : (byte)255)];
        Statistics = [.. Enumerable.Range(0, 64).Select(i => (int)v["z" + i])];

        var o = new List<SmfmfBlock>(); void Add(string id, byte[] b) => o.Add(new(id, b));
        if (enough) { var b = new byte[4]; BinaryPrimitives.WriteSingleBigEndian(b, Math.Max(rhythm.Bpm, 0)); Add("GBPM", b); }
        Add("STBF", bf);
        if (rhythm.Beats > 0) Add("STSA", Highlights(rhythm, s));
        if (enough)
        {
            var mo = new byte[160]; var hf = new byte[160];
            for (var i = 0; i < 40; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(mo.AsSpan(4 * i), (ushort)(0x100 + i / 4)); mo[4 * i + 2] = (byte)(i % 4); mo[4 * i + 3] = B(scores[40 + i / 4]);
                BinaryPrimitives.WriteUInt16BigEndian(hf.AsSpan(4 * i), (ushort)(0x800 + i)); hf[4 * i + 2] = B(scores[i]);
            }
            Add("STMO", mo); Add("STHF", hf);
        }
        if (rhythm.Beats > 0) Add("STMM", ToneTimeline.Build(rhythm, s, _rate, _channels, _bits, _in.Lead));
        return new(Smfmf.Write(o), !enough, rhythm.Bpm);
    }

    /// <summary>Start of the chosen highlight and up to 32 candidates, in ms.</summary>
    byte[] Highlights(ToneRhythm r, ToneStructure s)
    {
        var list = new List<int>(); int last = -1, prev = -2, nx = 0, nb = r.Beats;
        for (var q = nb - 1; q >= 0; q--)
        {
            void Append(int beat) { last = (int)r.Time[beat]; if (list.Count < 32) list.Add(last); }
            if (q == s.ChorusBeat && (int)r.Time[nx] != last) Append(q);
            if (q != nb - 1 && (s.Label[q] != prev || q == 0) && prev == s.ChorusLabel && (int)r.Time[nx] != last) Append(nx);
            prev = s.Label[q]; nx = q;
        }
        if (list.Count == 0) return [];
        list.Add((int)r.Time[s.ChorusBeat]); list.Reverse();
        var lead = (int)(_in.Lead / (_rate * (double)0.001f)); var b = new byte[4 * list.Count];
        for (var i = 0; i < list.Count; i++) BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(4 * i), Math.Max(0, list[i] + lead));
        return b;
    }

    /// <summary>The named inputs of the scores, scaled to a mean of 50.</summary>
    Dictionary<string, double> Derive(ToneRhythm r, ToneStructure s, float[] sa, float[] sb)
    {
        var v = new Dictionary<string, double>(); int nb = r.Beats, major = 0; int[] deg = new int[6], tr = new int[10]; float cc = 0, kc = 0;
        (int From, int To)[] moves = [(0, 5), (0, 7), (5, 7), (5, 0), (7, 0), (21, 2), (21, 4), (2, 4), (2, 21), (4, 21)];
        var pairs = new HashSet<(int, int)>();
        for (int i = 0, was = -1; i < nb; i++)
        {
            var t = (r.Chord[i] % 12 - s.Key[i] + 12) % 12 + r.Chord[i] / 12 * 12; if (t < 12) major++;
            if (was >= 0 && was != t) pairs.Add((was, t));
            // Degrees II and III count as major or minor alike.
            int Fold(int x) => x is 14 or 16 ? x - 12 : x; int a = Fold(was), b = Fold(t);
            var d = Array.IndexOf([0, 5, 7, 21, 2, 4], b); if (d >= 0) deg[d]++;
            var m = Array.IndexOf(moves, (a, b)); if (m >= 0) tr[m]++;
            was = t; cc = (float)((double)cc + ToneFeatures.Sd(r.ChordScore[i])); kc = (float)((double)kc + ToneFeatures.Sd(s.KeyScore[i]));
        }
        int Z(double x, double m, double sd) => (int)(x * (100 / (sd * 6)) + (50 - m * 100 / (sd * 6)));
        for (var i = 0; i < 6; i++) v["deg" + i] = Z((double)deg[i] / nb * 10000, _t.D(0x3e388 - 8 * i), _t.D(0x3e0a0 - 8 * i));
        for (var i = 0; i < 10; i++) v["trans" + i] = Z((double)tr[i] / nb * 10000, _t.D(0x3e358 - 8 * i), _t.D(0x3e070 - 8 * i));
        for (int i = 0, k = 0; i < 64; i++)
        {
            var fixedScale = i is 19 or 35 or 51; // deviation of a constant
            v["z" + i] = Z(sa[i] * 1e8, fixedScale ? 50 : _t.D(0x3e298 - 8 * k), fixedScale ? 16.66666 : _t.D(0x3dfa8 - 8 * k)); if (!fixedScale) k++;
        }
        void Map(string n, double x, double scale, int at, int sign) => v[n] = (int)(x * scale * _t.D(at) + sign * _t.D(at - 8));
        double Q(int i) => Math.Sqrt(sb[i]);
        Map("tempoReg", r.TempoLog, 10, 0x3ddb8, -1); Map("tempoSpread", r.Spread, 1e4, 0x3dda0, -1); Map("majorRatio", (double)major / nb, 1e4, 0x3dd90, -1);
        Map("chordVariety", pairs.Count, 1e4, 0x3dd70, 1); Map("chordClarity", 1 - (float)((double)cc / nb), 1e4, 0x3dd60, -1); Map("keyClarity", 1 - (float)((double)kc / nb), 1e4, 0x3dd50, -1);
        Map("peakCount", sb[8], 1e5, 0x3dd38, -1); Map("valleyB", sb[9], 1e4, 0x3dd28, 1); Map("corrSame", sb[11], 1e4, 0x3dd18, -1); Map("decayB", 1 - (double)sb[13], 1e4, 0x3dd08, -1);
        Map("corrShift", (double)sb[12] + sb[10], 1e4, 0x3dcf8, 1); Map("peakSharp", sb[14], 1e4, 0x3dcd8, -1); Map("constB", 1 - (double)sb[3], 1e4, 0x3dcc8, -1);
        Map("fluxBalance", sb[0] > 0 ? (Q(4) + Q(5) - (Q(6) + Q(4) + Q(7) + Q(5))) / sb[0] : 0, 1e4, 0x3dce8, 1); if (sb[0] <= 0) v["fluxBalance"] = 0;
        Map("peakHeight", 1 - (double)sb[15], 1e4, 0x3dcb8, -1); Map("levelVar", sb[16], 1e4, 0x3dca8, 1); Map("highMid", sb[1], 1e4, 0x3dc98, 1); Map("lowMid", sb[2], 1e4, 0x3dc88, 1);
        foreach (var k in v.Keys) v[k] = (float)v[k];
        v["tempoBpm"] = r.Bpm; return v;
    }
}
