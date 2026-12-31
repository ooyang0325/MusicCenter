namespace MusicCenter.Core;

public enum SignalQuality
{
    Lossless,    // Purple: bit-perfect lossless end-to-end (Exclusive / ASIO / Native DSD / DoP)
    Enhanced,    // Blue:   lossless + DSP enhancement (DSEE Ultimate / EQ / Normalizer / Digital Volume)
    HighQuality, // Green:  lossless via OS shared mixer, or high-bitrate lossy (>= 256 kbps)
    LowQuality   // Amber:  low-bitrate lossy (< 256 kbps)
}

public enum SignalStageKind { Source, Decoder, Dsp, Mixer, Output }

public sealed record OutputTelemetry(string Driver, string DeviceName, string Format, int SampleRate, bool Exclusive);

public sealed record SignalStage(SignalStageKind Kind, string Title, string Detail, SignalQuality Quality, string? Badge = null);

public sealed record SignalPathInfo(SignalQuality Quality, string Summary, IReadOnlyList<SignalStage> Stages);

/// <summary>Builds a live, end-to-end audiophile Signal Path from the active playback chain.</summary>
public static class SignalPath
{
    static readonly HashSet<string> LosslessCodecs = new(StringComparer.OrdinalIgnoreCase)
    { "FLAC", "WAV", "AIFF", "ALAC", "APE", "DSD", "PCM" };

