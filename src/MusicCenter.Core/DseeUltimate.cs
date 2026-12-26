namespace MusicCenter.Core;

public sealed record DseeSelection(string DsxParamPath, string DrangeparaPath, int CutoffBand, string Codec);

public static class DseeWeightSelector
{
    public static string? FindWeightsDir(string? configured = null)
    {
        foreach (var dir in new[]
        {
            configured,
            Path.Combine(AppContext.BaseDirectory, "dsee"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "DSEE Ultimate Port", "dist", "DSEE-Ultimate-lite", "vendor"),
        })
        {
            if (!string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "dsx_param_file.bin")))
                return dir;
        }
        return null;
    }

    public static DseeSelection Resolve(string weightsDir, string? path = null, string? codec = null, int bitrateKbps = 0, int sampleRate = 48000)
    {
        var c = (codec ?? "").Trim().ToLowerInvariant();
        if (c is "" or "auto" && path != null)
        {
            c = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".aac" or ".m4a" or ".mp4" => "aac",
                ".mp3" => "mp3",
                ".opus" => "opus",
                ".ogg" => "vorbis",
                ".wma" => "wma",
                _ => "pcm",
            };
        }
        if (c is "m4a" or "mp4") c = "aac";
        if (c is "flac" or "wav" or "alac" or "aiff" or "aif" or "") c = "pcm";

        int bps = bitrateKbps * 1000;
        (string file, int band) = c switch
        {
            "aac" when bps > 0 && bps <= 80_000 => ("DrangeparaAAC64.bin", 8),
            "aac" when bps > 0 && bps <= 160_000 => ("DrangeparaAAC128.bin", 9),
            "aac" => ("DrangeparaAAC256.bin", 10),
            "mp3" when bps > 0 && bps <= 144_000 => ("DrangeparaMP3_128.bin", 9),
            "mp3" when bps > 0 && bps <= 176_000 => ("DrangeparaMP3_160.bin", 10),
            "mp3" => ("DrangeparaMP3_192.bin", 11),
            "opus" or "vorbis" or "wma" => ("DrangeparaAAC128.bin", 9),
            _ when sampleRate <= 44100 => ("DrangeparaPCM441.bin", 14),
            _ => ("DrangeparaPCM48.bin", 15),
        };

        var dsx = Path.Combine(weightsDir, "dsx_param_file.bin");
        var drx = Path.Combine(weightsDir, file);
        if (!File.Exists(drx))
        {
            var fallback = Directory.GetFiles(weightsDir, "Drangepara*.bin").FirstOrDefault();
            if (fallback != null) drx = fallback;
        }
        return new(dsx, drx, band, c);
    }
}

public sealed class DseeConfig
{
    public int InputRate { get; init; } = 48_000;
    public int OutputRate { get; init; } = 192_000;
    public int CutoffBand { get; init; } = 9;
    public bool EnableDrx { get; init; } = true;
    public bool EnableDsx { get; init; } = true;
    public float DrxStrength { get; init; } = 1.0f;
    public float DsxMix { get; init; } = 1.0f;
}

/// <summary>Clean-room DSEE Ultimate pipeline (DRX/SRDN -> DSX v2/libnn) in pure C#.</summary>
public sealed class DseeUltimatePipeline
{
    readonly DseeConfig _cfg;
    readonly DsxParamContainer _dsx;
    readonly SequentialModel _envModel;
    readonly SequentialModel? _hpModel;
    readonly DrxSrdnEngine? _drx;
    readonly float[][] _cmfb16;
    readonly float[] _interpFir;
    readonly float[][] _whiteBank;
    readonly float[][] _hrBank4;
    uint _lcgSeed = 1;

