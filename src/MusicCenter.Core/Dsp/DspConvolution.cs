using System.Buffers.Binary;

namespace MusicCenter.Core;

internal static class Fft64
{
    public static int NextPow2(int n)
    {
        if (n <= 1)
            return 1;
        int p = 1;
        while (p < n)
            p <<= 1;
        return p;
    }

    public static void Transform(Span<double> re, Span<double> im, bool inverse)
    {
        int n = re.Length;
        if (n != im.Length)
            throw new ArgumentException("Real and imaginary spans must have the same length.");
        if (n <= 0 || (n & (n - 1)) != 0)
            throw new ArgumentException("FFT length must be a positive power of 2.");
        if (n == 1)
            return;

        // Bit-reversal permutation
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

        // Iterative radix-2 Cooley-Tukey butterflies
        double sign = inverse ? 1.0 : -1.0;
        for (int len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1;
            double angle = sign * (2.0 * Math.PI / len);
            double wStepRe = Math.Cos(angle);
            double wStepIm = Math.Sin(angle);

            for (int start = 0; start < n; start += len)
            {
                double wRe = 1.0;
                double wIm = 0.0;
                for (int k = 0; k < half; k++)
                {
                    int even = start + k;
                    int odd = even + half;

                    double tRe = wRe * re[odd] - wIm * im[odd];
                    double tIm = wRe * im[odd] + wIm * re[odd];

                    re[odd] = re[even] - tRe;
                    im[odd] = im[even] - tIm;
                    re[even] += tRe;
                    im[even] += tIm;

                    double nextRe = wRe * wStepRe - wIm * wStepIm;
                    wIm = wRe * wStepIm + wIm * wStepRe;
                    wRe = nextRe;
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
}

/// <summary>
/// 64-bit floating-point Partitioned Overlap-Save FFT convolution engine
/// supporting Stereo (L-&gt;L, R-&gt;R) and full 2x2 Matrix (LL, RL, LR, RR) impulse responses.
/// </summary>
public sealed class FirConvolutionEngine
{
    public const int BlockSize = 1024;
    public const int FftSize = BlockSize * 2; // 2048
    public const int MaxTaps = 262_144;

    private readonly object _lock = new();

    private bool _enabled = true;
    private double _gainDb;
    private string _irPath = string.Empty;
    private int _irTaps;
    private int _irSampleRate;
    private int _playbackSampleRate;
    private bool _isMatrix;

    // Raw (unresampled) IRs
    private double[] _rawLL = [];
    private double[] _rawRL = [];
    private double[] _rawLR = [];
    private double[] _rawRR = [];

    // Partitioned FFT spectra: [partition][fftBin]
    private int _partitionCount;
    private double[][] _hReLL = [];
    private double[][] _hImLL = [];
    private double[][] _hReRL = [];
    private double[][] _hImRL = [];
    private double[][] _hReLR = [];
    private double[][] _hImLR = [];
    private double[][] _hReRR = [];
    private double[][] _hImRR = [];

    // Frequency delay lines
    private double[][] _fdlReL = [];
    private double[][] _fdlImL = [];
    private double[][] _fdlReR = [];
    private double[][] _fdlImR = [];
    private int _fdlIndex;

    // Overlap-save time-domain history & partial-block buffers
    private readonly double[] _prevL = new double[BlockSize];
    private readonly double[] _prevR = new double[BlockSize];
    private readonly double[] _currL = new double[BlockSize];
    private readonly double[] _currR = new double[BlockSize];
    private int _blockPos;

    // Scratch FFT buffers
    private readonly double[] _fftReL = new double[FftSize];
    private readonly double[] _fftImL = new double[FftSize];
    private readonly double[] _fftReR = new double[FftSize];
    private readonly double[] _fftImR = new double[FftSize];
    private readonly double[] _accReL = new double[FftSize];
    private readonly double[] _accImL = new double[FftSize];
    private readonly double[] _accReR = new double[FftSize];
    private readonly double[] _accImR = new double[FftSize];

    public bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set => Volatile.Write(ref _enabled, value);
    }

    public double GainDb
    {
        get => Volatile.Read(ref _gainDb);
        set => Volatile.Write(ref _gainDb, Math.Clamp(value, -24.0, 12.0));
    }

    public string IrPath
    {
        get { lock (_lock) return _irPath; }
    }

    public int IrTaps
    {
        get { lock (_lock) return _irTaps; }
    }

    public int IrSampleRate
    {
        get { lock (_lock) return _irSampleRate; }
    }

    public bool IsMatrix
    {
        get { lock (_lock) return _isMatrix; }
    }

    public void Configure(int sampleRate)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        lock (_lock)
        {
            if (_playbackSampleRate == sampleRate)
                return;

            _playbackSampleRate = sampleRate;
            if (_rawLL.Length > 0 || _rawRR.Length > 0 || _rawRL.Length > 0 || _rawLR.Length > 0)
            {
                RebuildPartitionsLocked();
                ResetStateLocked();
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
            ResetStateLocked();
    }

    public void LoadImpulse(ReadOnlySpan<double> left, ReadOnlySpan<double> right, int irRate)
    {
        if (irRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(irRate));

        lock (_lock)
        {
            _irPath = string.Empty;
            _irSampleRate = irRate;
            _isMatrix = false;
            _rawLL = TruncateCopy(left);
            _rawRR = TruncateCopy(right);
            _rawRL = [];
            _rawLR = [];

            RebuildPartitionsLocked();
            ResetStateLocked();
        }
    }

    public void LoadMatrixImpulse(
        ReadOnlySpan<double> ll,
        ReadOnlySpan<double> rl,
        ReadOnlySpan<double> lr,
        ReadOnlySpan<double> rr,
        int irRate)
    {
        if (irRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(irRate));

        lock (_lock)
        {
            _irPath = string.Empty;
            _irSampleRate = irRate;
            _isMatrix = true;
            _rawLL = TruncateCopy(ll);
            _rawRL = TruncateCopy(rl);
            _rawLR = TruncateCopy(lr);
            _rawRR = TruncateCopy(rr);

            RebuildPartitionsLocked();
            ResetStateLocked();
        }
    }

    public void LoadWav(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path must not be empty.", nameof(path));

        string fullPath = Path.GetFullPath(path);
        if (Path.GetExtension(fullPath).Equals(".cfg", StringComparison.OrdinalIgnoreCase))
        {
            LoadCfg(fullPath);
            return;
        }

        (double[][] channels, int sampleRate) = ReadWavFile(fullPath);
        if (channels.Length == 0)
            throw new InvalidDataException($"WAV file contains no audio channels: {fullPath}");

        lock (_lock)
        {
            _irPath = fullPath;
            _irSampleRate = sampleRate;

            if (channels.Length == 1)
            {
                _isMatrix = false;
                _rawLL = TruncateCopy(channels[0]);
                _rawRR = TruncateCopy(channels[0]);
                _rawRL = [];
                _rawLR = [];
            }
            else if (channels.Length == 2 || channels.Length == 3)
            {
                _isMatrix = false;
                _rawLL = TruncateCopy(channels[0]);
                _rawRR = TruncateCopy(channels[1]);
                _rawRL = [];
                _rawLR = [];
            }
            else
            {
                _isMatrix = true;
                _rawLL = TruncateCopy(channels[0]);
                _rawRL = TruncateCopy(channels[1]);
                _rawLR = TruncateCopy(channels[2]);
                _rawRR = TruncateCopy(channels[3]);
            }

            RebuildPartitionsLocked();
            ResetStateLocked();
        }
    }

    public void Process(Span<double> interleaved)
    {
        if (interleaved.IsEmpty || !Volatile.Read(ref _enabled))
            return;

        int totalFrames = interleaved.Length / 2;
        if (totalFrames <= 0)
            return;

        double gain = Math.Pow(10.0, Volatile.Read(ref _gainDb) / 20.0);

        lock (_lock)
        {
            if (_partitionCount == 0)
                return;

            int frameOffset = 0;
            while (frameOffset < totalFrames)
            {
                int space = BlockSize - _blockPos;
                int chunk = Math.Min(space, totalFrames - frameOffset);

                for (int i = 0; i < chunk; i++)
                {
                    int srcIdx = (frameOffset + i) * 2;
                    _currL[_blockPos + i] = interleaved[srcIdx];
                    _currR[_blockPos + i] = interleaved[srcIdx + 1];
                }

                int startInBlock = _blockPos;
                int endInBlock = _blockPos + chunk;
                bool fullBlock = endInBlock == BlockSize;

                // Zero-pad any uncommitted tail so causal output for [startInBlock..endInBlock) is exact
                if (!fullBlock)
                {
                    Array.Clear(_currL, endInBlock, BlockSize - endInBlock);
                    Array.Clear(_currR, endInBlock, BlockSize - endInBlock);
                }

                ConvolveCurrentBlockLocked(commitToFdl: fullBlock);

                for (int i = 0; i < chunk; i++)
                {
                    int dstIdx = (frameOffset + i) * 2;
                    int outPos = BlockSize + startInBlock + i;
                    interleaved[dstIdx] = _accReL[outPos] * gain;
                    interleaved[dstIdx + 1] = _accReR[outPos] * gain;
                }

                if (fullBlock)
                {
                    Array.Copy(_currL, 0, _prevL, 0, BlockSize);
                    Array.Copy(_currR, 0, _prevR, 0, BlockSize);
                    _blockPos = 0;
                }
                else
                {
                    _blockPos = endInBlock;
                }

                frameOffset += chunk;
            }
        }
    }

    private void ConvolveCurrentBlockLocked(bool commitToFdl)
    {
        Array.Copy(_prevL, 0, _fftReL, 0, BlockSize);
        Array.Copy(_currL, 0, _fftReL, BlockSize, BlockSize);
        Array.Clear(_fftImL, 0, FftSize);

        Array.Copy(_prevR, 0, _fftReR, 0, BlockSize);
        Array.Copy(_currR, 0, _fftReR, BlockSize, BlockSize);
        Array.Clear(_fftImR, 0, FftSize);

        Fft64.Transform(_fftReL, _fftImL, inverse: false);
        Fft64.Transform(_fftReR, _fftImR, inverse: false);

        if (commitToFdl)
        {
            Array.Copy(_fftReL, _fdlReL[_fdlIndex], FftSize);
            Array.Copy(_fftImL, _fdlImL[_fdlIndex], FftSize);
            Array.Copy(_fftReR, _fdlReR[_fdlIndex], FftSize);
            Array.Copy(_fftImR, _fdlImR[_fdlIndex], FftSize);
        }

        Array.Clear(_accReL, 0, FftSize);
        Array.Clear(_accImL, 0, FftSize);
        Array.Clear(_accReR, 0, FftSize);
        Array.Clear(_accImR, 0, FftSize);

        int pCount = _partitionCount;
        bool matrix = _isMatrix;

        for (int p = 0; p < pCount; p++)
        {
            double[] xReL;
            double[] xImL;
            double[] xReR;
            double[] xImR;

            if (p == 0 && !commitToFdl)
            {
                xReL = _fftReL;
                xImL = _fftImL;
                xReR = _fftReR;
                xImR = _fftImR;
            }
            else
            {
                // When !commitToFdl, _fdlIndex points to the slot where the current block will go,
                // so partition p >= 1 looks back p slots from _fdlIndex.
                // When commitToFdl, _fdlIndex already holds p == 0, so p looks back p slots as well.
                int idx = (_fdlIndex - p + pCount) % pCount;
                xReL = _fdlReL[idx];
                xImL = _fdlImL[idx];
                xReR = _fdlReR[idx];
                xImR = _fdlImR[idx];
            }

            double[] hReLL = _hReLL[p];
            double[] hImLL = _hImLL[p];
            double[] hReRR = _hReRR[p];
            double[] hImRR = _hImRR[p];

            if (!matrix)
            {
                for (int k = 0; k < FftSize; k++)
                {
                    _accReL[k] += xReL[k] * hReLL[k] - xImL[k] * hImLL[k];
                    _accImL[k] += xReL[k] * hImLL[k] + xImL[k] * hReLL[k];
                    _accReR[k] += xReR[k] * hReRR[k] - xImR[k] * hImRR[k];
                    _accImR[k] += xReR[k] * hImRR[k] + xImR[k] * hReRR[k];
                }
            }
            else
            {
                double[] hReRL = _hReRL[p];
                double[] hImRL = _hImRL[p];
                double[] hReLR = _hReLR[p];
                double[] hImLR = _hImLR[p];

                for (int k = 0; k < FftSize; k++)
                {
                    _accReL[k] += (xReL[k] * hReLL[k] - xImL[k] * hImLL[k])
                                + (xReR[k] * hReRL[k] - xImR[k] * hImRL[k]);
                    _accImL[k] += (xReL[k] * hImLL[k] + xImL[k] * hReLL[k])
                                + (xReR[k] * hImRL[k] + xImR[k] * hReRL[k]);

                    _accReR[k] += (xReL[k] * hReLR[k] - xImL[k] * hImLR[k])
                                + (xReR[k] * hReRR[k] - xImR[k] * hImRR[k]);
                    _accImR[k] += (xReL[k] * hImLR[k] + xImL[k] * hReLR[k])
                                + (xReR[k] * hImRR[k] + xImR[k] * hReRR[k]);
                }
            }
        }

        Fft64.Transform(_accReL, _accImL, inverse: true);
        Fft64.Transform(_accReR, _accImR, inverse: true);

        if (commitToFdl)
            _fdlIndex = (_fdlIndex + 1) % pCount;
    }

    private void ResetStateLocked()
    {
        Array.Clear(_prevL);
        Array.Clear(_prevR);
        Array.Clear(_currL);
        Array.Clear(_currR);
        _blockPos = 0;
        _fdlIndex = 0;

        for (int p = 0; p < _fdlReL.Length; p++)
        {
            Array.Clear(_fdlReL[p]);
            Array.Clear(_fdlImL[p]);
            Array.Clear(_fdlReR[p]);
            Array.Clear(_fdlImR[p]);
        }
    }

    private void RebuildPartitionsLocked()
    {
        int targetRate = _playbackSampleRate > 0 ? _playbackSampleRate : _irSampleRate;
        bool needResample = _irSampleRate > 0 && targetRate > 0 && _irSampleRate != targetRate;

        double[] ll = needResample ? ResampleSinc(_rawLL, _irSampleRate, targetRate) : _rawLL;
        double[] rr = needResample ? ResampleSinc(_rawRR, _irSampleRate, targetRate) : _rawRR;
        double[] rl = _isMatrix ? (needResample ? ResampleSinc(_rawRL, _irSampleRate, targetRate) : _rawRL) : [];
        double[] lr = _isMatrix ? (needResample ? ResampleSinc(_rawLR, _irSampleRate, targetRate) : _rawLR) : [];

        int maxLen = Math.Max(ll.Length, rr.Length);
        if (_isMatrix)
            maxLen = Math.Max(maxLen, Math.Max(rl.Length, lr.Length));

        maxLen = Math.Min(maxLen, MaxTaps);
        _irTaps = maxLen;

        if (maxLen == 0)
        {
            _partitionCount = 0;
            _hReLL = _hImLL = _hReRL = _hImRL = _hReLR = _hImLR = _hReRR = _hImRR = [];
            _fdlReL = _fdlImL = _fdlReR = _fdlImR = [];
            return;
        }

        int pCount = (maxLen + BlockSize - 1) / BlockSize;
        _partitionCount = pCount;

        (_hReLL, _hImLL) = BuildChannelPartitions(ll, pCount);
        (_hReRR, _hImRR) = BuildChannelPartitions(rr, pCount);

        if (_isMatrix)
        {
            (_hReRL, _hImRL) = BuildChannelPartitions(rl, pCount);
            (_hReLR, _hImLR) = BuildChannelPartitions(lr, pCount);
        }
        else
        {
            _hReRL = _hImRL = _hReLR = _hImLR = [];
        }

        _fdlReL = new double[pCount][];
        _fdlImL = new double[pCount][];
        _fdlReR = new double[pCount][];
        _fdlImR = new double[pCount][];
        for (int p = 0; p < pCount; p++)
        {
            _fdlReL[p] = new double[FftSize];
            _fdlImL[p] = new double[FftSize];
            _fdlReR[p] = new double[FftSize];
            _fdlImR[p] = new double[FftSize];
        }
    }

    private static (double[][] Re, double[][] Im) BuildChannelPartitions(double[] ir, int partitionCount)
    {
        var re = new double[partitionCount][];
        var im = new double[partitionCount][];

        for (int p = 0; p < partitionCount; p++)
        {
            var pRe = new double[FftSize];
            var pIm = new double[FftSize];
            int offset = p * BlockSize;
            int count = Math.Min(BlockSize, Math.Max(0, ir.Length - offset));
            if (count > 0)
                Array.Copy(ir, offset, pRe, 0, count);

            Fft64.Transform(pRe, pIm, inverse: false);
            re[p] = pRe;
            im[p] = pIm;
        }

        return (re, im);
    }

    private static double[] TruncateCopy(ReadOnlySpan<double> src)
    {
        int len = Math.Min(src.Length, MaxTaps);
        return len == 0 ? [] : src[..len].ToArray();
    }

    private static double[] ResampleSinc(double[] src, int srcRate, int dstRate)
    {
        if (src.Length == 0 || srcRate == dstRate)
            return src;

        double ratio = (double)dstRate / srcRate;
        int dstLen = Math.Clamp((int)Math.Round(src.Length * ratio), 1, MaxTaps);
        var dst = new double[dstLen];

        const int halfWidth = 32;
        double cutoff = Math.Min(1.0, ratio);
        double invRatio = 1.0 / ratio;

        for (int i = 0; i < dstLen; i++)
        {
            double t = i * invRatio;
            int center = (int)Math.Floor(t);
            int jStart = Math.Max(0, center - halfWidth + 1);
            int jEnd = Math.Min(src.Length - 1, center + halfWidth);

            double sum = 0.0;
            for (int j = jStart; j <= jEnd; j++)
            {
                double x = t - j;
                double ax = Math.Abs(x);
                if (ax >= halfWidth)
                    continue;

                double sinc = ax < 1e-12 ? cutoff : Math.Sin(Math.PI * cutoff * x) / (Math.PI * x);
                // Blackman-Harris window over [-halfWidth, +halfWidth]
                double u = (x + halfWidth) / (2.0 * halfWidth);
                double win = 0.35875
                           - 0.48829 * Math.Cos(2.0 * Math.PI * u)
                           + 0.14128 * Math.Cos(4.0 * Math.PI * u)
                           - 0.01168 * Math.Cos(6.0 * Math.PI * u);

                sum += src[j] * sinc * win;
            }

            dst[i] = sum * invRatio;
        }

        return dst;
    }

    private void LoadCfg(string cfgPath)
    {
        string dir = Path.GetDirectoryName(cfgPath) ?? string.Empty;
        string[] lines = File.ReadAllLines(cfgPath);

        string? llPath = null, rlPath = null, lrPath = null, rrPath = null;
        var positional = new List<string>(4);
        bool hasKeyValue = false;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            int eq = line.IndexOf('=');
            if (eq > 0)
            {
                string key = line[..eq].Trim().ToUpperInvariant();
                string val = line[(eq + 1)..].Trim().Trim('"');
                if (key is "LL" or "RL" or "LR" or "RR")
                {
                    hasKeyValue = true;
                    string resolved = Path.IsPathRooted(val) ? val : Path.GetFullPath(Path.Combine(dir, val));
                    switch (key)
                    {
                        case "LL": llPath = resolved; break;
                        case "RL": rlPath = resolved; break;
                        case "LR": lrPath = resolved; break;
                        case "RR": rrPath = resolved; break;
                    }
                    continue;
                }
            }

            string trimmed = line.Trim('"');
            positional.Add(Path.IsPathRooted(trimmed) ? trimmed : Path.GetFullPath(Path.Combine(dir, trimmed)));
        }

        if (hasKeyValue)
        {
            (double[] ll, int rLL) = llPath != null ? ReadFirstChannel(llPath) : ([], 0);
            (double[] rl, int rRL) = rlPath != null ? ReadFirstChannel(rlPath) : ([], 0);
            (double[] lr, int rLR) = lrPath != null ? ReadFirstChannel(lrPath) : ([], 0);
            (double[] rr, int rRR) = rrPath != null ? ReadFirstChannel(rrPath) : ([], 0);
            int rate = rLL > 0 ? rLL : rRR > 0 ? rRR : rRL > 0 ? rRL : rLR;
            if (rate <= 0)
                throw new InvalidDataException($"Config file contains no valid WAV references: {cfgPath}");

            lock (_lock)
            {
                _irPath = cfgPath;
                _irSampleRate = rate;
                _isMatrix = true;
                _rawLL = TruncateCopy(ll);
                _rawRL = TruncateCopy(rl);
                _rawLR = TruncateCopy(lr);
                _rawRR = TruncateCopy(rr);
                RebuildPartitionsLocked();
                ResetStateLocked();
            }
            return;
        }

        if (positional.Count == 0)
            throw new InvalidDataException($"Config file contains no WAV paths: {cfgPath}");

        if (positional.Count == 1)
        {
            (double[][] ch, int rate) = ReadWavFile(positional[0]);
            lock (_lock)
            {
                _irPath = cfgPath;
                _irSampleRate = rate;
                _isMatrix = ch.Length >= 4;
                _rawLL = TruncateCopy(ch[0]);
                _rawRR = TruncateCopy(ch.Length >= 4 ? ch[3] : ch.Length >= 2 ? ch[1] : ch[0]);
                _rawRL = ch.Length >= 4 ? TruncateCopy(ch[1]) : [];
                _rawLR = ch.Length >= 4 ? TruncateCopy(ch[2]) : [];
                RebuildPartitionsLocked();
                ResetStateLocked();
            }
        }
        else if (positional.Count is 2 or 3)
        {
            (double[] l, int rateL) = ReadFirstChannel(positional[0]);
            (double[] r, int _) = ReadFirstChannel(positional[1]);
            lock (_lock)
            {
                _irPath = cfgPath;
                _irSampleRate = rateL;
                _isMatrix = false;
                _rawLL = TruncateCopy(l);
                _rawRR = TruncateCopy(r);
                _rawRL = [];
                _rawLR = [];
                RebuildPartitionsLocked();
                ResetStateLocked();
            }
        }
        else
        {
            (double[] ll, int rate) = ReadFirstChannel(positional[0]);
            (double[] rl, _) = ReadFirstChannel(positional[1]);
            (double[] lr, _) = ReadFirstChannel(positional[2]);
            (double[] rr, _) = ReadFirstChannel(positional[3]);
            lock (_lock)
            {
                _irPath = cfgPath;
                _irSampleRate = rate;
                _isMatrix = true;
                _rawLL = TruncateCopy(ll);
                _rawRL = TruncateCopy(rl);
                _rawLR = TruncateCopy(lr);
                _rawRR = TruncateCopy(rr);
                RebuildPartitionsLocked();
                ResetStateLocked();
            }
        }
    }

    private static (double[] Samples, int SampleRate) ReadFirstChannel(string wavPath)
    {
        (double[][] channels, int rate) = ReadWavFile(wavPath);
        if (channels.Length == 0)
            throw new InvalidDataException($"WAV file has no channels: {wavPath}");
        return (channels[0], rate);
    }

    private static (double[][] Channels, int SampleRate) ReadWavFile(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 ||
            bytes[0] != 'R' || bytes[1] != 'I' || bytes[2] != 'F' || bytes[3] != 'F' ||
            bytes[8] != 'W' || bytes[9] != 'A' || bytes[10] != 'V' || bytes[11] != 'E')
        {
            throw new InvalidDataException($"Not a valid RIFF WAVE file: {path}");
        }

        ushort audioFormat = 0;
        ushort channels = 0;
        int sampleRate = 0;
        ushort bitsPerSample = 0;
        bool hasFmt = false;

        int dataOffset = 0;
        int dataSize = 0;
        bool hasData = false;

        int pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            uint chunkId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos, 4));
            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            pos += 8;
            if (chunkSize < 0 || pos + chunkSize > bytes.Length)
                break;

            // "fmt " = 0x20746D66
            if (chunkId == 0x20746D66 && chunkSize >= 16)
            {
                audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos + 14, 2));

