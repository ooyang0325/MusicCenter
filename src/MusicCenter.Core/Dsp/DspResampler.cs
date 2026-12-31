using System.Numerics;

namespace MusicCenter.Core;

public enum ResamplerFilter
{
    Sinc,
    PolyphaseLinearPhase,
    PolyphaseMinimumPhase,
    PolyphaseGaussApodizing,
    PolyphaseLanczos,
    PolyphaseHalfband,
    ClosedFormFft,
    FftSincM,
    FftSincL,
}

public enum ResamplerTargetMode
{
    Off,
    MaxDacRate,
    FamilyPowerOf2,
    FixedRate,
}

public sealed class PcmResampler
{
    private static readonly int[] Rates441 = [44100, 88200, 176400, 352800, 705600, 1411200];
    private static readonly int[] Rates48 = [48000, 96000, 192000, 384000, 768000, 1536000];
    private static readonly int[] AllStandardRates =
    [
        32000, 44100, 48000, 88200, 96000, 176400, 192000,
        352800, 384000, 705600, 768000, 1411200, 1536000
    ];

    private const int MaxPolyphaseTablePhases = 512;

    private readonly int _inRate;
    private readonly int _outRate;
    private readonly bool _passthrough;

    private readonly PolyphaseCore? _polyphase;
    private readonly HalfbandCascadeCore? _halfband;
    private readonly ClosedFormFftCore? _closedForm;
    private readonly OverlapSaveFftCore? _overlapSave;
    private readonly PolyphaseCore? _postPolyphase;
    private double[] _scratch = [];

    public int InputRate => _inRate;
    public int OutputRate => _outRate;
    public ResamplerFilter Filter { get; }