    public DseeUltimatePipeline(string dsxParamPath, string? drangeparaPath = null, DseeConfig? config = null)
    {
        _cfg = config ?? new();
        if (_cfg.OutputRate is not (48_000 or 96_000 or 192_000)) throw new ArgumentOutOfRangeException(nameof(config));
        if (_cfg.CutoffBand is < 8 or > 15) throw new ArgumentOutOfRangeException(nameof(config));
        _dsx = DsxParamContainer.Load(dsxParamPath);
        _envModel = _dsx.EnvModels[_cfg.CutoffBand - 8];
        _hpModel = _dsx.HighPowModel;
        if (_cfg.EnableDrx && drangeparaPath != null && File.Exists(drangeparaPath))
            _drx = new DrxSrdnEngine(SrdnWeights.Load(drangeparaPath), strength: _cfg.DrxStrength);
        int ratio = _cfg.OutputRate / 48_000;
        _cmfb16 = DseeFilters.Build16BandCmfbFilters(41);
        _interpFir = DseeFilters.BuildPolyphaseInterpFir(ratio);
        _whiteBank = ratio > 1 ? DseeFilters.BuildHrDecim4WhiteningBank(33) : [];
        _hrBank4 = ratio > 1 ? DseeFilters.BuildHrUpcon4BandBank(ratio) : [];
    }

    public int OutputRate => _cfg.OutputRate;

    /// <summary>Process interleaved stereo 48 kHz float32 PCM, returning interleaved stereo PCM at OutputRate.</summary>
    public float[] ProcessInterleaved48k(ReadOnlySpan<float> interleaved)
    {
        int n = interleaved.Length / 2;
        if (n == 0) return [];
        var pcm = new[] { new float[n], new float[n] };
        for (var i = 0; i < n; i++) { pcm[0][i] = interleaved[2 * i]; pcm[1][i] = interleaved[2 * i + 1]; }

        if (_drx != null) pcm = _drx.Process(pcm);
        if (_cfg.EnableDsx) pcm = RunDsxV2(pcm, n);
        else if (_cfg.OutputRate > 48_000)
        {
            int ratio = _cfg.OutputRate / 48_000;
            pcm = DseeFilters.PolyphaseUpcon(pcm, _interpFir, ratio);
        }

        int outN = pcm[0].Length;
        var outBuf = new float[outN * 2];
        for (var i = 0; i < outN; i++)
        {
            outBuf[2 * i] = Math.Clamp(pcm[0][i], -1f, 1f);
            outBuf[2 * i + 1] = Math.Clamp(pcm[1][i], -1f, 1f);
        }
        return outBuf;
    }

