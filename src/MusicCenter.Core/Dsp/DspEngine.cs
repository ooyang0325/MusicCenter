namespace MusicCenter.Core;

public sealed class DspSettings
{
    public bool HeadroomEnabled { get; set; }
    public double HeadroomDb { get; set; } = -3.0;

    public bool LimiterEnabled { get; set; }
    public double LimiterThresholdDb { get; set; } = -0.1;

    public bool PeqEnabled { get; set; }
    public double PeqPreampDb { get; set; } = 0.0;
    public List<PeqBand> PeqBands { get; set; } = [];

    public bool RiaaEnabled { get; set; }
    public bool RiaaSubsonic20Hz { get; set; }

    public CleanupFilterMode CleanupFilter { get; set; } = CleanupFilterMode.Off;
    public bool CleanupSkipDsd { get; set; } = true;

    public CrossfeedPreset CrossfeedPreset { get; set; } = CrossfeedPreset.Off;
    public int CrossfeedFcut { get; set; } = 700;
    public double CrossfeedFeedDb { get; set; } = 4.5;

    public bool ConvolutionEnabled { get; set; }
    public string ConvolutionIrPath { get; set; } = "";
    public double ConvolutionGainDb { get; set; } = 0.0;

    public bool SpeakerSetupEnabled { get; set; }
    public double MixLL { get; set; } = 1.0;
    public double MixRL { get; set; } = 0.0;
    public double MixLR { get; set; } = 0.0;
    public double MixRR { get; set; } = 1.0;
    public double LeftGainDb { get; set; } = 0.0;
    public double RightGainDb { get; set; } = 0.0;
    public bool InvertLeft { get; set; }
    public bool InvertRight { get; set; }
    public double LeftDistanceCm { get; set; } = 0.0;
    public double RightDistanceCm { get; set; } = 0.0;

    public ResamplerFilter ResamplerFilter { get; set; } = ResamplerFilter.Sinc;
    public ResamplerTargetMode ResamplerTarget { get; set; } = ResamplerTargetMode.Off;
    public int ResamplerFixedRate { get; set; } = 96000;

    public DitherType Dither { get; set; } = DitherType.None;
    public NoiseShaperType NoiseShaper { get; set; } = NoiseShaperType.None;

    public DsdPcmNoiseFilter DsdNoiseFilter { get; set; } = DsdPcmNoiseFilter.Normal50k;

    public SdmModulatorType SdmModulator { get; set; } = SdmModulatorType.Off;
    public SdmRate SdmTargetRate { get; set; } = SdmRate.Dsd64;

    public LoudnessMode LoudnessMode { get; set; } = LoudnessMode.Off;
    public double TargetLufs { get; set; } = -14.0;
    public bool PreventLoudnessClipping { get; set; } = true;

    public bool AdaptiveLoudnessEnabled { get; set; }
    public double AdaptiveBassSteepness { get; set; } = 1.0;
    public double AdaptiveTrebleSteepness { get; set; } = 1.0;
    public double AdaptiveMaxBoostDb { get; set; } = 12.0;

    public DcPhaseLinearizerMode DcPhaseMode { get; set; } = DcPhaseLinearizerMode.Off;
    public DcPhaseChannelMode DcPhaseChannelMode { get; set; } = DcPhaseChannelMode.Independent;

    public VinylProcessorMode VinylMode { get; set; } = VinylProcessorMode.Off;
}

/// <summary>
/// Unified 64-bit floating-point DSP engine executing the fixed audiophile signal chain.
/// </summary>
public sealed class DspEngine
{
    private readonly object _gate = new();
    private string _loadedIrPath = "";
    private int _sampleRate;
    private bool _isDsdSource;
    private double _replayGainLinear = 1.0;
    private double _volGain = 1.0;
    private bool _volInitialized;

    public CleanupFilter Cleanup { get; } = new();
    public RiaaEqualizer Riaa { get; } = new();
    public HeadroomProcessor Headroom { get; } = new();
    public ParametricEq ParametricEq { get; } = new();
    public FirConvolutionEngine Convolution { get; } = new();
    public Bs2bCrossfeed Crossfeed { get; } = new();
    public Iso226AdaptiveLoudness AdaptiveLoudness { get; } = new();
    public SpeakerSetupProcessor SpeakerSetup { get; } = new();
    public DcPhaseLinearizer DcPhase { get; } = new();
    public VinylProcessor Vinyl { get; } = new();
    public SmoothRampLimiter Limiter { get; } = new();
    public DitherNoiseShaper Dither { get; } = new();
    public ClippingDetector Clipping { get; } = new();
    public SdmModulator Sdm { get; } = new();