    public PcmResampler(int inRate, int outRate, ResamplerFilter filter)
    {
        if (inRate <= 0) throw new ArgumentOutOfRangeException(nameof(inRate));
        if (outRate <= 0) throw new ArgumentOutOfRangeException(nameof(outRate));

        _inRate = inRate;
        _outRate = outRate;
        Filter = filter;

        if (inRate == outRate)
        {
            _passthrough = true;
            return;
        }

        switch (filter)
        {
            case ResamplerFilter.Sinc:
            case ResamplerFilter.PolyphaseLinearPhase:
            case ResamplerFilter.PolyphaseMinimumPhase:
            case ResamplerFilter.PolyphaseGaussApodizing:
            case ResamplerFilter.PolyphaseLanczos:
                _polyphase = new PolyphaseCore(inRate, outRate, filter);
                break;

            case ResamplerFilter.PolyphaseHalfband:
                if (outRate > inRate && outRate % inRate == 0)
                {
                    int ratio = outRate / inRate;
                    if ((ratio & (ratio - 1)) == 0)
                    {
                        _halfband = new HalfbandCascadeCore(BitOperations.TrailingZeroCount((uint)ratio));
                        break;
                    }
                }
                _polyphase = new PolyphaseCore(inRate, outRate, ResamplerFilter.PolyphaseLinearPhase);
                break;

            case ResamplerFilter.ClosedFormFft:
                InitClosedFormFft(inRate, outRate, out _closedForm, out _postPolyphase);
                break;

            case ResamplerFilter.FftSincM:
                InitOverlapSave(inRate, outRate, 4096, out _overlapSave, out _postPolyphase);
                break;

            case ResamplerFilter.FftSincL:
                InitOverlapSave(inRate, outRate, 16384, out _overlapSave, out _postPolyphase);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(filter));
        }
    }

    public static int ResolveTargetRate(int sourceRate, ResamplerTargetMode mode, int fixedRate, int dacMaxRate)
    {
        if (sourceRate <= 0) return sourceRate;

        switch (mode)
        {
            case ResamplerTargetMode.Off:
                return sourceRate;

            case ResamplerTargetMode.FixedRate:
                return fixedRate > 0 ? fixedRate : sourceRate;

            case ResamplerTargetMode.MaxDacRate:
            {
                if (dacMaxRate <= 0) return sourceRate;

                bool is441 = sourceRate % 11025 == 0 && sourceRate % 48000 != 0;
                bool is48 = sourceRate % 12000 == 0;

                if (is441)
                {
                    int best = HighestAtMost(Rates441, dacMaxRate);
                    if (best > 0) return best;
                }
                else if (is48)
                {
                    int best = HighestAtMost(Rates48, dacMaxRate);
                    if (best > 0) return best;
                }

                int fallback = HighestAtMost(AllStandardRates, dacMaxRate);
                return fallback > 0 ? fallback : dacMaxRate;
            }

            case ResamplerTargetMode.FamilyPowerOf2:
            {
                if (dacMaxRate <= 0) return sourceRate;

                int baseRate = sourceRate % 11025 == 0 && sourceRate % 48000 != 0
                    ? 44100
                    : sourceRate % 12000 == 0
                        ? 48000
                        : sourceRate;

                if (baseRate > dacMaxRate)
                    return Math.Min(sourceRate, dacMaxRate);

                int rate = baseRate;
                while (rate <= dacMaxRate / 2)
                    rate *= 2;

                return rate;
            }

            default:
                return sourceRate;
        }
    }

    public int EstimateOutputSamples(int inputInterleavedLength)
    {
        int inFrames = Math.Max(0, inputInterleavedLength / 2);
        if (_passthrough) return inFrames * 2;

        long baseFrames = ((long)inFrames * _outRate + _inRate - 1) / _inRate;
        long extraFrames = 64;
        if (_closedForm != null)
        {
            long cfFrames = _closedForm.MaxBlockOutFrames;
            if (_postPolyphase != null)
                cfFrames = (cfFrames * _postPolyphase.L + _postPolyphase.M - 1) / _postPolyphase.M + 4;
            extraFrames += cfFrames;
        }
        if (_overlapSave != null)
        {
            long osFrames = _overlapSave.MaxBlockOutFrames;
            if (_postPolyphase != null)
                osFrames = (osFrames * _postPolyphase.L + _postPolyphase.M - 1) / _postPolyphase.M + 4;
            extraFrames += osFrames;
        }
        if (_halfband != null) extraFrames += _halfband.Ratio;

        return (int)((baseFrames + extraFrames) * 2);
    }

    public int Process(ReadOnlySpan<double> inputInterleaved, Span<double> outputInterleaved)
    {
        int inFrames = inputInterleaved.Length / 2;
        if (inFrames <= 0) return 0;

        if (_passthrough)
        {
            int count = inFrames * 2;
            inputInterleaved[..count].CopyTo(outputInterleaved);
            return count;
        }

        if (_polyphase != null)
            return _polyphase.Process(inputInterleaved[..(inFrames * 2)], outputInterleaved);

        if (_halfband != null)
            return _halfband.Process(inputInterleaved[..(inFrames * 2)], outputInterleaved);

        if (_closedForm != null)
        {
            if (_postPolyphase == null)
                return _closedForm.Process(inputInterleaved[..(inFrames * 2)], outputInterleaved);

            int midCap = _closedForm.EstimateOutputSamples(inFrames * 2);
            EnsureScratch(midCap);
            int midSamples = _closedForm.Process(inputInterleaved[..(inFrames * 2)], _scratch);
            return midSamples > 0 ? _postPolyphase.Process(_scratch.AsSpan(0, midSamples), outputInterleaved) : 0;
        }

        if (_overlapSave != null)
        {
            if (_postPolyphase == null)
                return _overlapSave.Process(inputInterleaved[..(inFrames * 2)], outputInterleaved);

            int midCap = _overlapSave.EstimateOutputSamples(inFrames * 2);
            EnsureScratch(midCap);
            int midSamples = _overlapSave.Process(inputInterleaved[..(inFrames * 2)], _scratch);
            return midSamples > 0 ? _postPolyphase.Process(_scratch.AsSpan(0, midSamples), outputInterleaved) : 0;
        }

        return 0;
    }

    public void Reset()
    {
        _polyphase?.Reset();
        _halfband?.Reset();
        _closedForm?.Reset();
        _overlapSave?.Reset();
        _postPolyphase?.Reset();
    }

    private void EnsureScratch(int needed)
    {
        if (_scratch.Length < needed)
            _scratch = new double[needed];
    }

    private static void InitClosedFormFft(
        int inRate,
        int outRate,
        out ClosedFormFftCore closedForm,
        out PolyphaseCore? postPolyphase)
    {
        const int nIn = 512;
        if (outRate > inRate && outRate % inRate == 0 && (outRate / inRate) is int up && (up & (up - 1)) == 0 && up <= 16)
        {
            closedForm = new ClosedFormFftCore(nIn, nIn * up);
            postPolyphase = null;
            return;
        }

        if (inRate > outRate && inRate % outRate == 0 && (inRate / outRate) is int dn && (dn & (dn - 1)) == 0 && dn <= 16)
        {
            closedForm = new ClosedFormFftCore(nIn, nIn / dn);
            postPolyphase = null;
            return;
        }

        int nMid;
        int midRate;
        if (outRate > inRate)
        {
            int mult = 2;
            while (mult < 16 && inRate * mult < outRate)
                mult *= 2;
            nMid = nIn * mult;
            midRate = inRate * mult;
        }
        else
        {
            int div = 2;
            while (div < 16 && inRate / (div * 2) >= outRate)
                div *= 2;
            nMid = Math.Max(32, nIn / div);
            midRate = inRate / (nIn / nMid);
        }

        closedForm = new ClosedFormFftCore(nIn, nMid);
        postPolyphase = midRate == outRate ? null : new PolyphaseCore(midRate, outRate, ResamplerFilter.PolyphaseLinearPhase);
    }

    private static void InitOverlapSave(
        int inRate,
        int outRate,
        int taps,
        out OverlapSaveFftCore overlapSave,
        out PolyphaseCore? postPolyphase)
    {
        int g = Gcd(inRate, outRate);
        int l = outRate / g;
        int m = inRate / g;

        if (l <= 8)
        {
            overlapSave = new OverlapSaveFftCore(l, m, taps);
            postPolyphase = null;
            return;
        }

        if (outRate > inRate)
        {
            int midRate = inRate * 2;
            overlapSave = new OverlapSaveFftCore(2, 1, taps);
            postPolyphase = new PolyphaseCore(midRate, outRate, ResamplerFilter.PolyphaseLinearPhase);
        }
        else
        {
            double cutoffScale = (double)outRate / inRate;
            overlapSave = new OverlapSaveFftCore(1, 1, taps, cutoffScale);
            postPolyphase = new PolyphaseCore(inRate, outRate, ResamplerFilter.PolyphaseLinearPhase);
        }
    }

    private static int HighestAtMost(int[] sortedRates, int maxRate)
    {
        int best = 0;
        for (int i = 0; i < sortedRates.Length; i++)
        {
            if (sortedRates[i] <= maxRate)
                best = sortedRates[i];
            else
                break;
        }
        return best;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            int t = a % b;
            a = b;
            b = t;
        }
        return a;
    }

    private static int NextPowerOfTwo(int n)
    {
        int p = 1;
        while (p < n) p <<= 1;
        return p;
    }

    private static double Sinc(double x)
    {
        if (Math.Abs(x) < 1e-12) return 1.0;
        double px = Math.PI * x;
        return Math.Sin(px) / px;
    }

    private static double BesselI0(double x)
    {
        double sum = 1.0;
        double term = 1.0;
        double halfX = 0.5 * x;
        for (int k = 1; k <= 32; k++)
        {
            term *= (halfX / k) * (halfX / k);
            sum += term;
            if (term < 1e-16 * sum) break;
        }
        return sum;
    }

    private static double KaiserWindow(double u, double halfWidth, double beta)
    {
        double r = u / halfWidth;
        if (Math.Abs(r) >= 1.0) return 0.0;
        return BesselI0(beta * Math.Sqrt(1.0 - r * r)) / BesselI0(beta);
    }

    private static double BlackmanWindow(double u, double halfWidth)
    {
        double x = (u + halfWidth) / (2.0 * halfWidth);
        if (x <= 0.0 || x >= 1.0) return 0.0;
        return 0.42 - 0.5 * Math.Cos(2.0 * Math.PI * x) + 0.08 * Math.Cos(4.0 * Math.PI * x);
    }

    private static double GaussWindow(double u, double halfWidth, double sigma = 0.27)
    {
        double r = u / (sigma * halfWidth);
        return Math.Exp(-0.5 * r * r);
    }

    private static void Fft(double[] re, double[] im, bool inverse)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;

            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = (inverse ? 2.0 : -2.0) * Math.PI / len;
            double wLenRe = Math.Cos(ang);
            double wLenIm = Math.Sin(ang);
            int half = len >> 1;

            for (int i = 0; i < n; i += len)
            {
                double wRe = 1.0;
                double wIm = 0.0;
                for (int j = 0; j < half; j++)
                {
                    int uIdx = i + j;
                    int vIdx = uIdx + half;
                    double vRe = re[vIdx] * wRe - im[vIdx] * wIm;
                    double vIm = re[vIdx] * wIm + im[vIdx] * wRe;

                    re[vIdx] = re[uIdx] - vRe;
                    im[vIdx] = im[uIdx] - vIm;
                    re[uIdx] += vRe;
                    im[uIdx] += vIm;

                    double nextWRe = wRe * wLenRe - wIm * wLenIm;
                    wIm = wRe * wLenIm + wIm * wLenRe;
                    wRe = nextWRe;
                }
            }
        }

        if (inverse)
        {
            double invN = 1.0 / n;
            for (int i = 0; i < n; i++)
            {
                re[i] *= invN;
                im[i] *= invN;
            }
        }
    }

    private sealed class PolyphaseCore
    {
        private readonly int _l;
        private readonly int _m;
        private readonly int _tapsPerPhase;
        private readonly int _tablePhases;
        private readonly bool _interpolatedTable;
        private readonly double[][] _phases;
        private readonly double[] _histL;
        private readonly double[] _histR;
        private int _histPos;
        private int _phase;
        private int _neededInputFrames;

        public int L => _l;
        public int M => _m;

        public PolyphaseCore(int inRate, int outRate, ResamplerFilter filter)
        {
            int g = Gcd(inRate, outRate);
            _l = outRate / g;
            _m = inRate / g;

            _interpolatedTable = _l > MaxPolyphaseTablePhases;
            _tablePhases = _interpolatedTable ? MaxPolyphaseTablePhases : _l;
            int rows = _interpolatedTable ? _tablePhases + 1 : _tablePhases;

            double ratio = (double)outRate / inRate;
            double minRatio = Math.Min(1.0, ratio);

            if (filter == ResamplerFilter.Sinc)
            {
                _tapsPerPhase = 16;
                _phases = BuildWindowedSincTable(rows, _tablePhases, _tapsPerPhase, 0.40 * minRatio,
                    (u, hw) => BlackmanWindow(u, hw));
            }
            else if (filter == ResamplerFilter.PolyphaseLanczos)
            {
                const int a = 4;
                int rawTaps = (int)Math.Ceiling(2.0 * a / minRatio);
                _tapsPerPhase = (rawTaps + 1) & ~1;
                _phases = BuildLanczosTable(rows, _tablePhases, _tapsPerPhase, a, minRatio);
            }
            else if (filter == ResamplerFilter.PolyphaseGaussApodizing)
            {
                _tapsPerPhase = 64;
                _phases = BuildWindowedSincTable(rows, _tablePhases, _tapsPerPhase, 0.45 * minRatio,
                    (u, hw) => GaussWindow(u, hw));
            }
            else if (filter == ResamplerFilter.PolyphaseMinimumPhase)
            {
                _tapsPerPhase = 64;
                _phases = BuildMinimumPhaseTable(rows, _tablePhases, _tapsPerPhase, 0.46 * minRatio);
            }
            else
            {
                _tapsPerPhase = 64;
                _phases = BuildWindowedSincTable(rows, _tablePhases, _tapsPerPhase, 0.46 * minRatio,
                    (u, hw) => KaiserWindow(u, hw, 10.0));
            }

            _histL = new double[_tapsPerPhase];
            _histR = new double[_tapsPerPhase];
            Reset();
        }

        public void Reset()
        {
            Array.Clear(_histL);
            Array.Clear(_histR);
            _histPos = 0;
            _phase = 0;
            _neededInputFrames = 1;
        }

        public int Process(ReadOnlySpan<double> inputInterleaved, Span<double> outputInterleaved)
        {
            int inFrames = inputInterleaved.Length / 2;
            int inIdx = 0;
            int outIdx = 0;
            int taps = _tapsPerPhase;

            while (true)
            {
                while (_neededInputFrames > 0)
                {
                    if (inIdx >= inFrames)
                        return outIdx;

                    _histL[_histPos] = inputInterleaved[inIdx * 2];
                    _histR[_histPos] = inputInterleaved[inIdx * 2 + 1];
                    _histPos = (_histPos + 1) % taps;
                    inIdx++;
                    _neededInputFrames--;
                }

                while (_phase < _l)
                {
                    double sumL = 0;
                    double sumR = 0;

                    if (!_interpolatedTable)
                    {
                        double[] coeffs = _phases[_phase];
                        int idx = (_histPos - 1 + taps) % taps;
                        for (int j = 0; j < taps; j++)
                        {
                            double c = coeffs[j];
                            sumL += _histL[idx] * c;
                            sumR += _histR[idx] * c;
                            if (--idx < 0) idx = taps - 1;
                        }
                    }
                    else
                    {
                        double pos = (_phase / (double)_l) * _tablePhases;
                        int p0 = (int)pos;
                        double alpha = pos - p0;
                        double oneMinusAlpha = 1.0 - alpha;
                        double[] c0 = _phases[p0];
                        double[] c1 = _phases[p0 + 1];

                        int idx = (_histPos - 1 + taps) % taps;
                        for (int j = 0; j < taps; j++)
                        {
                            double c = oneMinusAlpha * c0[j] + alpha * c1[j];
                            sumL += _histL[idx] * c;
                            sumR += _histR[idx] * c;
                            if (--idx < 0) idx = taps - 1;
                        }
                    }

                    outputInterleaved[outIdx++] = sumL;
                    outputInterleaved[outIdx++] = sumR;
                    _phase += _m;
                }

                _neededInputFrames = _phase / _l;
                _phase %= _l;
            }
        }

        private static double[][] BuildWindowedSincTable(
            int rows,
            int tablePhases,
            int taps,
            double fcIn,
            Func<double, double, double> window)
        {
            var table = new double[rows][];
            int offset = taps / 2 - 1;
            double halfWidth = taps / 2.0;

            for (int p = 0; p < rows; p++)
            {
                double frac = p / (double)tablePhases;
                var row = new double[taps];
                double sum = 0;

                for (int j = 0; j < taps; j++)
                {
                    double u = (j - offset) + frac;
                    double v = 2.0 * fcIn * Sinc(2.0 * fcIn * u) * window(u, halfWidth);
                    row[j] = v;
                    sum += v;
                }

                if (Math.Abs(sum) > 1e-15)
                {
                    double inv = 1.0 / sum;
                    for (int j = 0; j < taps; j++)
                        row[j] *= inv;
                }

                table[p] = row;
            }

            return table;
        }

        private static double[][] BuildLanczosTable(
            int rows,
            int tablePhases,
            int taps,
            int a,
            double minRatio)
        {
            var table = new double[rows][];
            int offset = taps / 2 - 1;

            for (int p = 0; p < rows; p++)
            {
                double frac = p / (double)tablePhases;
                var row = new double[taps];
                double sum = 0;

                for (int j = 0; j < taps; j++)
                {
                    double u = ((j - offset) + frac) * minRatio;
                    double v = Math.Abs(u) < a ? minRatio * Sinc(u) * Sinc(u / a) : 0.0;
                    row[j] = v;
                    sum += v;
                }

                if (Math.Abs(sum) > 1e-15)
                {
                    double inv = 1.0 / sum;
                    for (int j = 0; j < taps; j++)
                        row[j] *= inv;
                }

                table[p] = row;
            }

            return table;
        }

        private static double[][] BuildMinimumPhaseTable(int rows, int tablePhases, int taps, double fcIn)
        {
            int nProto = tablePhases * taps;
            double halfWidth = taps / 2.0;
            double center = (nProto - 1) * 0.5;

            int nFft = NextPowerOfTwo(Math.Max(1024, nProto * 4));
            var re = new double[nFft];
            var im = new double[nFft];

            double protoSum = 0;
            for (int i = 0; i < nProto; i++)
            {
                double u = (i - center) / tablePhases;
                double v = 2.0 * fcIn * Sinc(2.0 * fcIn * u) * KaiserWindow(u, halfWidth, 10.0);
                re[i] = v;
                protoSum += v;
            }

            if (Math.Abs(protoSum) > 1e-15)
            {
                double scale = tablePhases / protoSum;
                for (int i = 0; i < nProto; i++)
                    re[i] *= scale;
            }

            Fft(re, im, inverse: false);

            for (int k = 0; k < nFft; k++)
            {
                double mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
                re[k] = Math.Log(Math.Max(mag, 1e-12));
                im[k] = 0;
            }

            Fft(re, im, inverse: true);

            int halfFft = nFft >> 1;
            for (int i = 1; i < halfFft; i++)
                re[i] *= 2.0;
            for (int i = halfFft + 1; i < nFft; i++)
                re[i] = 0.0;
            Array.Clear(im);

            Fft(re, im, inverse: false);

            for (int k = 0; k < nFft; k++)
            {
                double mag = Math.Exp(re[k]);
                double ang = im[k];
                re[k] = mag * Math.Cos(ang);
                im[k] = mag * Math.Sin(ang);
            }

            Fft(re, im, inverse: true);

            var table = new double[rows][];
            for (int p = 0; p < rows; p++)
            {
                var row = new double[taps];
                double sum = 0;
                for (int j = 0; j < taps; j++)
                {
                    int idx = j * tablePhases + p;
                    double v = idx < nProto ? re[idx] : 0.0;
                    row[j] = v;
                    sum += v;
                }

                if (Math.Abs(sum) > 1e-15)
                {
                    double inv = 1.0 / sum;
                    for (int j = 0; j < taps; j++)
                        row[j] *= inv;
                }

                table[p] = row;
            }

            return table;
        }
    }

    private sealed class HalfbandCascadeCore
    {
        private readonly HalfbandStage2x[] _stages;
        private double[] _bufA = [];
        private double[] _bufB = [];

        public int Ratio { get; }

        public HalfbandCascadeCore(int stageCount)
        {
            Ratio = 1 << stageCount;
            _stages = new HalfbandStage2x[stageCount];
            for (int i = 0; i < stageCount; i++)
                _stages[i] = new HalfbandStage2x();
        }

        public void Reset()
        {
            for (int i = 0; i < _stages.Length; i++)
                _stages[i].Reset();
        }

        public int Process(ReadOnlySpan<double> inputInterleaved, Span<double> outputInterleaved)
        {
            if (_stages.Length == 1)
                return _stages[0].Process(inputInterleaved, outputInterleaved);

            int maxSamples = inputInterleaved.Length * Ratio;
            if (_bufA.Length < maxSamples) _bufA = new double[maxSamples];
            if (_bufB.Length < maxSamples) _bufB = new double[maxSamples];

            int count = _stages[0].Process(inputInterleaved, _bufA);
            for (int s = 1; s < _stages.Length - 1; s++)
            {
                double[] src = (s & 1) == 1 ? _bufA : _bufB;
                double[] dst = (s & 1) == 1 ? _bufB : _bufA;
                count = _stages[s].Process(src.AsSpan(0, count), dst);
            }

            double[] finalSrc = ((_stages.Length - 1) & 1) == 1 ? _bufA : _bufB;
            return _stages[^1].Process(finalSrc.AsSpan(0, count), outputInterleaved);
        }

        private sealed class HalfbandStage2x
        {
            private const int HalfOddTaps = 16;
            private const int TotalOddTaps = HalfOddTaps * 2;
            private static readonly double[] OddCoeffs = BuildHalfbandOddCoeffs();

            private readonly double[] _histL = new double[TotalOddTaps];
            private readonly double[] _histR = new double[TotalOddTaps];
            private int _histPos;

            private static double[] BuildHalfbandOddCoeffs()
            {
                var c = new double[TotalOddTaps];
                double halfWidth = TotalOddTaps;
                double sum = 0;
                for (int i = 0; i < TotalOddTaps; i++)
                {
                    double d = (i - HalfOddTaps) * 2.0 + 1.0;
                    double v = Sinc(0.5 * d) * KaiserWindow(d, halfWidth, 10.0);
                    c[i] = v;
                    sum += v;
                }

                double inv = 1.0 / sum;
                for (int i = 0; i < TotalOddTaps; i++)
                    c[i] *= inv;

                return c;
            }

            public void Reset()
            {
                Array.Clear(_histL);
                Array.Clear(_histR);
                _histPos = 0;
            }

            public int Process(ReadOnlySpan<double> inputInterleaved, Span<double> outputInterleaved)
            {
                int inFrames = inputInterleaved.Length / 2;
                int outIdx = 0;

                for (int i = 0; i < inFrames; i++)
                {
                    _histL[_histPos] = inputInterleaved[i * 2];
                    _histR[_histPos] = inputInterleaved[i * 2 + 1];
                    _histPos = (_histPos + 1) % TotalOddTaps;

                    int centerIdx = (_histPos - HalfOddTaps - 1 + TotalOddTaps) % TotalOddTaps;
                    outputInterleaved[outIdx++] = _histL[centerIdx];
                    outputInterleaved[outIdx++] = _histR[centerIdx];

                    double oddL = 0;
                    double oddR = 0;
                    int idx = (_histPos - 1 + TotalOddTaps) % TotalOddTaps;
                    for (int k = 0; k < TotalOddTaps; k++)
                    {
                        double w = OddCoeffs[k];
                        oddL += _histL[idx] * w;
                        oddR += _histR[idx] * w;
                        if (--idx < 0) idx = TotalOddTaps - 1;
                    }

                    outputInterleaved[outIdx++] = oddL;
                    outputInterleaved[outIdx++] = oddR;
                }

                return outIdx;
            }
        }
    }

    private sealed class ClosedFormFftCore
    {
        private readonly int _nIn;
        private readonly int _nOut;
        private readonly int _hopIn;
        private readonly int _hopOut;
        private readonly double[] _winIn;
        private readonly double[] _winOut;
        private readonly double[] _inRingL;
        private readonly double[] _inRingR;
        private readonly double[] _olaL;
        private readonly double[] _olaR;
        private readonly double[] _reIn;
        private readonly double[] _imIn;
        private readonly double[] _reOut;
        private readonly double[] _imOut;
        private int _inFill;

        public int MaxBlockOutFrames => _hopOut;

        public ClosedFormFftCore(int nIn, int nOut)
        {
            _nIn = nIn;
            _nOut = nOut;
            _hopIn = nIn / 2;
            _hopOut = nOut / 2;

            _winIn = new double[nIn];
            for (int i = 0; i < nIn; i++)
                _winIn[i] = Math.Sqrt(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / nIn)));

            _winOut = new double[nOut];
            for (int i = 0; i < nOut; i++)
                _winOut[i] = Math.Sqrt(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / nOut)));

            _inRingL = new double[nIn];
            _inRingR = new double[nIn];
            _olaL = new double[nOut];
            _olaR = new double[nOut];
            _reIn = new double[nIn];
            _imIn = new double[nIn];
            _reOut = new double[nOut];
            _imOut = new double[nOut];
        }

        public void Reset()
        {
            Array.Clear(_inRingL);
            Array.Clear(_inRingR);
            Array.Clear(_olaL);
            Array.Clear(_olaR);
            _inFill = 0;
        }

        public int EstimateOutputSamples(int inputInterleavedLength)
        {
            int inFrames = inputInterleavedLength / 2;
            int blocks = (inFrames + _inFill) / _hopIn + 1;
            return blocks * _hopOut * 2;
        }

        public int Process(ReadOnlySpan<double> inputInterleaved, Span<double> outputInterleaved)
        {
            int inFrames = inputInterleaved.Length / 2;
            int outIdx = 0;

            for (int i = 0; i < inFrames; i++)
            {
                _inRingL[_inFill] = inputInterleaved[i * 2];
                _inRingR[_inFill] = inputInterleaved[i * 2 + 1];
                _inFill++;

                if (_inFill == _nIn)
                {
                    ProcessChannel(_inRingL, _olaL);
                    ProcessChannel(_inRingR, _olaR);

                    for (int j = 0; j < _hopOut; j++)
                    {
                        outputInterleaved[outIdx++] = _olaL[j];
                        outputInterleaved[outIdx++] = _olaR[j];
                    }

                    Array.Copy(_olaL, _hopOut, _olaL, 0, _hopOut);
                    Array.Clear(_olaL, _hopOut, _hopOut);
                    Array.Copy(_olaR, _hopOut, _olaR, 0, _hopOut);
                    Array.Clear(_olaR, _hopOut, _hopOut);

                    Array.Copy(_inRingL, _hopIn, _inRingL, 0, _hopIn);
                    Array.Copy(_inRingR, _hopIn, _inRingR, 0, _hopIn);
                    _inFill = _hopIn;
                }
            }

            return outIdx;
        }

        private void ProcessChannel(double[] inBuf, double[] olaBuf)
        {
            for (int i = 0; i < _nIn; i++)
            {
                _reIn[i] = inBuf[i] * _winIn[i];
                _imIn[i] = 0;
            }

            Fft(_reIn, _imIn, inverse: false);

            Array.Clear(_reOut);
            Array.Clear(_imOut);

            double scale = (double)_nOut / _nIn;
            int halfMin = Math.Min(_nIn, _nOut) / 2;

            for (int k = 0; k < halfMin; k++)
            {
                _reOut[k] = _reIn[k] * scale;
                _imOut[k] = _imIn[k] * scale;
            }

            if (_nOut > _nIn)
            {
                _reOut[halfMin] = 0.5 * _reIn[halfMin] * scale;
                _imOut[halfMin] = 0.5 * _imIn[halfMin] * scale;
                _reOut[_nOut - halfMin] = 0.5 * _reIn[halfMin] * scale;
                _imOut[_nOut - halfMin] = 0.5 * _imIn[halfMin] * scale;
            }

            for (int k = 1; k < halfMin; k++)
            {
                _reOut[_nOut - k] = _reIn[_nIn - k] * scale;
                _imOut[_nOut - k] = _imIn[_nIn - k] * scale;
            }

            Fft(_reOut, _imOut, inverse: true);

            for (int i = 0; i < _nOut; i++)
                olaBuf[i] += _reOut[i] * _winOut[i];
        }
    }

    private sealed class OverlapSaveFftCore
    {
        private readonly int _l;
        private readonly int _m;
        private readonly int _nTaps;
        private readonly int _nFft;
        private readonly int _overlap;
        private readonly int _valid;
        private readonly int _inBlockFrames;
        private readonly double[] _hRe;
        private readonly double[] _hIm;
        private readonly double[] _inBufL;
        private readonly double[] _inBufR;
        private readonly double[] _workRe;
        private readonly double[] _workIm;
        private int _inCount;
        private int _decimPhase;

        public int MaxBlockOutFrames => (_valid + _m - 1) / _m;

        public OverlapSaveFftCore(int l, int m, int taps, double cutoffScale = 1.0)
        {
            _l = l;
            _m = m;
            _nTaps = taps;
            _nFft = NextPowerOfTwo(taps * 2);
            _overlap = _nTaps - 1;
            _valid = _nFft - _overlap;

            _inBlockFrames = (_valid + _l - 1) / _l;
            int paddedValid = _inBlockFrames * _l;
            if (paddedValid + _overlap > _nFft)
            {
                _inBlockFrames = _valid / _l;
                _valid = _inBlockFrames * _l;
            }
            else
            {
                _valid = paddedValid;
            }

            _hRe = new double[_nFft];
            _hIm = new double[_nFft];

            double fc = 0.46 * Math.Min(1.0 / Math.Max(_l, _m), cutoffScale / _l);
            double center = (_nTaps - 1) * 0.5;
            double halfWidth = _nTaps * 0.5;
            double sum = 0;
            for (int i = 0; i < _nTaps; i++)
            {
                double u = i - center;
                double v = 2.0 * fc * Sinc(2.0 * fc * u) * KaiserWindow(u, halfWidth, 10.0);
                _hRe[i] = v;
                sum += v;
            }

            if (Math.Abs(sum) > 1e-15)
            {
                double scale = _l / sum;
                for (int i = 0; i < _nTaps; i++)
                    _hRe[i] *= scale;
            }

            Fft(_hRe, _hIm, inverse: false);

            _inBufL = new double[_nFft];
            _inBufR = new double[_nFft];
            _workRe = new double[_nFft];
            _workIm = new double[_nFft];
        }

        public void Reset()
        {
            Array.Clear(_inBufL);
            Array.Clear(_inBufR);
            _inCount = 0;
            _decimPhase = 0;
        }

        public int EstimateOutputSamples(int inputInterleavedLength)
        {
            int inFrames = inputInterleavedLength / 2;
            int blocks = (inFrames + _inCount) / _inBlockFrames + 1;
            return blocks * MaxBlockOutFrames * 2;
        }

        public int Process(ReadOnlySpan<double> inputInterleaved, Span<double> outputInterleaved)
        {
            int inFrames = inputInterleaved.Length / 2;
            int outIdx = 0;

            for (int i = 0; i < inFrames; i++)
            {
                int pos = _overlap + _inCount * _l;
                _inBufL[pos] = inputInterleaved[i * 2];
                _inBufR[pos] = inputInterleaved[i * 2 + 1];
                for (int z = 1; z < _l; z++)
                {
                    _inBufL[pos + z] = 0;
                    _inBufR[pos + z] = 0;
                }
                _inCount++;

                if (_inCount == _inBlockFrames)
                {
                    int blockStartOut = outIdx;
                    ConvolveChannel(_inBufL);
                    int decimPhaseL = _decimPhase;
                    int idxL = outIdx;
                    for (int k = decimPhaseL; k < _valid; k += _m)
                    {
                        outputInterleaved[idxL] = _workRe[_overlap + k];
                        idxL += 2;
                    }

                    ConvolveChannel(_inBufR);
                    int idxR = blockStartOut + 1;
                    int nextDecimPhase = _decimPhase;
                    for (int k = _decimPhase; k < _valid; k += _m)
                    {
                        outputInterleaved[idxR] = _workRe[_overlap + k];
                        idxR += 2;
                        nextDecimPhase = k + _m;
                    }
                    _decimPhase = nextDecimPhase - _valid;
                    outIdx = idxL;

                    int totalUpsampled = _overlap + _valid;
                    Array.Copy(_inBufL, totalUpsampled - _overlap, _inBufL, 0, _overlap);
                    Array.Copy(_inBufR, totalUpsampled - _overlap, _inBufR, 0, _overlap);
                    _inCount = 0;
                }
            }

            return outIdx;
        }

        private void ConvolveChannel(double[] inBuf)
        {
            Array.Copy(inBuf, _workRe, _nFft);
            Array.Clear(_workIm);

            Fft(_workRe, _workIm, inverse: false);

            for (int k = 0; k < _nFft; k++)
            {
                double aRe = _workRe[k];
                double aIm = _workIm[k];
                double bRe = _hRe[k];
                double bIm = _hIm[k];
                _workRe[k] = aRe * bRe - aIm * bIm;
                _workIm[k] = aRe * bIm + aIm * bRe;
            }

            Fft(_workRe, _workIm, inverse: true);
        }
    }
}