                if (audioFormat == 0xFFFE && chunkSize >= 40)
                    audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos + 24, 2));

                hasFmt = true;
            }
            // "data" = 0x61746164
            else if (chunkId == 0x61746164)
            {
                dataOffset = pos;
                dataSize = chunkSize;
                hasData = true;
            }

            pos += chunkSize + (chunkSize & 1);
        }

        if (!hasFmt || !hasData || channels == 0 || sampleRate <= 0)
            throw new InvalidDataException($"Missing required WAV fmt/data chunks: {path}");

        int bytesPerSample = bitsPerSample / 8;
        int frameBytes = channels * bytesPerSample;
        if (bytesPerSample == 0 || frameBytes == 0)
            throw new InvalidDataException($"Unsupported WAV bit depth ({bitsPerSample}): {path}");

        int frameCount = Math.Min(dataSize / frameBytes, MaxTaps);
        var result = new double[channels][];
        for (int c = 0; c < channels; c++)
            result[c] = new double[frameCount];

        ReadOnlySpan<byte> data = bytes.AsSpan(dataOffset, frameCount * frameBytes);

        if (audioFormat == 1 && bitsPerSample == 16)
        {
            const double scale = 1.0 / 32768.0;
            int idx = 0;
            for (int f = 0; f < frameCount; f++)
            {
                for (int c = 0; c < channels; c++, idx += 2)
                    result[c][f] = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(idx, 2)) * scale;
            }
        }
        else if (audioFormat == 1 && bitsPerSample == 24)
        {
            const double scale = 1.0 / 8388608.0;
            int idx = 0;
            for (int f = 0; f < frameCount; f++)
            {
                for (int c = 0; c < channels; c++, idx += 3)
                {
                    int raw = data[idx] | (data[idx + 1] << 8) | (data[idx + 2] << 16);
                    if ((raw & 0x800000) != 0)
                        raw |= unchecked((int)0xFF000000);
                    result[c][f] = raw * scale;
                }
            }
        }
        else if (audioFormat == 1 && bitsPerSample == 32)
        {
            const double scale = 1.0 / 2147483648.0;
            int idx = 0;
            for (int f = 0; f < frameCount; f++)
            {
                for (int c = 0; c < channels; c++, idx += 4)
                    result[c][f] = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(idx, 4)) * scale;
            }
        }
        else if (audioFormat == 3 && bitsPerSample == 32)
        {
            int idx = 0;
            for (int f = 0; f < frameCount; f++)
            {
                for (int c = 0; c < channels; c++, idx += 4)
                    result[c][f] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(idx, 4));
            }
        }
        else if (audioFormat == 3 && bitsPerSample == 64)
        {
            int idx = 0;
            for (int f = 0; f < frameCount; f++)
            {
                for (int c = 0; c < channels; c++, idx += 8)
                    result[c][f] = BinaryPrimitives.ReadDoubleLittleEndian(data.Slice(idx, 8));
            }
        }
        else
        {
            throw new NotSupportedException(
                $"Unsupported WAV format tag {audioFormat} with {bitsPerSample} bits per sample: {path}");
        }

        return (result, sampleRate);
    }
}
