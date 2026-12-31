using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Backends.MiniAudio.Devices;
using SoundFlow.Backends.MiniAudio.Enums;
using SoundFlow.Enums;
using SoundFlow.Structs;
namespace MusicCenter.Core;

public enum AudioOutputMode { Shared, Exclusive, Asio }

public interface IAudioOutput : IDisposable
{
    AudioOutputMode Mode { get => AudioOutputMode.Shared; set { } }
    DsdMode DsdMode { get => DsdMode.Auto; set { } }
    OutputTelemetry? Telemetry => null;
    int NegotiateRate(string? device, int desiredRate, int bitDepth) => desiredRate;
    bool SupportsAutoDop(string? device) => true;
    IReadOnlyList<(string Name, bool Default)> Devices();
    /// <summary>Open the device for this rate if it is not already open.</summary>
    void Open(string? device, int rate, Pipeline source);
    void Start(); void Pause();
}

public sealed class DeviceOutput : IAudioOutput
{
    MiniAudioEngine? _engine; AudioPlaybackDevice? _dev; Feed? _feed; AsioOutput? _asio; AlsaDsdOutput? _alsaDsd; WasapiDopOutput? _wasapiDop; CoreAudioDopOutput? _coreAudioDop;
    string? _name; int _rate, _bitDepth; bool _running, _nativeDsd, _dop; AudioOutputMode _mode = AudioOutputMode.Shared; MiniAudioBackend? _backend;
    public DsdMode DsdMode { get; set; } = DsdMode.Auto;
    public OutputTelemetry? Telemetry { get; private set; }

