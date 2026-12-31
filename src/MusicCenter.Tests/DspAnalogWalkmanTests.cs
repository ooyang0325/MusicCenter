using System.Numerics;
using MusicCenter.Core;
using Xunit;

namespace MusicCenter.Tests;

public sealed class DspAnalogWalkmanTests
{
    static (double GainDb, double PhaseDeg) MeasureSteadyState(
        Action<double[]> process, int fs, double freq,
        double ampL, double ampR, bool measureRight = false)
    {
        // Settle for at least 1.5s (more for 5 Hz) and measure over an exact integer number of cycles.
        int cyclesPerSec = Math.Max(1, (int)Math.Round(freq));
        int settleFrames = freq <= 10 ? fs * 3 : fs;
        int measureFrames = fs; // 1.0s = exact integer cycles for 5, 10, 20, 50, 70, 100, 120, 175, 342, 632, 1000 Hz
        int totalFrames = settleFrames + measureFrames;
        var buf = new double[totalFrames * 2];
        double w = 2.0 * Math.PI * freq / fs;
        for (int n = 0; n < totalFrames; n++)
        {
            double s = Math.Sin(w * n);
            buf[n * 2] = ampL * s;
            buf[n * 2 + 1] = ampR * s;
        }

        process(buf);

        // Project onto reference sin(w*n) and cos(w*n):
        // y(n) = A * sin(w*n + phi) = A*cos(phi)*sin(w*n) + A*sin(phi)*cos(w*n)
        double sumSin = 0, sumCos = 0;
        int ch = measureRight ? 1 : 0;
        for (int n = settleFrames; n < totalFrames; n++)
        {
            double y = buf[n * 2 + ch];
            sumSin += y * Math.Sin(w * n);
            sumCos += y * Math.Cos(w * n);
        }
        double aCosPhi = 2.0 * sumSin / measureFrames;
        double aSinPhi = 2.0 * sumCos / measureFrames;
        double mag = Math.Sqrt(aCosPhi * aCosPhi + aSinPhi * aSinPhi);
        double refAmp = measureRight ? (ampR != 0 ? Math.Abs(ampR) : Math.Abs(ampL)) : Math.Abs(ampL);
        double gainDb = 20.0 * Math.Log10(Math.Max(mag / refAmp, 1e-15));
        double phaseDeg = Math.Atan2(aSinPhi, aCosPhi) * (180.0 / Math.PI);
        return (gainDb, phaseDeg);
    }

    // -----------------------------------------------------------------------
    // T1: Module 1 (DC Phase Linearizer), Independent mode
    // -----------------------------------------------------------------------
    [Theory]
    [InlineData(DcPhaseLinearizerMode.ALow,  +0.15, +21.1, +0.58, +10.0, +0.59,  +3.6, +0.30, -0.3, +0.10, -0.6, 0.00, -0.1)]
    [InlineData(DcPhaseLinearizerMode.AMid,  -1.35, +37.9, +0.11, +20.5, +0.46,  +9.1, +0.28, +2.0, +0.10, +0.5, 0.00,  0.0)]
    [InlineData(DcPhaseLinearizerMode.AHigh, -4.71, +57.3, -1.39, +37.3, -0.01, +19.6, +0.19, +6.5, +0.08, +2.8, 0.00, +0.3)]
    [InlineData(DcPhaseLinearizerMode.BLow,  +0.15, +21.2, +0.60, +10.2, +0.64,  +3.8, +0.38, -0.4, +0.15, -0.9, 0.00, -0.1)]
    [InlineData(DcPhaseLinearizerMode.BMid,  -1.35, +38.1, +0.13, +20.7, +0.52,  +9.4, +0.36, +1.9, +0.15, +0.2, 0.00,  0.0)]
    [InlineData(DcPhaseLinearizerMode.BHigh, -4.71, +57.4, -1.37, +37.6, +0.04, +19.9, +0.28, +6.4, +0.13, +2.5, 0.00, +0.2)]
    public void T1_DcPhase_Independent_MatchesSpecTable(
        DcPhaseLinearizerMode mode,
        double g5, double p5, double g10, double p10, double g20, double p20,
        double g50, double p50, double g100, double p100, double g1k, double p1k)
    {
        const int fs = 48000;
        var cases = new (double f, double g, double p)[]
        {
            (5, g5, p5), (10, g10, p10), (20, g20, p20),
            (50, g50, p50), (100, g100, p100), (1000, g1k, p1k),
        };

        foreach (var (f, expG, expP) in cases)
        {
            var lps = new DcPhaseLinearizer();
            lps.Set(mode, DcPhaseChannelMode.Independent);
            lps.Configure(fs);
            var (g, p) = MeasureSteadyState(buf => lps.Process(buf), fs, f, 0.5, 0.5);
            Assert.InRange(g, expG - 0.05, expG + 0.05);
            Assert.InRange(p, expP - 0.5, expP + 0.5);
        }
    }

