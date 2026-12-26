namespace MusicCenter.Core;

/// <summary>Repeated sections, chorus and keys, from the similarity of two-beat chroma cells under every transposition.</summary>
sealed class ToneStructure
{
    const double Unit = 1.5259021893143654e-05f, Min = 0.44352856278419495f, MinForward = 0.2506409f;
    readonly ToneRhythm _r; readonly ToneFeatures _f; readonly ToneTables _t; readonly int _nb;

    /// <summary>Section of each beat, numbered by first appearance; -1 = not repeated.</summary>
    public int[] Label { get; }
    public int ChorusLabel { get; private set; }
    public int ChorusBeat { get; private set; }
    public int[] Key { get; }
    public float[][] KeyScore { get; }

    public ToneStructure(ToneRhythm r, ToneFeatures f, ToneTables t, float[] whole)
    {
        (_r, _f, _t, _nb) = (r, f, t, r.Beats); Label = new int[_nb]; Array.Fill(Label, -1); Key = new int[_nb]; KeyScore = new float[_nb][];
        if (_nb / 2 > 0) { Sections(Similarity(_nb / 2)); Chorus(CleanUp(), whole); }
        Keys();
    }

    static int Frame(float ms) => (int)(ms * ToneRhythm.FramesPerMs);

    ushort[,] Similarity(int m)
    {
        var len = m > 1 ? (int)(((double)_r.Time[2] - _r.Time[0]) * ToneRhythm.FramesPerMs) : 100;
        var x = new double[m * 12]; var c2 = _f.Chroma[2];
        for (var i = 0; i < m; i++)
        {
            int st = Frame(_r.Time[2 * i]), s = st / 2, n = Math.Min(len, ToneFeatures.MaxFrames - st); if (n < 2) continue;
            n /= 2; for (var c = 0; c < 12; c++) { double t = 0; for (var k = 0; k < n; k++) t += (float)(c2[(s + k) * 12 + c] / 32768.0); x[i * 12 + c] = (float)(t / n); }
        }
        var mu = new double[m]; var nr = new double[m];
        for (var i = 0; i < m; i++)
        {
            var w = x.AsSpan(i * 12, 12 * Math.Min(8, m - i)); double t = 0, v = 0; foreach (var a in w) t += a;
            mu[i] = (float)(t / w.Length); foreach (var a in w) v += (a - mu[i]) * (a - mu[i]); nr[i] = (float)Math.Sqrt(v);
        }
        double Sim(int a, int b, double ma, double mb, int w)
        {
            var best = 0f; var norm = nr[a] > 0 && nr[b] > 0 ? nr[b] * nr[a] : 1;
            for (var r = 0; r < 12; r++)
            {
                double s = 0;
                for (var q = 0; q < w; q++) for (int c = 0, d = r; c < 12; c++) { s += (x[(a + q) * 12 + c] - ma) * (x[(b + q) * 12 + d] - mb); if (++d == 12) d = 0; }
                var v = (float)(s / norm); if (v > best) best = v;
            }
            return best;
        }
        var n1 = m - 1; var S = new ushort[n1, n1];
        for (var i = 0; i < n1; i += 11) for (var j = i + 1; j < n1; j++) S[i, j] = (ushort)(int)(Sim(i, j, mu[i], mu[j], Math.Min(8, Math.Min(m - i, m - j))) * 65535);
        // Good matches are followed along their diagonal, with the means of the cell they started from.
        foreach (var dir in (ReadOnlySpan<int>)[-1, 1])
            for (var i = 0; i < n1; i += 11) for (var j = i + 1; j < n1; j++)
                {
                    var v = S[i, j] * Unit;
                    for (var k = 1; k <= 10; k++)
                    {
                        int a = i + dir * k, b = j + dir * k;
                        if (dir < 0 ? v <= Min || a <= 0 : v <= MinForward || b >= n1) break;
                        if (S[a, b] != 0) break;
                        v = Sim(a, b, mu[i], mu[j], Math.Min(8, Math.Min(m - a, m - b))); S[a, b] = (ushort)(int)(v * 65535);
                    }
                }
        for (var i = 0; i < n1; i++)
        {
            S[i, i] = 65535;
            for (var j = i + 1; j < n1; j++)
            {
                double v = S[i, j] * Unit, p = v - 0.8327847719192505f, q = v - Min, a = Math.Exp(-52.36530685424805f * (p * p)), b = Math.Exp(-25.27370834350586f * (q * q));
                S[i, j] = S[j, i] = (ushort)(int)(a / (b + a) * 65535);
            }
        }
        return S;
    }