    float[][] RunDsxV2(float[][] pcm48, int nSamples)
    {
        int ratio = _cfg.OutputRate / 48_000;
        const int blockSize = 128;
        int padTail = (blockSize - (nSamples % blockSize)) % blockSize;
        int nPad = nSamples + padTail;
        int nBlocks = nPad / blockSize;

        var x = new[] { new float[nPad], new float[nPad] };
        Array.Copy(pcm48[0], x[0], nSamples);
        Array.Copy(pcm48[1], x[1], nSamples);

        var cmfb16 = _cmfb16;
        var subbands = DseeFilters.Conv1dSame(x, cmfb16); // [2*16][nPad]
        float floorDb = _dsx.EnvFloorDb;

        var bandDb16 = new float[2 * nBlocks * 16];
        var featsDb = Tensor3D.Allocate(2, nBlocks, 8);
        for (var ch = 0; ch < 2; ch++)
            for (var blk = 0; blk < nBlocks; blk++)
                for (var b = 0; b < 16; b++)
                {
                    var sb = subbands[ch * 16 + b];
                    double sumSq = 0;
                    int off = blk * blockSize;
                    for (var i = 0; i < blockSize; i++) sumSq += sb[off + i] * (double)sb[off + i];
                    float db = Math.Max(10f * MathF.Log10((float)(2.0 * sumSq / blockSize) + 1e-12f), floorDb);
                    bandDb16[(ch * nBlocks + blk) * 16 + b] = db;
                    if (b < 8) featsDb.Slice(ch, blk)[b] = db;
                }

        _envModel.Reset();
        var predEnv = _envModel.Process(featsDb);
        Tensor3D? predHp = null;
        if (ratio > 1 && _hpModel != null) { _hpModel.Reset(); predHp = _hpModel.Process(featsDb); }

        var xRestored = new[] { (float[])x[0].Clone(), (float[])x[1].Clone() };
        var topBandDb = new float[2 * nBlocks];
        for (var ch = 0; ch < 2; ch++)
            for (var blk = 0; blk < nBlocks; blk++)
                topBandDb[ch * nBlocks + blk] = bandDb16[(ch * nBlocks + blk) * 16 + (_cfg.CutoffBand - 1)];

        int nPred = predEnv.F;
        for (var k = 0; k < nPred; k++)
        {
            int targetB = _cfg.CutoffBand + k;
            if (targetB >= 16) break;
            int srcB = Math.Max(2, _cfg.CutoffBand - 1 - (k % Math.Max(1, _cfg.CutoffBand - 3)));
            double dfHz = (targetB - srcB) * 1500.0;
            var modIn = new[] { new float[nPad], new float[nPad] };
            for (var ch = 0; ch < 2; ch++)
            {
                var sb = subbands[ch * 16 + srcB];
                for (var i = 0; i < nPad; i++)
                    modIn[ch][i] = sb[i] * (float)(2.0 * Math.Cos(2.0 * Math.PI * dfHz * i / 48_000.0));
            }
            var excB = DseeFilters.Conv1dSame(modIn, [cmfb16[targetB]]);
            for (var ch = 0; ch < 2; ch++)
            {
                var gainBlk = new float[nBlocks];
                var eCh = excB[ch];
                var tCh = subbands[ch * 16 + targetB];
                for (var blk = 0; blk < nBlocks; blk++)
                {
                    int off = blk * blockSize;
                    double eSq = 0, cSq = 0;
                    for (var i = 0; i < blockSize; i++) { eSq += eCh[off + i] * (double)eCh[off + i]; cSq += tCh[off + i] * (double)tCh[off + i]; }
                    float excRms = MathF.Sqrt((float)(eSq / blockSize) + 1e-12f);
                    float curRms = MathF.Sqrt((float)(cSq / blockSize) + 1e-12f);
                    int envBlk = _dsx.EnvDelay > 0 && blk + _dsx.EnvDelay < nBlocks ? blk + _dsx.EnvDelay : blk;
                    float refDb = bandDb16[(ch * nBlocks + blk) * 16 + (_cfg.CutoffBand - 1)];
                    float maxAllowed = MathF.Min(0f, refDb - 2f * (k + 1));
                    float targetDb = Math.Clamp(predEnv.ReadSlice(ch, envBlk)[k], MathF.Min(floorDb, maxAllowed), maxAllowed);
                    topBandDb[ch * nBlocks + blk] = targetDb;
                    float targetRms = MathF.Sqrt(0.5f) * MathF.Pow(10f, targetDb / 20f) * _cfg.DsxMix;
                    gainBlk[blk] = MathF.Max(0f, targetRms - curRms) / (excRms + 1e-7f);
                }
                for (var i = 0; i < nPad; i++) xRestored[ch][i] += eCh[i] * InterpBlock(gainBlk, i, blockSize);
            }
        }

        var yOut = DseeFilters.PolyphaseUpcon(xRestored, _interpFir, ratio);

        if (predHp is { } hp && ratio > 1)
        {
            var whiteBank = _whiteBank;
            var wSub = DseeFilters.Conv1dSame(xRestored, whiteBank);
            const int blk12k = blockSize / 4;
            int n12k = nPad / 4;
            var (lcgL, lcgR) = DseeFilters.SonyLcgNoise(n12k, _lcgSeed);
            _lcgSeed = unchecked(_lcgSeed * 1664525u + 1013904223u) | 1u;
            var lcg = new[] { lcgL, lcgR };
            var exc12k = new[] { new float[n12k], new float[n12k] };

            for (var ch = 0; ch < 2; ch++)
            {
                var wFlat = new float[nPad];
                for (var b = 0; b < 4; b++)
                {
                    var wb = wSub[ch * 4 + b];
                    for (var blk = 0; blk < nBlocks; blk++)
                    {
                        int off = blk * blockSize;
                        double sq = 0;
                        for (var i = 0; i < blockSize; i++) sq += wb[off + i] * (double)wb[off + i];
                        float invRms = 1f / MathF.Sqrt((float)(sq / blockSize) + 1e-10f);
                        for (var i = 0; i < blockSize; i++) wFlat[off + i] += wb[off + i] * invRms * 0.25f;
                    }
                }
                for (var blk = 0; blk < nBlocks; blk++)
                {
                    float maxBaseDb = float.NegativeInfinity;
                    for (var b = 0; b < 8; b++) maxBaseDb = MathF.Max(maxBaseDb, bandDb16[(ch * nBlocks + blk) * 16 + b]);
                    float gate = maxBaseDb > -86f ? 1f : 0f;
                    int off12 = blk * blk12k;
                    double eSq = 0;
                    for (var i = 0; i < blk12k; i++)
                    {
                        float v = (0.85f * wFlat[(off12 + i) * 4] + 0.15f * lcg[ch][off12 + i]) * gate;
                        exc12k[ch][off12 + i] = v;
                        eSq += v * (double)v;
                    }
                    float invRms = 1f / MathF.Sqrt((float)(eSq / blk12k) + 1e-10f);
                    for (var i = 0; i < blk12k; i++) exc12k[ch][off12 + i] *= invRms;
                }
            }

            var hrBank4 = _hrBank4;
            int up = 4 * ratio;
            float hpOffset = _dsx.HpOffsetDb, hpFloor = _dsx.HpFloorDb;
            for (var k = 0; k < 4; k++)
            {
                var bandIn = new[] { new float[n12k], new float[n12k] };
                for (var ch = 0; ch < 2; ch++)
                {
                    var rmsBlk = new float[nBlocks];
                    for (var blk = 0; blk < nBlocks; blk++)
                    {
                        var hpSlice = hp.ReadSlice(ch, blk);
                        float uhfDb = k switch { 0 => hpSlice[1], 1 => hpSlice[2], 2 => hpSlice[2] - 7f, _ => hpSlice[2] - 16f };
                        float maxUhf = MathF.Min(-18f, topBandDb[ch * nBlocks + blk] - 5.5f * (k + 1) + 4f);
                        float targetDb = Math.Clamp(uhfDb + hpOffset, MathF.Min(hpFloor, maxUhf), maxUhf);
                        rmsBlk[blk] = MathF.Sqrt(0.5f) * MathF.Pow(10f, targetDb / 20f) * _cfg.DsxMix;
                    }
                    for (var i = 0; i < n12k; i++) bandIn[ch][i] = exc12k[ch][i] * InterpBlock(rmsBlk, i, blk12k);
                }
                var uhfOut = DseeFilters.PolyphaseUpcon(bandIn, hrBank4[k], up);
                for (var ch = 0; ch < 2; ch++)
                    for (var i = 0; i < yOut[ch].Length; i++) yOut[ch][i] += uhfOut[ch][i];
            }
        }

        int outSamples = nSamples * ratio;
        return [yOut[0][..outSamples], yOut[1][..outSamples]];
    }

    static float InterpBlock(float[] blkVals, int sampleIdx, int blockSize)
    {
        float pos = (sampleIdx + 0.5f) / blockSize - 0.5f;
        int i0 = Math.Clamp((int)MathF.Floor(pos), 0, blkVals.Length - 1);
        int i1 = Math.Min(i0 + 1, blkVals.Length - 1);
        float frac = Math.Clamp(pos - i0, 0f, 1f);
        return blkVals[i0] + (blkVals[i1] - blkVals[i0]) * frac;
    }
}