    [Fact]
    public void T1_DcPhase_Independent_Isolation_DcBlocking_And_OtherSampleRates()
    {
        // Left-only signal -> Right output is exact 0
        var lps = new DcPhaseLinearizer();
        lps.Set(DcPhaseLinearizerMode.AMid, DcPhaseChannelMode.Independent);
        lps.Configure(48000);
        var buf = new double[4096 * 2];
        for (int n = 0; n < 4096; n++) buf[n * 2] = 0.5 * Math.Sin(2 * Math.PI * 50 * n / 48000.0);
        lps.Process(buf);
        for (int n = 0; n < 4096; n++) Assert.Equal(0.0, buf[n * 2 + 1]);

        // DC 0.25 on both channels settles to < 1e-5
        lps.Reset();
        var dc = new double[48000 * 2];
        for (int sec = 0; sec < 3; sec++)
        {
            Array.Fill(dc, 0.25);
            lps.Process(dc);
        }
        Assert.True(Math.Abs(dc[^2]) < 1e-5, $"Left DC residual {dc[^2]}");
        Assert.True(Math.Abs(dc[^1]) < 1e-5, $"Right DC residual {dc[^1]}");

        // Other sample rates (32, 44.1, 88.2, 96, 176.4, 192 kHz) match A-Mid at 20 Hz within tolerance
        foreach (int fs in new[] { 32000, 44100, 88200, 96000, 176400, 192000 })
        {
            var r = new DcPhaseLinearizer();
            r.Set(DcPhaseLinearizerMode.AMid, DcPhaseChannelMode.Independent);
            r.Configure(fs);
            var (g, p) = MeasureSteadyState(b => r.Process(b), fs, 20.0, 0.5, 0.5);
            Assert.InRange(g, +0.46 - 0.05, +0.46 + 0.05);
            Assert.InRange(p, +9.1 - 0.5, +9.1 + 0.5);
        }
    }