    public DspSettings CurrentSettings { get; private set; } = new();

    public double ReplayGainLinear
    {
        get => Volatile.Read(ref _replayGainLinear);
        set => Volatile.Write(ref _replayGainLinear, value);
    }

    public bool SdmEnabled => CurrentSettings.SdmModulator != SdmModulatorType.Off;
    public bool IsDsdSource => _isDsdSource;

    public bool HasActivePcmDsp
    {
        get
        {
            var s = CurrentSettings;
            return s.CleanupFilter != CleanupFilterMode.Off
                || s.RiaaEnabled
                || ((s.LoudnessMode == LoudnessMode.EbuR128Track || s.LoudnessMode == LoudnessMode.EbuR128Album)
                    && Math.Abs(ReplayGainLinear - 1.0) > 1e-9)
                || s.HeadroomEnabled
                || s.PeqEnabled
                || (s.ConvolutionEnabled && Convolution.IrTaps > 0)
                || s.CrossfeedPreset != CrossfeedPreset.Off
                || s.AdaptiveLoudnessEnabled
                || s.SpeakerSetupEnabled
                || s.DcPhaseMode != DcPhaseLinearizerMode.Off
                || s.VinylMode != VinylProcessorMode.Off
                || s.LimiterEnabled
                || s.Dither != DitherType.None
                || s.NoiseShaper != NoiseShaperType.None;
        }
    }

    public DspEngine()
    {
        ApplySettings(CurrentSettings);
    }

    public void ApplySettings(DspSettings cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        lock (_gate)
        {
            CurrentSettings = cfg;

            Cleanup.Mode = cfg.CleanupFilter;
            Cleanup.SkipForDsd = cfg.CleanupSkipDsd;

            Riaa.Enabled = cfg.RiaaEnabled;
            Riaa.Subsonic20Hz = cfg.RiaaSubsonic20Hz;

            Headroom.Enabled = cfg.HeadroomEnabled;
            Headroom.GainDb = cfg.HeadroomDb;

            ParametricEq.Set(cfg.PeqEnabled, cfg.PeqPreampDb, cfg.PeqBands);

            Convolution.Enabled = cfg.ConvolutionEnabled;
            Convolution.GainDb = cfg.ConvolutionGainDb;
            if (cfg.ConvolutionEnabled && !string.IsNullOrEmpty(cfg.ConvolutionIrPath))
            {
                if (!string.Equals(_loadedIrPath, cfg.ConvolutionIrPath, StringComparison.OrdinalIgnoreCase))
                {
                    try { Convolution.LoadWav(cfg.ConvolutionIrPath); } catch { }
                    _loadedIrPath = cfg.ConvolutionIrPath;
                }
            }
            else if (string.IsNullOrEmpty(cfg.ConvolutionIrPath))
            {
                _loadedIrPath = "";
            }

            Crossfeed.Set(cfg.CrossfeedPreset, cfg.CrossfeedFcut, cfg.CrossfeedFeedDb);

            AdaptiveLoudness.Enabled = cfg.AdaptiveLoudnessEnabled;
            AdaptiveLoudness.BassSteepness = cfg.AdaptiveBassSteepness;
            AdaptiveLoudness.TrebleSteepness = cfg.AdaptiveTrebleSteepness;
            AdaptiveLoudness.MaxBoostDb = cfg.AdaptiveMaxBoostDb;

            SpeakerSetup.Enabled = cfg.SpeakerSetupEnabled;
            SpeakerSetup.MixLL = cfg.MixLL;
            SpeakerSetup.MixRL = cfg.MixRL;
            SpeakerSetup.MixLR = cfg.MixLR;
            SpeakerSetup.MixRR = cfg.MixRR;
            SpeakerSetup.LeftGainDb = cfg.LeftGainDb;
            SpeakerSetup.RightGainDb = cfg.RightGainDb;
            SpeakerSetup.InvertLeft = cfg.InvertLeft;
            SpeakerSetup.InvertRight = cfg.InvertRight;
            SpeakerSetup.LeftDistanceCm = cfg.LeftDistanceCm;
            SpeakerSetup.RightDistanceCm = cfg.RightDistanceCm;

            DcPhase.Set(cfg.DcPhaseMode, cfg.DcPhaseChannelMode);
            Vinyl.Set(cfg.VinylMode);

            Limiter.Enabled = cfg.LimiterEnabled;
            Limiter.ThresholdDb = cfg.LimiterThresholdDb;

            Dither.Dither = cfg.Dither;
            Dither.NoiseShaper = cfg.NoiseShaper;

            if (cfg.SdmModulator != SdmModulatorType.Off && _sampleRate > 0)
                Sdm.Configure(_sampleRate, cfg.SdmTargetRate, cfg.SdmModulator);
        }
    }