    public AudioOutputMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            Close();
            _mode = value;
            var wantBackend = _mode == AudioOutputMode.Exclusive && OperatingSystem.IsLinux() ? MiniAudioBackend.Alsa : (MiniAudioBackend?)null;
            if (wantBackend != _backend) { _engine?.Dispose(); _engine = null; _backend = wantBackend; }
        }
    }

    MiniAudioEngine Engine => _engine ??= CreateEngine();

    MiniAudioEngine CreateEngine()
    {
        if (_backend is { } b)
        {
            try { return new MiniAudioEngine([b]); }
            catch { }
        }
        return new MiniAudioEngine();
    }

    public int NegotiateRate(string? device, int desiredRate, int bitDepth)
    {
        // Release any active Exclusive / ASIO / ALSA handle first; otherwise IsFormatSupported(EXCLUSIVE)
        // or single-client ASIO/ALSA drivers fail with AUDCLNT_E_DEVICE_IN_USE / EBUSY on track switch!
        if (_wasapiDop != null || _asio != null || _alsaDsd != null || _coreAudioDop != null) Close();
        return _mode switch
        {
            AudioOutputMode.Asio when OperatingSystem.IsWindows() => AsioOutput.FindBestRate(device, desiredRate),
            AudioOutputMode.Exclusive when OperatingSystem.IsWindows() => WasapiDopOutput.FindBestExclusiveRate(device, desiredRate, bitDepth),
            AudioOutputMode.Exclusive when OperatingSystem.IsMacOS() => CoreAudioDopOutput.FindBestRate(device, desiredRate),
            AudioOutputMode.Exclusive when OperatingSystem.IsLinux() => AlsaDsdOutput.FindBestRate(device, desiredRate),
            _ => desiredRate,
        };
    }

    /// <summary>Pick the best DAC-supported sample rate: exact native -> same clock family -> cross-family.</summary>
    internal static int RankRates(int desiredRate, Func<int, bool> supports, int? fallback = null)
    {
        if (desiredRate <= 0) return fallback ?? 48000;
        if (supports(desiredRate)) return desiredRate;

        int[] fam44 = [705600, 352800, 176400, 88200, 44100];
        int[] fam48 = [768000, 384000, 192000, 96000, 48000];
        int[] sameFam = desiredRate % 44100 == 0 ? fam44 : desiredRate % 48000 == 0 ? fam48 : [];
        foreach (var r in sameFam.Where(r => r < desiredRate)) if (supports(r)) return r;
        foreach (var r in sameFam.Where(r => r > desiredRate).Order()) if (supports(r)) return r;

        int[] all = [768000, 705600, 384000, 352800, 192000, 176400, 96000, 88200, 48000, 44100];
        foreach (var r in all.Where(r => r <= desiredRate)) if (supports(r)) return r;
        foreach (var r in all.Where(r => r > desiredRate).Order()) if (supports(r)) return r;
        return fallback ?? desiredRate;
    }

    public bool SupportsAutoDop(string? device) => _mode switch
    {
        AudioOutputMode.Asio => true,
        AudioOutputMode.Exclusive when OperatingSystem.IsWindows() => WasapiDopOutput.SupportsAutoDop(device),
        AudioOutputMode.Exclusive when OperatingSystem.IsMacOS() => CoreAudioDopOutput.SupportsAutoDop(device),
        AudioOutputMode.Exclusive when OperatingSystem.IsLinux() => AlsaDsdOutput.SupportsAutoDop(device),
        _ => false,
    };

    public IReadOnlyList<(string Name, bool Default)> Devices()
    {
        if (_mode == AudioOutputMode.Asio) return AsioOutput.ListDrivers();
        try { Engine.UpdateAudioDevicesInfo(); return Engine.PlaybackDevices.Select(d => (d.Name, d.IsDefault)).ToList(); }
        catch { return []; }
    }

    public void Open(string? device, int rate, Pipeline source)
    {
        bool wantNativeDsd = source.Current?.IsNativeDsd == true;
        bool wantDop = source.Current?.IsDop == true;
        if (!wantNativeDsd && !wantDop && source.Dsp.SdmEnabled)
        {
            if (_mode == AudioOutputMode.Asio && DsdMode is DsdMode.Auto or DsdMode.Native) wantNativeDsd = true;
            else if (_mode is AudioOutputMode.Exclusive or AudioOutputMode.Asio) wantDop = true;
        }
        int wantBits = source.Current is { DseeActive: true } ? 24 : (source.Current?.BitDepth is > 0 and var b ? b : 24);
        if ((_dev != null || _asio != null || _alsaDsd != null || _wasapiDop != null || _coreAudioDop != null) && _name == device && _rate == rate && _bitDepth == wantBits && _nativeDsd == wantNativeDsd && _dop == wantDop) return;
        Close();
        if (wantNativeDsd)
        {
            if (_mode == AudioOutputMode.Asio && OperatingSystem.IsWindows())
            {
                _asio = new AsioOutput();
                _asio.Open(device, rate, source, nativeDsd: true);
                _name = device; _rate = rate; _bitDepth = 1; _nativeDsd = true; _dop = false;
                Telemetry = new("ASIO Native DSD", device ?? "ASIO Driver", "1-bit DSD", rate, true);
                return;
            }
            if (_mode == AudioOutputMode.Exclusive && OperatingSystem.IsLinux())
            {
                _alsaDsd = new AlsaDsdOutput();
                _alsaDsd.Open(device, rate, source);
                _name = device; _rate = rate; _bitDepth = 1; _nativeDsd = true; _dop = false;
                Telemetry = new("ALSA Direct DSD", device ?? "ALSA Device", "1-bit DSD", rate, true);
                return;
            }
            throw new NotSupportedException("Native DSD requires Windows ASIO or Linux ALSA Exclusive mode.");
        }
        if (wantDop && _mode == AudioOutputMode.Shared)
            throw new NotSupportedException("DoP requires Exclusive or ASIO output mode.");
        if (_mode == AudioOutputMode.Exclusive && OperatingSystem.IsWindows())
        {
            try
            {
                _wasapiDop = new WasapiDopOutput();
                _wasapiDop.Open(device, rate, source, dop: wantDop, desiredBits: wantBits);
                _name = device; _rate = _wasapiDop.ActualRate; _bitDepth = wantDop ? 24 : _wasapiDop.ValidBits; _nativeDsd = false; _dop = wantDop;
                Telemetry = new(wantDop ? "WASAPI Exclusive (DoP)" : "WASAPI Exclusive", _wasapiDop.ResolvedDeviceName, wantDop ? "24-bit int DoP" : $"{_wasapiDop.ValidBits}-bit int", _wasapiDop.ActualRate, true);
                return;
            }
            catch
            {
                _wasapiDop?.Dispose(); _wasapiDop = null;
                if (wantDop) throw;
                // Exclusive refused (e.g. device locked by another app): fall through to Shared fallback below.
            }
        }
        if (wantDop && _mode == AudioOutputMode.Exclusive && OperatingSystem.IsMacOS())
        {
            _coreAudioDop = new CoreAudioDopOutput();
            _coreAudioDop.Open(device, rate, source);
            _name = device; _rate = rate; _bitDepth = 24; _nativeDsd = false; _dop = true;
            Telemetry = new("CoreAudio Exclusive (Hog DoP)", device ?? "Default Audio Device", "24-bit int DoP", rate, true);
            return;
        }
        if (_mode == AudioOutputMode.Asio)
        {
            _asio = new AsioOutput();
            _asio.Open(device, rate, source, nativeDsd: false, dop: wantDop);
            _name = device; _rate = rate; _bitDepth = wantBits; _nativeDsd = false; _dop = wantDop;
            Telemetry = new(wantDop ? "ASIO (DoP)" : "ASIO", device ?? "ASIO Driver", wantDop ? "24-bit int DoP" : $"{wantBits}-bit int", rate, true);
            return;
        }
        Engine.UpdateAudioDevicesInfo();
        DeviceInfo? info = null;
        foreach (var d in Engine.PlaybackDevices) if (device == null ? d.IsDefault : d.Name == device) { info = d; break; }

        var cfg = BuildConfig(_mode);
        SampleFormat[] fmts = wantDop
            ? [SampleFormat.S32, SampleFormat.S24]
            : _mode == AudioOutputMode.Exclusive
                ? wantBits switch
                {
                    <= 16 => [SampleFormat.S16, SampleFormat.S24, SampleFormat.S32, SampleFormat.F32],
                    <= 24 => [SampleFormat.S24, SampleFormat.S32, SampleFormat.F32, SampleFormat.S16],
                    _ => [SampleFormat.S32, SampleFormat.F32, SampleFormat.S24, SampleFormat.S16],
                }
                : [SampleFormat.F32];

        Exception? lastErr = null;
        if (!(_mode == AudioOutputMode.Exclusive && OperatingSystem.IsWindows()))
        foreach (var sf in fmts)
        {
            var fmt = new AudioFormat { Channels = 2, SampleRate = rate, Format = sf };
            try
            {
                if (wantDop && source.Current != null && source.Current.DopIsS24 != (sf == SampleFormat.S24))
                {
                    source.Current.DopIsS24 = sf == SampleFormat.S24;
                    source.Seek(source.Position);
                }
                _dev = Engine.InitializePlaybackDevice(info, fmt, cfg);
                _dev.MasterMixer.Volume = 1.0f;
                _feed = new Feed(Engine, fmt, source);
                _dev.MasterMixer.AddComponent(_feed);
                _name = device; _rate = rate; _bitDepth = wantBits; _nativeDsd = false; _dop = wantDop;
                var osDrv = OperatingSystem.IsWindows() ? "WASAPI" : OperatingSystem.IsMacOS() ? "CoreAudio" : "ALSA";
                var actualRate = OperatingSystem.IsMacOS()
                    ? (CoreAudioDopOutput.QueryCurrentNominalRate(info?.Name ?? device) ?? (_dev.Format.SampleRate > 0 ? _dev.Format.SampleRate : rate))
                    : (_dev.Format.SampleRate > 0 ? _dev.Format.SampleRate : rate);
                Telemetry = new($"{osDrv} {(_mode == AudioOutputMode.Exclusive ? "Exclusive" : "Shared")}", info?.Name ?? device ?? "Default Audio Device", FormatLabel(sf, wantDop), actualRate, _mode == AudioOutputMode.Exclusive);
                return;
            }
            catch (Exception e) { lastErr = e; _dev?.Dispose(); _dev = null; _feed = null; }
        }
        // CoreAudio (macOS) and some Windows/Linux devices return ShareModeNotSupport for Exclusive;
        // fall back to Shared (keeping CoreAudio AllowNominalSampleRateChange = true on macOS).
        if (_mode == AudioOutputMode.Exclusive)
        {
            var sharedCfg = BuildConfig(AudioOutputMode.Shared);
            if (OperatingSystem.IsMacOS()) sharedCfg.CoreAudio = new CoreAudioSettings { AllowNominalSampleRateChange = true };
            SampleFormat[] fallbackFmts = wantDop
                ? [SampleFormat.S32, SampleFormat.S24]
                : [SampleFormat.F32, SampleFormat.S32, SampleFormat.S24, SampleFormat.S16];
            foreach (var sf in fallbackFmts)
            {
                var fmt = new AudioFormat { Channels = 2, SampleRate = rate, Format = sf };
                try
                {
                    if (wantDop && source.Current != null && source.Current.DopIsS24 != (sf == SampleFormat.S24))
                    {
                        source.Current.DopIsS24 = sf == SampleFormat.S24;
                        source.Seek(source.Position);
                    }
                    _dev = Engine.InitializePlaybackDevice(info, fmt, sharedCfg);
                    _dev.MasterMixer.Volume = 1.0f;
                    _feed = new Feed(Engine, fmt, source);
                    _dev.MasterMixer.AddComponent(_feed);
                    _name = device; _rate = rate; _bitDepth = wantBits; _nativeDsd = false; _dop = wantDop;
                    var osDrv = OperatingSystem.IsWindows() ? "WASAPI" : OperatingSystem.IsMacOS() ? "CoreAudio" : "ALSA";
                    var actualRate = OperatingSystem.IsMacOS()
                        ? (CoreAudioDopOutput.QueryCurrentNominalRate(info?.Name ?? device) ?? (_dev.Format.SampleRate > 0 ? _dev.Format.SampleRate : rate))
                        : (_dev.Format.SampleRate > 0 ? _dev.Format.SampleRate : rate);
                    Telemetry = new($"{osDrv} Shared (Fallback)", info?.Name ?? device ?? "Default Audio Device", FormatLabel(sf, wantDop), actualRate, false);
                    return;
                }
                catch (Exception e) { lastErr = e; _dev?.Dispose(); _dev = null; _feed = null; }
            }
        }
        throw lastErr ?? new InvalidOperationException("Failed to initialize audio device.");
    }

    static string FormatLabel(SampleFormat sf, bool dop) => dop ? "24-bit int DoP" : sf switch
    {
        SampleFormat.S16 => "16-bit int",
        SampleFormat.S24 => "24-bit int",
        SampleFormat.S32 => "32-bit int",
        SampleFormat.F32 => "32-bit float",
        _ => sf.ToString()
    };

    static MiniAudioDeviceConfig BuildConfig(AudioOutputMode mode)
    {
        var cfg = new MiniAudioDeviceConfig { PeriodSizeInMilliseconds = 20, Periods = 3 };
        if (mode == AudioOutputMode.Exclusive)
        {
            cfg.Playback = new DeviceSubConfig { ShareMode = ShareMode.Exclusive };
            if (OperatingSystem.IsWindows())
                cfg.Wasapi = new WasapiSettings { Usage = WasapiUsage.ProAudio, NoAutoConvertSRC = true, NoDefaultQualitySRC = true, NoAutoStreamRouting = true, NoHardwareOffloading = true };
            else if (OperatingSystem.IsMacOS())
                cfg.CoreAudio = new CoreAudioSettings { AllowNominalSampleRateChange = true };
            else if (OperatingSystem.IsLinux())
                cfg.Alsa = new AlsaSettings { NoAutoFormat = true, NoAutoChannels = true, NoAutoResample = true };
        }
        return cfg;
    }

    public void Start()
    {
        if (_coreAudioDop != null && !_running) { _coreAudioDop.Start(); _running = true; return; }
        if (_wasapiDop != null && !_running) { _wasapiDop.Start(); _running = true; return; }
        if (_alsaDsd != null && !_running) { _alsaDsd.Start(); _running = true; return; }
        if (_asio != null && !_running) { _asio.Start(); _running = true; return; }
        if (_dev != null && !_running) { _dev.Start(); _running = true; }
    }
    public void Pause()
    {
        if (_coreAudioDop != null && _running) { _coreAudioDop.Pause(); _running = false; return; }
        if (_wasapiDop != null && _running) { _wasapiDop.Pause(); _running = false; return; }
        if (_alsaDsd != null && _running) { _alsaDsd.Pause(); _running = false; return; }
        if (_asio != null && _running) { _asio.Pause(); _running = false; return; }
        if (_dev != null && _running) { _dev.Stop(); _running = false; }
    }

    void Close()
    {
        Pause();
        if (_coreAudioDop != null) { _coreAudioDop.Dispose(); _coreAudioDop = null; }
        if (_wasapiDop != null) { _wasapiDop.Dispose(); _wasapiDop = null; }
        if (_alsaDsd != null) { _alsaDsd.Dispose(); _alsaDsd = null; }
        if (_asio != null) { _asio.Dispose(); _asio = null; }
        if (_feed != null) _dev?.MasterMixer.RemoveComponent(_feed);
        _dev?.Dispose(); _feed?.Dispose(); _dev = null; _feed = null;
        _nativeDsd = false; _dop = false; _bitDepth = 0;
    }
    public void Dispose() { Close(); _engine?.Dispose(); _engine = null; }

    sealed class Feed(AudioEngine e, AudioFormat f, Pipeline p) : SoundComponent(e, f)
    {
        public override string Name { get; set; } = "Music Center";
        protected override void GenerateAudio(Span<float> buffer, int channels) => p.Read(buffer);
    }
}