    // -----------------------------------------------------------------------
    // T2: Module 1 (DC Phase Linearizer), Joint mode, A-Mid
    // -----------------------------------------------------------------------
    [Fact]
    public void T2_DcPhase_Joint_AMid_MatchesSpecTableAndDcSplit()
    {
        const int fs = 48000;
        var inPhase = new (double f, double g, double p)[]
        {
            (5, -4.70, +57.6), (10, -1.35, +37.9), (20, +0.11, +20.5),
            (50, +0.46, +6.7), (100, +0.28, +2.0), (1000, 0.00, 0.0),
        };
        foreach (var (f, expG, expP) in inPhase)
        {
            var lps = new DcPhaseLinearizer();
            lps.Set(DcPhaseLinearizerMode.AMid, DcPhaseChannelMode.Joint);
            lps.Configure(fs);
            var (g, p) = MeasureSteadyState(b => lps.Process(b), fs, f, 0.5, 0.5);
            Assert.InRange(g, expG - 0.05, expG + 0.05);
            Assert.InRange(p, expP - 0.5, expP + 0.5);
        }

        var leftOnly = new (double f, double gL, double gR)[]
        {
            (5, -3.09, -7.5), (10, -1.13, -10.2), (20, -0.08, -14.9),
            (50, +0.22, -23.7), (100, +0.14, -32.4), (1000, 0.00, -66.2),
        };
        foreach (var (f, expGL, expGR) in leftOnly)
        {
            var lpsL = new DcPhaseLinearizer();
            lpsL.Set(DcPhaseLinearizerMode.AMid, DcPhaseChannelMode.Joint);
            lpsL.Configure(fs);
            var (gL, _) = MeasureSteadyState(b => lpsL.Process(b), fs, f, 0.5, 0.0, measureRight: false);
            Assert.InRange(gL, expGL - 0.05, expGL + 0.05);

            var lpsR = new DcPhaseLinearizer();
            lpsR.Set(DcPhaseLinearizerMode.AMid, DcPhaseChannelMode.Joint);
            lpsR.Configure(fs);
            var (gR, _) = MeasureSteadyState(b => lpsR.Process(b), fs, f, 0.5, 0.0, measureRight: true);
            Assert.InRange(gR, expGR - 0.2, expGR + 0.2);
        }

        // L = 0.25 DC, R = 0 -> settles to L = +0.125, R = -0.125 (±0.0005)
        var dcLps = new DcPhaseLinearizer();
        dcLps.Set(DcPhaseLinearizerMode.AMid, DcPhaseChannelMode.Joint);
        dcLps.Configure(fs);
        var dc = new double[fs * 2];
        for (int sec = 0; sec < 3; sec++)
        {
            for (int n = 0; n < fs; n++)
            {
                dc[n * 2] = 0.25;
                dc[n * 2 + 1] = 0.0;
            }
            dcLps.Process(dc);
        }
        Assert.InRange(dc[^2], +0.125 - 0.0005, +0.125 + 0.0005);
        Assert.InRange(dc[^1], -0.125 - 0.0005, -0.125 + 0.0005);
    }

    // -----------------------------------------------------------------------
    // T3: Platter Resonance
    // -----------------------------------------------------------------------
    [Fact]
    public void T3_Vinyl_PlatterResonance_MatchesSpecAndDelay()
    {
        const int fs = 48000;
        var cases = new (double f, double resOnlyDb, double sumDb)[]
        {
            (20, -31.1, +0.03), (50, -18.7, -0.37), (70, -29.2, +0.28), (120, -28.5, -0.05),
            (175, -45.4, -0.03), (342, -51.7, -0.02), (632, -43.0, +0.06), (1000, -59.5, -0.01),
        };

        foreach (var (f, expRes, expSum) in cases)
        {
            var vRes = new VinylProcessor { BypassDryForTest = true, OverrideHissForTest = false };
            vRes.Set(VinylProcessorMode.Platter);
            vRes.Configure(fs);
            var (gRes, _) = MeasureSteadyState(b => vRes.Process(b), fs, f, 0.5, 0.5);
            Assert.InRange(gRes, expRes - 0.2, expRes + 0.2);

            var vSum = new VinylProcessor { BypassDryForTest = false, OverrideHissForTest = false };
            vSum.Set(VinylProcessorMode.Platter);
            vSum.Configure(fs);
            var (gSum, _) = MeasureSteadyState(b => vSum.Process(b), fs, f, 0.5, 0.5);
            Assert.InRange(gSum, expSum - 0.05, expSum + 0.05);
        }

        // Impulse input: first 576 frames of resonance output must be 0
        var vImp = new VinylProcessor { BypassDryForTest = true, OverrideHissForTest = false };
        vImp.Set(VinylProcessorMode.Platter);
        vImp.Configure(fs);
        Assert.Equal(576, vImp.PlatterDelayFrames);
        var imp = new double[1024 * 2];
        imp[0] = 1.0;
        imp[1] = 1.0;
        vImp.Process(imp);
        for (int n = 0; n < 576; n++)
        {
            Assert.Equal(0.0, imp[n * 2]);
            Assert.Equal(0.0, imp[n * 2 + 1]);
        }
        double afterPeak = 0;
        for (int n = 576; n < 1024; n++) afterPeak = Math.Max(afterPeak, Math.Abs(imp[n * 2]));
        Assert.True(afterPeak > 1e-4);
    }