    public void Configure(int sampleRate, bool isDsdSource = false)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        lock (_gate)
        {
            _sampleRate = sampleRate;
            _isDsdSource = isDsdSource;

            Cleanup.Configure(sampleRate, isDsdSource);
            Riaa.Configure(sampleRate);
            ParametricEq.Configure(sampleRate);
            Convolution.Configure(sampleRate);
            Crossfeed.Configure(sampleRate);
            AdaptiveLoudness.Configure(sampleRate);
            SpeakerSetup.Configure(sampleRate);
            DcPhase.Configure(sampleRate);
            Vinyl.Configure(sampleRate);
            Limiter.Configure(sampleRate);
            Dither.Configure(sampleRate);
            Clipping.Reset();
            _volInitialized = false;

            if (CurrentSettings.SdmModulator != SdmModulatorType.Off)
                Sdm.Configure(sampleRate, CurrentSettings.SdmTargetRate, CurrentSettings.SdmModulator);
        }
    }

    public void ProcessDouble(Span<double> interleaved, double volumeLinear, bool applyDitherInPlace = false, int targetBits = 24)
    {
        if (interleaved.IsEmpty)
            return;

        var cfg = CurrentSettings;

        // 1. Cleanup
        Cleanup.Process(interleaved);

        // 2. RIAA
        Riaa.Process(interleaved);

        // 3. EBU R128 ReplayGain
        if (cfg.LoudnessMode == LoudnessMode.EbuR128Track || cfg.LoudnessMode == LoudnessMode.EbuR128Album)
        {
            double rg = ReplayGainLinear;
            if (Math.Abs(rg - 1.0) > 1e-12)
            {
                for (int i = 0; i < interleaved.Length; i++)
                    interleaved[i] *= rg;
            }
        }

        // 4. Headroom
        Headroom.Process(interleaved);

        // 5. Parametric EQ
        ParametricEq.Process(interleaved);

        // 6. FIR Convolution
        Convolution.Process(interleaved);

        // 7. BS2B Crossfeed
        Crossfeed.Process(interleaved);

        // 8. ISO 226 Adaptive Loudness
        AdaptiveLoudness.Process(interleaved, volumeLinear);

        // 9. Speaker Setup
        SpeakerSetup.Process(interleaved);

        // 9b. DC Phase Linearizer (Low-Frequency Phase Shaper)
        DcPhase.Process(interleaved);

        // 9c. Vinyl Processor
        Vinyl.Process(interleaved);

        // 10. Smooth Ramp Limiter
        Limiter.Process(interleaved);

        // 11. Digital Volume (smoothly ramped per frame in 64-bit double)
        if (!_volInitialized)
        {
            _volGain = volumeLinear;
            _volInitialized = true;
        }

        if (interleaved.Length >= 2)
        {
            if (Math.Abs(_volGain - volumeLinear) > 1e-12)
            {
                int frames = interleaved.Length / 2;
                double g = _volGain;
                double step = (volumeLinear - g) / frames;
                for (int i = 0; i + 1 < interleaved.Length; i += 2)
                {
                    g += step;
                    interleaved[i] *= g;
                    interleaved[i + 1] *= g;
                }
                _volGain = volumeLinear;
            }
            else if (Math.Abs(volumeLinear - 1.0) > 1e-12)
            {
                for (int i = 0; i < interleaved.Length; i++)
                    interleaved[i] *= volumeLinear;
            }
        }

        // 12. Clipping inspection & optional in-place Dither/NoiseShaping
        Clipping.Inspect(interleaved);
        if (applyDitherInPlace && (cfg.Dither != DitherType.None || cfg.NoiseShaper != NoiseShaperType.None))
            Dither.ProcessInPlace(interleaved, targetBits);
    }
}