    void Sections(ushort[,] S)
    {
        int n = S.GetLength(0), thr = (int)(0.2506408989429474 * 65535); if (n < 1) return;
        var R = new ushort[n, n];
        for (var id = 0; ; id++)
        {
            Array.Clear(R);
            for (var d = 0; d <= n - 2; d++)
            {
                R[d, d] = 65535; var run = 0;
                for (var l = n - 2 - d; l >= 1; l--)
                {
                    int j = l + d, v = S[l, j]; run = v < thr || v <= S[l - 1, j] || v <= S[l + 1, j] ? 0 : run + 1; R[l, j] = R[j, l] = (ushort)run;
                }
            }
            int pos = 0, best = 0;
            for (var i = 0; i < n; i++) { var c = 0; for (var j = 0; j < n; j++) if (R[i, j] >= 11) c++; if (c > best) (best, pos) = (c, i); }
            if (best < 2) return;
            var off = new List<int>(); for (var j = 0; j < n && off.Count < 100; j++) if (R[pos, j] >= 11) off.Add(j - pos);
            int a = pos, b = pos + 1;
            while (a - 1 >= 1 && Count(a - 1) >= best) a--;
            while (b < n && Count(b) >= best) b++;
            int Count(int row) { var c = 0; foreach (var o in off) { if (row < pos ? row + o < 0 : row + o >= n) break; if (row + o >= 0 && row + o < n && S[row, row + o] >= thr) c++; } return c; }

            int s = Snap(2 * a + 5), e = 2 * b + 5; if (e - s < 23) e = s + 23;
            e = Snap(e);
            for (var i = s; i < e; i++) foreach (var o in off) { var q = 2 * o + i; if (q >= 0 && q < _nb && Label[q] == -1) Label[q] = id; }
            foreach (var o in off) for (var i = a; i < b; i++) { var q = o + i; if (q < 0 || q >= n) continue; for (var k = 0; k < n; k++) S[q, k] = S[k, q] = 0; }
        }
    }

    /// <summary>Nearest first beat of a bar; the later one if two are equally near.</summary>
    int Snap(int c)
    {
        int best = c, dist = int.MaxValue;
        for (var q = c - 8; q <= c + 7; q++) if (q >= 0 && q < _nb && ToneRhythm.InBar(q) == 1 && Math.Abs(q - c) <= dist) (best, dist) = (q, Math.Abs(q - c));
        return best;
    }

    int CleanUp()
    {
        int cnt = 0, ext = 0, prev = -1;
        for (var q = _nb - 1; q >= 0; q--)
        {
            var l = Label[q];
            if (l != prev) { if (cnt < 23) for (var i = q + 1; i <= q + ext; i++) Label[i] = l; else ext = 0; cnt = 0; prev = l; }
            cnt++; ext++;
        }
        var map = new Dictionary<int, int>();
        for (var q = 0; q < _nb; q++) if (Label[q] >= 0) { if (!map.TryGetValue(Label[q], out var v)) map[Label[q]] = v = map.Count; Label[q] = v; }
        return map.Count;
    }