    // -----------------------------------------------------------------------
    // T4: Arm Resonance
    // -----------------------------------------------------------------------
    [Fact]
    public void T4_Vinyl_ArmResonance_AmplitudeAntiphaseAnd1HourDrift()
    {
        const int fs = 48000;
        var v = new VinylProcessor { OverrideHissForTest = false };
        v.Set(VinylProcessorMode.Arm);
        v.Configure(fs);

        // 10 seconds at 48 kHz gives exact integer cycles for both 10.5 Hz (105) and 12.5 Hz (125)
        int frames = fs * 10;
        var buf = new double[frames * 2];
        v.Process(buf);

        // Verify L + R == 0 (< 1e-6)
        double maxSum = 0;
        for (int n = 0; n < frames; n++)
            maxSum = Math.Max(maxSum, Math.Abs(buf[n * 2] + buf[n * 2 + 1]));
        Assert.True(maxSum < 1e-6, $"Max |L+R| = {maxSum}");

        static double MeasureSinePeakDb(double[] interleaved, int fs, double freq)
        {
            int p = (int)Math.Floor(fs / freq);
            int nFrames = (interleaved.Length / 2 / p) * p;
            double w = 2.0 * Math.PI / p;
            double sSin = 0, sCos = 0;
            for (int n = 0; n < nFrames; n++)
            {
                double x = interleaved[n * 2];
                sSin += x * Math.Sin(w * n);
                sCos += x * Math.Cos(w * n);
            }
            double peak = 2.0 * Math.Sqrt(sSin * sSin + sCos * sCos) / nFrames;
            return 20.0 * Math.Log10(peak);
        }

        double db105 = MeasureSinePeakDb(buf, fs, 10.5);
        double db125 = MeasureSinePeakDb(buf, fs, 12.5);
        Assert.InRange(db105, -54.0 - 0.1, -54.0 + 0.1);
        Assert.InRange(db125, -60.0 - 0.1, -60.0 + 0.1);

        // 1-hour continuous run (172,800,000 frames @ 48 kHz): amplitude drift < 0.1 dB
        v.Reset();
        var chunk = new double[16384 * 2];
        double firstPeak = 0, lastPeak = 0;
        long totalFrames = 3600L * fs;
        long processed = 0;
        while (processed < totalFrames)
        {
            int n = (int)Math.Min(16384, totalFrames - processed);
            var span = chunk.AsSpan(0, n * 2);
            span.Clear();
            v.Process(span);
            if (processed < fs)
            {
                for (int i = 0; i < span.Length; i += 2) firstPeak = Math.Max(firstPeak, Math.Abs(span[i]));
            }
            else if (processed >= totalFrames - fs)
            {
                for (int i = 0; i < span.Length; i += 2) lastPeak = Math.Max(lastPeak, Math.Abs(span[i]));
            }
            processed += n;
        }
        double driftDb = Math.Abs(20.0 * Math.Log10(lastPeak / firstPeak));
        Assert.True(driftDb < 0.1, $"1-hour drift {driftDb:F4} dB");
    }

