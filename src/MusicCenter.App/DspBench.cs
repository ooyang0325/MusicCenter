using System.Diagnostics;
using System.Runtime.InteropServices;
using MusicCenter.Core;
namespace MusicCenter.App;

/// <summary>--bench-dsp: headless real-time DSP throughput benchmark (32-bit/768kHz PCM & DSD512) for desktop, NUC, and Raspberry Pi 5.</summary>
static class DspBench
{
    public static int Run()
    {
        Console.WriteLine($"Music Center DSP Benchmark on {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} cores)");
        int failed = 0;

        void Bench(string name, double audioSec, Func<long> run)
        {
            // Warmup
            run();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var sw = Stopwatch.StartNew();
            long alloc = run();
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds;
            double rtf = (audioSec * 1000.0) / Math.Max(0.001, ms);
            double cpuPct = (ms / (audioSec * 1000.0)) * 100.0;
            bool ok = rtf >= 1.2; // must be comfortably faster than real-time
            if (!ok) failed++;
            Console.WriteLine($"{(ok ? "PASS" : "SLOW"),4}  {name,-48}  {ms,7:F1} ms / {audioSec * 1000,4:F0} ms  ({rtf,5:F1}x RT, {cpuPct,5:F1}% core, alloc {alloc} B)");
        }

        // 1. 32-bit / 768 kHz PCM full 64-bit DSP chain + 32-bit quantization
        {
            const int sr = 768000, framesPerBlock = 2048, blocks = sr / framesPerBlock; // 1.0 s
            var dsp = new DspEngine();
            dsp.ApplySettings(new DspSettings
            {
                HeadroomEnabled = true, HeadroomDb = -3.0,
                PeqEnabled = true,
                PeqBands = [
                    new PeqBand { Enabled = true, Type = PeqFilterType.LowShelf, Frequency = 80, GainDb = 2.0, Q = 0.7 },
                    new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 1000, GainDb = -1.5, Q = 1.2 },
                    new PeqBand { Enabled = true, Type = PeqFilterType.HighShelf, Frequency = 10000, GainDb = 1.0, Q = 0.7 },
                ],
                CrossfeedPreset = CrossfeedPreset.Default,
                SpeakerSetupEnabled = true, LeftDistanceCm = 200, RightDistanceCm = 215,
                LimiterEnabled = true, LimiterThresholdDb = -0.1,
                Dither = DitherType.Tpdf, NoiseShaper = NoiseShaperType.Ns1
            });
            dsp.Configure(sr);
            var src = new double[framesPerBlock * 2];
            var work = new double[framesPerBlock * 2];
            var q32 = new int[framesPerBlock * 2];
            for (int i = 0; i < framesPerBlock; i++) { double v = Math.Sin(2 * Math.PI * 1000 * i / sr) * 0.5; src[i * 2] = v; src[i * 2 + 1] = v; }

            Bench("PCM 32-bit/768kHz (64-bit DSP + TPDF/NS1 -> Int32)", (double)(blocks * framesPerBlock) / sr, () =>
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                for (int b = 0; b < blocks; b++)
                {
                    src.CopyTo(work, 0);
                    dsp.ProcessDouble(work, 0.9, applyDitherInPlace: false);
                    dsp.Dither.QuantizeToInt32(work, q32, dsp.Clipping);
                }
                return GC.GetAllocatedBytesForCurrentThread() - a0;
            });
        }

        // 2. 96 kHz PCM with ALL 12 stages including 4096-tap Stereo FIR Convolution + 10-band PEQ + NS9
        {
            const int sr = 96000, framesPerBlock = 1024, blocks = sr / framesPerBlock; // ~1.0 s
            var dsp = new DspEngine();
            var bands = new List<PeqBand>();
            for (int i = 0; i < 10; i++) bands.Add(new PeqBand { Enabled = true, Frequency = 32 * Math.Pow(2, i), GainDb = (i % 2 == 0 ? 1.5 : -1.5), Q = 1.4 });
            dsp.ApplySettings(new DspSettings
            {
                CleanupFilter = CleanupFilterMode.Junk40k,
                RiaaEnabled = true, RiaaSubsonic20Hz = true,
                HeadroomEnabled = true, HeadroomDb = -3.0,
                PeqEnabled = true, PeqBands = bands,
                ConvolutionEnabled = true,
                CrossfeedPreset = CrossfeedPreset.Default,
                AdaptiveLoudnessEnabled = true,
                SpeakerSetupEnabled = true, LeftDistanceCm = 200, RightDistanceCm = 230,
                LimiterEnabled = true, LimiterThresholdDb = -0.1,
                Dither = DitherType.Tpdf, NoiseShaper = NoiseShaperType.Ns9
            });
            dsp.Configure(sr);
            var ir = new double[4096]; ir[0] = 0.8; ir[64] = 0.15; ir[512] = 0.05;
            dsp.Convolution.LoadImpulse(ir, ir, sr);
            var src = new double[framesPerBlock * 2];
            var work = new double[framesPerBlock * 2];
            var q24 = new int[framesPerBlock * 2];
            for (int i = 0; i < framesPerBlock; i++) { double v = Math.Sin(2 * Math.PI * 1000 * i / sr) * 0.4; src[i * 2] = v; src[i * 2 + 1] = v; }

            Bench("PCM 24-bit/96kHz (All 12 stages + 4096-tap Conv)", (double)(blocks * framesPerBlock) / sr, () =>
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                for (int b = 0; b < blocks; b++)
                {
                    src.CopyTo(work, 0);
                    dsp.ProcessDouble(work, 0.7, applyDitherInPlace: false);
                    dsp.Dither.QuantizeToInt24(work, q24, dsp.Clipping);
                }
                return GC.GetAllocatedBytesForCurrentThread() - a0;
            });
        }

        // 3. Resampling 48 kHz -> 768 kHz (16x)
        foreach (var filter in new[] { ResamplerFilter.PolyphaseHalfband, ResamplerFilter.PolyphaseGaussApodizing, ResamplerFilter.PolyphaseLinearPhase })
        {
            const int inRate = 48000, outRate = 768000, inFrames = 1024, blocks = inRate / inFrames; // ~1.0 s
            var resampler = new PcmResampler(inRate, outRate, filter);
            var inp = new double[inFrames * 2];
            var outp = new double[resampler.EstimateOutputSamples(inp.Length)];
            for (int i = 0; i < inFrames; i++) { double v = Math.Sin(2 * Math.PI * 1000 * i / inRate) * 0.5; inp[i * 2] = v; inp[i * 2 + 1] = v; }

            Bench($"Resample 48k -> 768k ({filter})", (double)(blocks * inFrames) / inRate, () =>
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                for (int b = 0; b < blocks; b++) resampler.Process(inp, outp);
                return GC.GetAllocatedBytesForCurrentThread() - a0;
            });
        }

        // 4. PCM 44.1 kHz -> DSD512 (22.5792 MHz) SDM Modulators (Native DSD)
        foreach (var mod in new[] { SdmModulatorType.Dsd5, SdmModulatorType.Asdm7, SdmModulatorType.Asdm7Ec })
        {
            const int pcmRate = 44100, inFrames = 512, blocks = 43; // ~0.5 s
            var sdm = new SdmModulator();
            sdm.Configure(pcmRate, SdmRate.Dsd512, mod);
            var inp = new double[inFrames * 2];
            for (int i = 0; i < inFrames; i++) { double v = Math.Sin(2 * Math.PI * 1000 * i / pcmRate) * 0.4; inp[i * 2] = v; inp[i * 2 + 1] = v; }
            int dsdBytesPerBlock = inFrames * 64 + 64; // 512 bits/frame = 64 bytes/frame
            var dsdL = new byte[dsdBytesPerBlock];
            var dsdR = new byte[dsdBytesPerBlock];

            Bench($"PCM 44.1k -> DSD512 22.58MHz ({mod}, multi-core)", (double)(blocks * inFrames) / pcmRate, () =>
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                for (int b = 0; b < blocks; b++) sdm.ProcessToNativeDsd(inp, dsdL, dsdR);
                return GC.GetAllocatedBytesForCurrentThread() - a0;
            });
        }

        // 4b. PCM 768 kHz -> DSD512x48 (24.576 MHz, 32x oversampling) SDM Modulators
        foreach (var mod in new[] { SdmModulatorType.Dsd5, SdmModulatorType.Asdm7, SdmModulatorType.Asdm7Ec })
        {
            const int pcmRate = 768000, inFrames = 8192, blocks = 47; // ~0.5 s
            var sdm = new SdmModulator();
            sdm.Configure(pcmRate, SdmRate.Dsd512, mod);
            var inp = new double[inFrames * 2];
            for (int i = 0; i < inFrames; i++) { double v = Math.Sin(2 * Math.PI * 1000 * i / pcmRate) * 0.4; inp[i * 2] = v; inp[i * 2 + 1] = v; }
            int dsdBytesPerBlock = inFrames * 4 + 64; // 32 bits/frame = 4 bytes/frame
            var dsdL = new byte[dsdBytesPerBlock];
            var dsdR = new byte[dsdBytesPerBlock];

            Bench($"PCM 768k -> DSD512 24.58MHz ({mod}, multi-core)", (double)(blocks * inFrames) / pcmRate, () =>
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                for (int b = 0; b < blocks; b++) sdm.ProcessToNativeDsd(inp, dsdL, dsdR);
                return GC.GetAllocatedBytesForCurrentThread() - a0;
            });
        }

        // 5. DSD512 -> PCM 48-tap LUT Decimator
        {
            const int dsdRate = 22579200, bytesPerBlock = 32768, blocks = 43; // ~0.5 s of DSD512 (2,822,400 bytes/s)
            var lut = new DsdLutDecimator();
            lut.Configure(dsdRate, msbFirst: true, DsdPcmNoiseFilter.Normal50k);
            var dsdL = new byte[bytesPerBlock];
            var dsdR = new byte[bytesPerBlock];
            Array.Fill(dsdL, (byte)0xAA); Array.Fill(dsdR, (byte)0xAA);
            var pcmOut = new double[bytesPerBlock * 2];

            Bench("DSD512 22.58MHz -> PCM (48-tap LUT + 50k filter)", (double)(blocks * bytesPerBlock * 8) / dsdRate, () =>
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                for (int b = 0; b < blocks; b++) lut.Process(dsdL, dsdR, pcmOut);
                return GC.GetAllocatedBytesForCurrentThread() - a0;
            });
        }

        Console.WriteLine(failed == 0 ? "ALL BENCHMARKS PASSED REAL-TIME MARGIN." : $"{failed} BENCHMARK(S) BELOW REAL-TIME MARGIN.");
        return failed;
    }
}