    public static SignalPathInfo Build(Player player, Settings settings)
    {
        var t = player.Current;
        if (t == null) return new SignalPathInfo(SignalQuality.HighQuality, "", []);

        var stages = new List<SignalStage>();
        var src = player.Pipe.Current;
        var tel = player.OutputTelemetry;
        var isLosslessSrc = LosslessCodecs.Contains(t.Codec) || t.Codec.StartsWith("DSD", StringComparison.OrdinalIgnoreCase);
        var isDsd = t.Codec.StartsWith("DSD", StringComparison.OrdinalIgnoreCase);
        var isDirectDsd = src?.IsNativeDsd == true || src?.IsDop == true;

        var srcQuality = isLosslessSrc ? SignalQuality.Lossless
            : t.Bitrate >= 256 ? SignalQuality.HighQuality
            : SignalQuality.LowQuality;

        // 1. Source
        var srcParts = new List<string>();
        if (isDsd) srcParts.Add($"1-bit / {FmtRate(t.SampleRate)}");
        else
        {
            if (t.SampleRate > 0) srcParts.Add(FmtRate(t.SampleRate));
            if (t.BitDepth > 0) srcParts.Add($"{t.BitDepth}-bit");
        }
        if (t.Channels > 0) srcParts.Add(t.Channels == 2 ? "Stereo" : t.Channels == 1 ? "Mono" : $"{t.Channels}ch");
        if (t.Bitrate > 0) srcParts.Add($"{t.Bitrate} kbps");
        stages.Add(new SignalStage(SignalStageKind.Source, "Source", string.Join(" · ", srcParts), srcQuality, string.IsNullOrEmpty(t.Codec) ? "AUDIO" : t.Codec.ToUpperInvariant()));

        var overall = srcQuality;
        static SignalQuality Combine(SignalQuality cur, SignalQuality stage)
        {
            // Downgrades win over upgrades; Enhanced applies only if not already degraded to Low/HighQuality by OS/lossy
            if (cur == SignalQuality.LowQuality || stage == SignalQuality.LowQuality) return SignalQuality.LowQuality;
            if (cur == SignalQuality.HighQuality || stage == SignalQuality.HighQuality) return SignalQuality.HighQuality;
            if (cur == SignalQuality.Enhanced || stage == SignalQuality.Enhanced) return SignalQuality.Enhanced;
            return SignalQuality.Lossless;
        }

        // 2. Decoder / Transport
        if (src?.IsNativeDsd == true)
        {
            stages.Add(new SignalStage(SignalStageKind.Decoder, "DSD Direct Bitstream", $"1-bit {FmtRate(src.Rate)} Native DSD (bit-exact)", SignalQuality.Lossless));
        }
        else if (src?.IsDop == true)
        {
            stages.Add(new SignalStage(SignalStageKind.Decoder, "DoP Framing", $"1-bit DSD → 24-bit PCM Container ({FmtRate(src.Rate)}, 0x05/0xFA)", SignalQuality.Lossless));
        }
        else if (isDsd)
        {
            var outR = src?.Rate > 0 ? src.Rate : 352800;
            stages.Add(new SignalStage(SignalStageKind.Decoder, "DSD → PCM Decoder", $"1-bit {FmtRate(t.SampleRate)} → 32-bit float {FmtRate(outR)}", SignalQuality.Enhanced));
            overall = Combine(overall, SignalQuality.Enhanced);
        }
        else
        {
            var bitLabel = t.BitDepth > 0 ? $"{t.BitDepth}-bit int → 32-bit float" : "Decoded → 32-bit float";
            stages.Add(new SignalStage(SignalStageKind.Decoder, "Decoder", bitLabel, isLosslessSrc ? SignalQuality.Lossless : srcQuality));
        }

        // 3. DSEE Ultimate or Resampler
        var dsp = player.Pipe.Dsp;
        var dspCfg = dsp.CurrentSettings;
        if (player.DseeActive && src != null)
        {
            stages.Add(new SignalStage(SignalStageKind.Dsp, "DSEE Ultimate", $"{FmtRate(src.NativeRate)} → {FmtRate(src.Rate)} · 24-bit AI Restoration", SignalQuality.Enhanced));
            overall = overall == SignalQuality.Lossless ? SignalQuality.Enhanced : overall;
        }
        else if (!isDirectDsd && !isDsd && src != null && src.NativeRate > 0 && src.Rate != src.NativeRate)
        {
            stages.Add(new SignalStage(SignalStageKind.Dsp, "Resampler", $"{FmtRate(src.NativeRate)} → {FmtRate(src.Rate)} · {src.ActiveResamplerFilter}", SignalQuality.Enhanced));
            overall = Combine(overall, SignalQuality.Enhanced);
        }

        // 4. 64-bit DSP Chain (bypassed in Native DSD / DoP)
        if (!isDirectDsd)
        {
            if (dspCfg.CleanupFilter != CleanupFilterMode.Off && !(isDsd && dspCfg.CleanupSkipDsd))
            {
                stages.Add(new SignalStage(SignalStageKind.Dsp, "Cleanup Filter", $"{dspCfg.CleanupFilter}", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.RiaaEnabled)
            {
                stages.Add(new SignalStage(SignalStageKind.Dsp, "RIAA Phono EQ", dspCfg.RiaaSubsonic20Hz ? "Standard RIAA + 20 Hz Subsonic" : "Standard RIAA", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.LoudnessMode is LoudnessMode.EbuR128Track or LoudnessMode.EbuR128Album && (Math.Abs(dsp.ReplayGainLinear - 1.0) > 1e-6 || t.LoudnessLufs.HasValue))
            {
                var gainDb = 20.0 * Math.Log10(Math.Max(dsp.ReplayGainLinear, 1e-6));
                var detail = t.LoudnessLufs is { } lufs
                    ? $"{lufs:0.0} LUFS → {dspCfg.TargetLufs:0.0} LUFS ({gainDb:+0.0;-0.0;0.0} dB)"
                    : $"Target {dspCfg.TargetLufs:0.0} LUFS ({gainDb:+0.0;-0.0;0.0} dB)";
                stages.Add(new SignalStage(SignalStageKind.Dsp, "EBU R128 Volume Leveling", detail, SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.HeadroomEnabled)
            {
                stages.Add(new SignalStage(SignalStageKind.Dsp, "Headroom Management", $"{dspCfg.HeadroomDb:0.0} dB", SignalQuality.Enhanced, dsp.Clipping.ClippedRecently ? "CLIPPING" : null));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.PeqEnabled)
            {
                int activeBands = dspCfg.PeqBands.Count(b => b.Enabled);
                stages.Add(new SignalStage(SignalStageKind.Dsp, "Parametric EQ", $"{activeBands} active bands · Preamp {dspCfg.PeqPreampDb:+0.0;-0.0;0.0} dB", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.ConvolutionEnabled && dsp.Convolution.IrTaps > 0)
            {
                var irName = string.IsNullOrEmpty(dsp.Convolution.IrPath) ? "Impulse" : Path.GetFileName(dsp.Convolution.IrPath);
                stages.Add(new SignalStage(SignalStageKind.Dsp, "FIR Convolution", $"{irName} · {dsp.Convolution.IrTaps} taps", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.CrossfeedPreset != CrossfeedPreset.Off)
            {
                stages.Add(new SignalStage(SignalStageKind.Dsp, "BS2B Crossfeed", $"Preset: {dspCfg.CrossfeedPreset} ({dsp.Crossfeed.CutoffHz} Hz / {dsp.Crossfeed.FeedDb:0.0} dB)", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.AdaptiveLoudnessEnabled)
            {
                stages.Add(new SignalStage(SignalStageKind.Dsp, "ISO 226 Adaptive Loudness", $"Bass {dspCfg.AdaptiveBassSteepness:0.0}x · Treble {dspCfg.AdaptiveTrebleSteepness:0.0}x", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.SpeakerSetupEnabled)
            {
                var spParts = new List<string>();
                if (dsp.SpeakerSetup.LeftDelaySamples > 0 || dsp.SpeakerSetup.RightDelaySamples > 0)
                    spParts.Add($"Delay L:{dsp.SpeakerSetup.LeftDelaySamples} / R:{dsp.SpeakerSetup.RightDelaySamples} smp");
                if (dspCfg.InvertLeft || dspCfg.InvertRight)
                    spParts.Add($"Invert {(dspCfg.InvertLeft && dspCfg.InvertRight ? "L+R" : dspCfg.InvertLeft ? "L" : "R")}");
                if (Math.Abs(dspCfg.LeftGainDb) > 0.01 || Math.Abs(dspCfg.RightGainDb) > 0.01)
                    spParts.Add($"Gain L:{dspCfg.LeftGainDb:+0.0;-0.0;0.0} / R:{dspCfg.RightGainDb:+0.0;-0.0;0.0} dB");
                if (spParts.Count == 0) spParts.Add("Matrix routing");
                stages.Add(new SignalStage(SignalStageKind.Dsp, "Speaker Setup", string.Join(" · ", spParts), SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.DcPhaseMode != DcPhaseLinearizerMode.Off)
            {
                var modeName = dspCfg.DcPhaseMode switch
                {
                    DcPhaseLinearizerMode.ALow => "Type A Low",
                    DcPhaseLinearizerMode.AMid => "Type A Standard",
                    DcPhaseLinearizerMode.AHigh => "Type A High",
                    DcPhaseLinearizerMode.BLow => "Type B Low",
                    DcPhaseLinearizerMode.BMid => "Type B Standard",
                    DcPhaseLinearizerMode.BHigh => "Type B High",
                    _ => dspCfg.DcPhaseMode.ToString()
                };
                stages.Add(new SignalStage(SignalStageKind.Dsp, "DC Phase Linearizer", $"{modeName} · {dspCfg.DcPhaseChannelMode}", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.VinylMode != VinylProcessorMode.Off)
            {
                stages.Add(new SignalStage(SignalStageKind.Dsp, "Vinyl Processor", $"Mode: {dspCfg.VinylMode}", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }

            if (dspCfg.LimiterEnabled)
            {
                var limDetail = $"Threshold {dspCfg.LimiterThresholdDb:0.0} dB" + (dsp.Limiter.LimitingActive ? " · Active" : "");
                stages.Add(new SignalStage(SignalStageKind.Dsp, "Smooth Ramp Limiter", limDetail, SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }
        }

        // 5. Dynamic Normalizer (bypassed in Native DSD / DoP)
        if (!isDirectDsd && player.Pipe.Normalizer.Enabled)
        {
            stages.Add(new SignalStage(SignalStageKind.Dsp, "Dynamic Normalizer", "Real-time loudness leveling", SignalQuality.Enhanced));
            overall = Combine(overall, SignalQuality.Enhanced);
        }

        // 6. Equalizer (bypassed in Native DSD / DoP)
        if (!isDirectDsd)
        {
            var eqOn = !string.IsNullOrEmpty(t.EqPreset)
                ? t.EqPreset != "__off__"
                : settings.EqEnabled;
            if (eqOn)
            {
                var presetName = !string.IsNullOrEmpty(t.EqPreset) ? t.EqPreset : (string.IsNullOrEmpty(settings.EqPreset) ? "Custom" : settings.EqPreset);
                stages.Add(new SignalStage(SignalStageKind.Dsp, "10-Band Equalizer", $"Preset: {presetName}", SignalQuality.Enhanced));
                overall = Combine(overall, SignalQuality.Enhanced);
            }
        }

        // 7. Digital Volume (when attenuated below 100%, bypassed in Native DSD / DoP)
        if (!isDirectDsd && player.Pipe.Volume < 0.999)
        {
            var db = player.Pipe.Volume <= 0.0001 ? "-∞ dB (Muted)" : $"{20.0 * Math.Log10(player.Pipe.Volume):0.0} dB";
            stages.Add(new SignalStage(SignalStageKind.Dsp, "Digital Volume", $"64-bit float attenuation ({db})", SignalQuality.Enhanced));
            overall = Combine(overall, SignalQuality.Enhanced);
        }

        if (!isDirectDsd && (dspCfg.Dither != DitherType.None || dspCfg.NoiseShaper != NoiseShaperType.None))
        {
            stages.Add(new SignalStage(SignalStageKind.Dsp, "Dither / Noise Shaping", $"{dspCfg.Dither} Dither · {dspCfg.NoiseShaper} Shaper", SignalQuality.Enhanced));
            overall = Combine(overall, SignalQuality.Enhanced);
        }

        if (!isDirectDsd && dsp.SdmEnabled)
        {
            stages.Add(new SignalStage(SignalStageKind.Dsp, "PCM → DSD SDM Modulator", $"{dspCfg.SdmModulator} · 1-bit {FmtRate(dsp.Sdm.ActualDsdRate)}", SignalQuality.Enhanced));
            overall = Combine(overall, SignalQuality.Enhanced);
        }

        // 7. OS Mixer (when Shared or fell back to Shared)
        var exclusive = tel?.Exclusive ?? (player.OutputMode != AudioOutputMode.Shared);
        var devName = tel is { DeviceName.Length: > 0 } ? tel.DeviceName : (player.Device ?? "System Default");
        var srcRate = src?.Rate > 0 ? src.Rate : t.SampleRate;
        int? osMixRate = !exclusive
            ? (OperatingSystem.IsWindows() ? WasapiDopOutput.QuerySharedMixFormat(devName == "System Default" ? null : devName)?.SampleRate
                : OperatingSystem.IsMacOS() ? CoreAudioDopOutput.QueryCurrentNominalRate(devName == "System Default" ? null : devName)
                : null)
            : null;
        if (!exclusive)
        {
            var osMixer = OperatingSystem.IsWindows() ? "Windows WASAPI Shared Mixer"
                : OperatingSystem.IsMacOS() ? "macOS CoreAudio Mixer"
                : "Linux Audio Mixer (PipeWire / PulseAudio)";
            var mixNote = osMixRate is > 0 and var mr
                ? (mr != srcRate ? $"{osMixer} · Resampled {FmtRate(srcRate)} → {FmtRate(mr)}" : $"{osMixer} · {FmtRate(mr)}")
                : $"{osMixer} (shared / system resampling)";
            stages.Add(new SignalStage(SignalStageKind.Mixer, "OS Mixer", mixNote, SignalQuality.HighQuality));
            overall = Combine(overall, SignalQuality.HighQuality);
        }

        // 8. Output stage
        var outRate = osMixRate is > 0 and var mr2 ? mr2 : (tel is { SampleRate: > 0 } ? tel.SampleRate : srcRate);
        var driver = tel?.Driver ?? (player.OutputMode switch
        {
            AudioOutputMode.Asio => "ASIO",
            AudioOutputMode.Exclusive => OperatingSystem.IsWindows() ? "WASAPI Exclusive" : OperatingSystem.IsMacOS() ? "CoreAudio Exclusive" : "ALSA Direct",
            _ => OperatingSystem.IsWindows() ? "WASAPI Shared" : OperatingSystem.IsMacOS() ? "CoreAudio Shared" : "ALSA / PipeWire"
        });
        var fmtStr = tel is { Format.Length: > 0 } ? tel.Format : (src?.IsNativeDsd == true ? "1-bit DSD" : src?.IsDop == true ? "24-bit DoP" : "32-bit float");
        var outDetail = $"{devName} · {fmtStr} / {FmtRate(outRate)}" + (exclusive ? " (Direct)" : "");
        stages.Add(new SignalStage(SignalStageKind.Output, driver, outDetail, exclusive ? SignalQuality.Lossless : SignalQuality.HighQuality, dsp.Clipping.ClippedRecently ? "CLIPPING" : null));

        var summary = overall switch
        {
            SignalQuality.Lossless => "Bit-perfect lossless path to output",
            SignalQuality.Enhanced => player.DseeActive ? "Enhanced with DSEE Ultimate" : "Enhanced with DSP processing",
            SignalQuality.HighQuality => !exclusive ? "Resampled / mixed by OS audio mixer" : "High-quality lossy source",
            _ => "Compressed low-bitrate source"
        };

        return new SignalPathInfo(overall, summary, stages);
    }

    static string FmtRate(int hz) => hz >= 1_000_000 ? $"{hz / 1e6:0.0} MHz" : hz > 0 ? $"{hz / 1000.0:0.#} kHz" : "—";
}