    void Chorus(int n, float[] whole)
    {
        if (n < 1) return;
        var runs = new List<(int Label, int From, int To, bool Scored)>();
        for (int s = 0, i = 1; i <= _nb; i++)
        {
            if (i < _nb && Label[i] == Label[s]) continue;
            if (Label[s] >= 0) runs.Add((Label[s], s, Math.Min(i, _nb - 1), i < _nb));
            s = i;
        }
        var occ = new int[n]; float[] pos = new float[n], dur = new float[n], sum = new float[n]; var time = _r.Time;
        foreach (var (l, s, i, _) in runs)
        {
            occ[l]++; pos[l] = (float)(pos[l] + ((double)time[s] + time[i]) * .5 / time[_nb - 1]); dur[l] = (float)(dur[l] + ((double)time[i] - time[s]) * 0.0010000000474974513f);
        }
        var mx = Math.Max(1, occ.Max()); for (var l = 0; l < n; l++) { pos[l] = (float)((double)pos[l] / occ[l]); dur[l] = (float)((double)dur[l] / occ[l]); }
        var top = 0f; var g = new double[64]; double K(int at) => _t.D(at);
        foreach (var (l, s, i, scored) in runs)
        {
            if (!scored) continue;
            var a = Frame(time[s]); var F = _f.StatA(a, a + (int)(((double)time[i] - time[s]) * ToneRhythm.FramesPerMs)); double o = (float)((double)occ[l] / mx);
            for (var k = 0; k < 64; k++) g[k] = whole[k] > 0 ? (float)((double)F[k] / whole[k]) : 0;
            var y = g[48] * K(0x3e6c0) - g[42] * K(0x3e6b8) + g[36] * K(0x3e6b0) + g[13] * K(0x3e6a8) - F[60] * K(0x3e6a0) - g[54] * K(0x3e698) + g[0] * K(0x3e690) - F[11] * K(0x3e688) + F[10] * K(0x3e680)
                - g[9] * K(0x3e678) + g[8] * K(0x3e670) - F[0] * K(0x3e668) + g[43] * K(0x3e660) - g[30] * K(0x3e658) - F[49] * K(0x3e650) + F[45] * K(0x3e648) - F[36] * K(0x3e640) - F[21] * K(0x3e638)
                - F[5] * K(0x3e630) + dur[l] * K(0x3e628) + pos[l] * K(0x3e620) + o * K(0x3e618) + F[48] * K(0x3e610) + F[33] * K(0x3e608) - F[40] * K(0x3e600) + K(0x3e5f8);
            var p = ToneRhythm.Posterior(y, 66.57563f, 5.633374f, 45.141922f, 8.4311905f); sum[l] = (float)((double)sum[l] + p);
            if (p > top) { top = p; ChorusBeat = s; }
        }
        for (var l = 0; l < n; l++) sum[l] = (float)((double)sum[l] / occ[l]);
        ChorusLabel = Array.IndexOf(sum, sum.Max());
    }

    void Keys()
    {
        float at = _t.F(0x3e3a0); double scale2 = _t.F(0x3e3a4), scale1 = _t.F(0x3e3a8), seventh = _t.F(0x3e3ac);
        for (int s = 0, e; s < _nb; s = e)
        {
            var h = new double[24]; for (e = s; e < _nb && Label[e] == Label[s]; e++) h[_r.Chord[e]]++;
            for (var i = 0; i < 24; i++) h[i] = (float)(h[i] * 1000 / (e - s));
            var ks = new float[12]; double[] a = new double[12], b = new double[12];
            for (var r = 0; r < 12; r++)
            {
                for (var k = 0; k < 12; k++) (a[k], b[k]) = (h[(r + k) % 12], h[12 + (r + k) % 12]);
                double p1 = ((b[3] + b[2]) + ((b[2] + a[8]) + b[3])) + (a[10] + a[5]) + a[5] + b[10], u = b[0] + a[4], q1 = ((float)(b[4] + a[7]) + u) + a[4];
                double q2 = ((((u + a[4]) + a[9]) + b[11]) + (((b[7] * seventh + a[7]) + b[8]) + b[4]) + a[4]) + a[7], p2 = ((q1 + q2) + a[4]) + a[4];
                ks[r] = ToneRhythm.Posterior((float)(p1 * p2 * (b[9] + a[0]) * scale1 * scale2 + at), 94.590096f, 13.996138f, 45.904926f, 4.763799f);
            }
            var key = Array.IndexOf(ks, ks.Max()); for (var i = s; i < e; i++) { Key[i] = key; KeyScore[i] = ks; }
        }
    }
}