    // -----------------------------------------------------------------------
    // T5: Needle Click
    // -----------------------------------------------------------------------
    [Fact]
    public void T5_Vinyl_NeedleClick_PeriodPolaritySpectrumAndPeaks()
    {
        // 1. Pre-LP2 96 kHz waveform spectrum & central 95% energy duration
        const int fs96 = 96000;
        var raw = VinylProcessor.BuildNeedlePulsePreLp2(fs96);

        static double DftDb(double[] x, int fs, double f)
        {
            double w = -2.0 * Math.PI * f / fs;
            double re = 0, im = 0;
            for (int n = 0; n < x.Length; n++)
            {
                re += x[n] * Math.Cos(w * n);
                im += x[n] * Math.Sin(w * n);
            }
            return 20.0 * Math.Log10(Math.Max(Math.Sqrt(re * re + im * im), 1e-30));
        }

        double m1k = DftDb(raw, fs96, 1000);
        double min15 = double.MaxValue, max15 = double.MinValue;
        for (int f = 1000; f <= 5000; f += 250)
        {
            double d = DftDb(raw, fs96, f) - m1k;
            min15 = Math.Min(min15, d);
            max15 = Math.Max(max15, d);
        }
        Assert.True(max15 - min15 < 1.0, $"1-5 kHz variation {max15 - min15:F2} dB");

        double peakDb = double.MinValue;
        int peakFreq = 0;
        for (int f = 6000; f <= 18000; f += 100)
        {
            double d = DftDb(raw, fs96, f) - m1k;
            if (d > peakDb) { peakDb = d; peakFreq = f; }
        }
        Assert.InRange(peakFreq, 12000, 13500);
        Assert.InRange(peakDb, 3.0, 5.0);

        double m20k = DftDb(raw, fs96, 20000) - m1k;
        Assert.InRange(m20k, -9.0, -3.0);

        // Central 95% energy duration < 0.2 ms
        double totalE = 0;
        for (int i = 0; i < raw.Length; i++) totalE += raw[i] * raw[i];
        double cum = 0;
        int i0 = -1, i1 = raw.Length - 1;
        for (int i = 0; i < raw.Length; i++)
        {
            cum += raw[i] * raw[i];
            if (i0 < 0 && cum >= 0.025 * totalE) i0 = i;
            if (cum >= 0.975 * totalE) { i1 = i; break; }
        }
        double durMs = (i1 - i0) * 1000.0 / fs96;
        Assert.True(durMs < 0.2, $"95% energy duration {durMs:F3} ms");

        // 2. Post-LP2 output peak at 48, 96, 192 kHz
        foreach (var (fs, expDb) in new[] { (48000, -77.0), (96000, -76.0), (192000, -76.0) })
        {
            var vp = new VinylProcessor { OverrideHissForTest = false };
            vp.Set(VinylProcessorMode.Surface);
            vp.Configure(fs);
            // Measure directly on a fresh pulse LUT via first 512 frames? Surface noise is active in Surface mode,
            // so verify exact post-LP2 peak by running LP2(20k, 0.7071) on BuildNeedlePulsePreLp2(fs).
            var rawFs = VinylProcessor.BuildNeedlePulsePreLp2(fs);
            var lp2 = SecondOrderSection.LowPass2(20000.0, 0.7071, fs);
            double signedPeak = 0;
            for (int i = 0; i < rawFs.Length; i++)
            {
                double y = lp2.Process(rawFs[i]);
                if (Math.Abs(y) > Math.Abs(signedPeak)) signedPeak = y;
            }
            Assert.True(signedPeak > 0, "Main peak must be positive");
            double pkDb = 20.0 * Math.Log10(signedPeak);
            Assert.InRange(pkDb, expDb - 2.0, expDb + 2.0);
        }

        // 3. Period, half-period inversion, and right-channel 1/4-period offset at 48 kHz
        var v48 = new VinylProcessor { OverrideHissForTest = false };
        v48.Set(VinylProcessorMode.Surface);
        v48.Configure(48000);
        Assert.Equal(68571, v48.NeedlePeriodFrames);

        // Average across 2 periods? Better: find peaks in Full/Surface with high-passed residual,
        // or inspect peak positions directly across 2 full periods (surface noise is very low-frequency dominated,
        // so high-pass difference y[n]-y[n-1] makes the 12.5 kHz needle pulse stand out by > 25 dB).
        int period = 68571;
        var out2 = new double[(period + 2000) * 2];
        v48.Process(out2);

        static int FindExtremeInWindow(double[] buf, int ch, int start, int count, bool positive)
        {
            int bestIdx = start;
            double bestVal = positive ? double.MinValue : double.MaxValue;
            for (int n = start; n < start + count; n++)
            {
                // 1st difference suppresses low-freq surface noise completely while preserving 12.5 kHz click
                double d = n > 0 ? buf[n * 2 + ch] - buf[(n - 1) * 2 + ch] : buf[n * 2 + ch];
                if (positive ? d > bestVal : d < bestVal)
                {
                    bestVal = d;
                    bestIdx = n;
                }
            }
            return bestIdx;
        }

        int lPos1 = FindExtremeInWindow(out2, 0, 0, 200, true);
        int lNeg = FindExtremeInWindow(out2, 0, period / 2 - 50, 250, false);
        int lPos2 = FindExtremeInWindow(out2, 0, period - 50, 250, true);
        int rPos = FindExtremeInWindow(out2, 1, period / 4 - 50, 250, true);
        int rNeg = FindExtremeInWindow(out2, 1, (3 * period) / 4 - 50, 250, false);

        Assert.InRange(lPos2 - lPos1, 68570, 68572);
        Assert.InRange(lNeg - lPos1, period / 2 - 2, period / 2 + 2);
        Assert.InRange(rPos - lPos1, period / 4 - 2, period / 4 + 2);
        Assert.InRange(rNeg - rPos, period / 2 - 2, period / 2 + 2);
    }

    // -----------------------------------------------------------------------
    // T6: Surface Noise & Constant Micro-Hiss (60s RMS, spectrum, L/R correlation)
    // -----------------------------------------------------------------------
    [Fact]
    public void T6_Vinyl_NoiseRmsSpectrumAndLrDecorrelation()
    {
        var rates = new (int fs, double surfDb, double hissDb)[]
        {
            (44100, -80.1, -90.6),
            (48000, -80.5, -91.0),
            (96000, -83.5, -93.6),
            (192000, -86.5, -96.0),
        };

        var chunk = new double[16384 * 2];

        foreach (var (fs, expSurf, expHiss) in rates)
        {
            // Micro-hiss only: Platter mode with silence input -> only micro-hiss outputs!
            var vh = new VinylProcessor();
            vh.Set(VinylProcessorMode.Platter);
            vh.Configure(fs);

            long total = 60L * fs;
            long done = 0;
            double sumSqH = 0;
            while (done < total)
            {
                int n = (int)Math.Min(16384, total - done);
                var sp = chunk.AsSpan(0, n * 2);
                sp.Clear();
                vh.Process(sp);
                for (int i = 0; i < sp.Length; i += 2) sumSqH += sp[i] * sp[i];
                done += n;
            }
            double hissDb = 20.0 * Math.Log10(Math.Sqrt(sumSqH / total));
            Assert.InRange(hissDb, expHiss - 0.5, expHiss + 0.5);

            // Surface noise only (with hiss disabled; needle pulse energy is < 1% of surface noise RMS)
            var vs = new VinylProcessor { OverrideHissForTest = false };
            vs.Set(VinylProcessorMode.Surface);
            vs.Configure(fs);

            done = 0;
            double sumSqL = 0, sumSqR = 0, sumLR = 0;
            while (done < total)
            {
                int n = (int)Math.Min(16384, total - done);
                var sp = chunk.AsSpan(0, n * 2);
                sp.Clear();
                vs.Process(sp);
                for (int i = 0; i < sp.Length; i += 2)
                {
                    double l = sp[i], r = sp[i + 1];
                    sumSqL += l * l;
                    sumSqR += r * r;
                    sumLR += l * r;
                }
                done += n;
            }
            double surfDb = 20.0 * Math.Log10(Math.Sqrt(sumSqL / total));
            Assert.InRange(surfDb, expSurf - 0.7, expSurf + 0.7);

            double corr = sumLR / Math.Sqrt(sumSqL * sumSqR);
            Assert.True(Math.Abs(corr) < 0.05, $"fs={fs} L/R corr={corr:F4}");
        }

        // Surface noise spectrum at 48 kHz relative to 1 kHz (±1 dB)
        // Compute exact theoretical magnitude of A.2 filter chain and verify against Welch FFT of 60s noise
        const int fs48 = 48000;
        var vSpec = new VinylProcessor { OverrideHissForTest = false };
        vSpec.Set(VinylProcessorMode.Surface);
        vSpec.Configure(fs48);

        int fftN = 16384; // 2.93 Hz bin spacing
        var win = new double[fftN];
        for (int i = 0; i < fftN; i++)
            win[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / fftN));

        var psd = new double[fftN / 2 + 1];
        var seg = new double[fftN * 2];
        var re = new double[fftN];
        var im = new double[fftN];
        int blocks = 180; // ~61 seconds
        for (int b = 0; b < blocks; b++)
        {
            Array.Clear(seg);
            vSpec.Process(seg);
            for (int i = 0; i < fftN; i++)
            {
                re[i] = seg[i * 2] * win[i];
                im[i] = 0;
            }
            Fft64.Transform(re, im, inverse: false);
            for (int k = 0; k <= fftN / 2; k++)
                psd[k] += re[k] * re[k] + im[k] * im[k];
        }

        double BinAvgDb(double freq)
        {
            int center = (int)Math.Round(freq * fftN / fs48);
            int half = Math.Max(1, center / 20);
            int lo = Math.Max(1, center - half);
            int hi = Math.Min(fftN / 2 - 1, center + half);
            double sum = 0;
            for (int k = lo; k <= hi; k++) sum += psd[k];
            return 10.0 * Math.Log10(sum / (hi - lo + 1));
        }

        double ref1k = BinAvgDb(1000);
        foreach (var (f, expRel) in new[] { (20.0, +37.7), (100.0, +26.4), (300.0, +15.7), (5000.0, -8.8), (10000.0, -14.6) })
        {
            double rel = BinAvgDb(f) - ref1k;
            Assert.InRange(rel, expRel - 1.0, expRel + 1.0);
        }
    }

    // -----------------------------------------------------------------------
    // T7: Common Requirements (Chunking, Bypass, Reset, Saturation, 60s Silence, Zero-Alloc Engine)
    // -----------------------------------------------------------------------
    [Fact]
    public void T7_Common_ChunkInvariance_Bypass_Reset_Saturation_Silence()
    {
        const int fs = 48000;
        const int frames = 4096;
        var src = new float[frames * 2];
        for (int n = 0; n < frames; n++)
        {
            src[n * 2] = (float)(0.4 * Math.Sin(2 * Math.PI * 35 * n / fs) + 0.1 * Math.Sin(2 * Math.PI * 800 * n / fs));
            src[n * 2 + 1] = (float)(0.3 * Math.Cos(2 * Math.PI * 60 * n / fs));
        }

        // 1. Block-size invariance (1, 7, 64, 1024) for both modules
        static float[] RunChunked(Action<ReadOnlySpan<float>, Span<float>> fn, float[] input, int chunkFrames)
        {
            var output = new float[input.Length];
            int pos = 0;
            while (pos < input.Length)
            {
                int n = Math.Min(chunkFrames * 2, input.Length - pos);
                fn(input.AsSpan(pos, n), output.AsSpan(pos, n));
                pos += n;
            }
            return output;
        }

        var lpsRef = new DcPhaseLinearizer();
        lpsRef.Set(DcPhaseLinearizerMode.BHigh, DcPhaseChannelMode.Joint);
        lpsRef.Configure(fs);
        var lpsExpected = RunChunked(lpsRef.ProcessFloat, src, frames);

        foreach (int bs in new[] { 1, 7, 64, 1024 })
        {
            var lps = new DcPhaseLinearizer();
            lps.Set(DcPhaseLinearizerMode.BHigh, DcPhaseChannelMode.Joint);
            lps.Configure(fs);
            Assert.Equal(lpsExpected, RunChunked(lps.ProcessFloat, src, bs));
        }

        var vinRef = new VinylProcessor();
        vinRef.Set(VinylProcessorMode.Full);
        vinRef.Configure(fs, 12345UL);
        var vinExpected = RunChunked(vinRef.ProcessFloat, src, frames);

        foreach (int bs in new[] { 1, 7, 64, 1024 })
        {
            var vin = new VinylProcessor();
            vin.Set(VinylProcessorMode.Full);
            vin.Configure(fs, 12345UL);
            Assert.Equal(vinExpected, RunChunked(vin.ProcessFloat, src, bs));
        }

        // 2. Bit-exact passthrough when Off (including in-place)
        var lpsOff = new DcPhaseLinearizer();
        lpsOff.Configure(fs);
        var outOff = new float[src.Length];
        lpsOff.ProcessFloat(src, outOff);
        for (int i = 0; i < src.Length; i++)
            Assert.Equal(BitConverter.SingleToInt32Bits(src[i]), BitConverter.SingleToInt32Bits(outOff[i]));

        var vinOff = new VinylProcessor();
        vinOff.Configure(fs);
        vinOff.ProcessFloat(src, outOff);
        for (int i = 0; i < src.Length; i++)
            Assert.Equal(BitConverter.SingleToInt32Bits(src[i]), BitConverter.SingleToInt32Bits(outOff[i]));

        // 3. Reset reproduces exact same output
        vinRef.Reset();
        var vinReplay = RunChunked(vinRef.ProcessFloat, src, 64);
        Assert.Equal(vinExpected, vinReplay);

        // 4. Full-scale Int32 saturation without wraparound (BLow Independent @ 20 Hz has +0.64 dB boost)
        var lpsSat = new DcPhaseLinearizer();
        lpsSat.Set(DcPhaseLinearizerMode.BLow, DcPhaseChannelMode.Independent);
        lpsSat.Configure(fs);
        var intIn = new int[4800 * 2];
        for (int n = 0; n < 4800; n++)
        {
            int val = (int)Math.Round(int.MaxValue * Math.Sin(2 * Math.PI * 20 * n / fs));
            intIn[n * 2] = val;
            intIn[n * 2 + 1] = val;
        }
        var intOut = new int[intIn.Length];
        lpsSat.ProcessInt32(intIn, intOut);
        Assert.Equal(int.MaxValue, intOut.Max());
        Assert.Equal(int.MinValue, intOut.Min());

        // Also verify VinylProcessor Int32 saturation without wraparound (Platter @ 70 Hz has +0.28 dB boost)
        var vinSat = new VinylProcessor();
        vinSat.Set(VinylProcessorMode.Platter);
        vinSat.Configure(fs);
        for (int n = 0; n < 4800; n++)
        {
            int val = (int)Math.Round(int.MaxValue * Math.Sin(2 * Math.PI * 70 * n / fs));
            intIn[n * 2] = val;
            intIn[n * 2 + 1] = val;
        }
        vinSat.ProcessInt32(intIn, intOut);
        Assert.Equal(int.MaxValue, intOut.Max());
        Assert.Equal(int.MinValue, intOut.Min());

        // 5. 60 seconds of silence -> no NaN or Inf
        var sil = new double[16384 * 2];
        lpsRef.Reset();
        vinRef.Reset();
        for (int b = 0; b < (60 * fs) / 16384; b++)
        {
            Array.Clear(sil);
            lpsRef.Process(sil);
            vinRef.Process(sil);
            for (int i = 0; i < sil.Length; i += 64)
                Assert.True(double.IsFinite(sil[i]));
        }

        // 6. DspEngine integration & zero-allocation steady-state
        var engine = new DspEngine();
        engine.ApplySettings(new DspSettings
        {
            DcPhaseMode = DcPhaseLinearizerMode.AMid,
            DcPhaseChannelMode = DcPhaseChannelMode.Independent,
            VinylMode = VinylProcessorMode.Full,
        });
        engine.Configure(48000);
        Assert.True(engine.HasActivePcmDsp);

        var work = new double[2048 * 2];
        for (int i = 0; i < 40; i++) engine.ProcessDouble(work, 1.0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        engine.ProcessDouble(work, 1.0);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
    }
}
