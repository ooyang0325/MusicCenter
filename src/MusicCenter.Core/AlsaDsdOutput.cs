using System.Runtime.InteropServices;
using System.Runtime.Versioning;
namespace MusicCenter.Core;

/// <summary>
/// Linux Native DSD output via ALSA (libasound.so.2) using SND_PCM_FORMAT_DSD_U32_LE/BE.
/// Falls back cleanly (throws) if libasound or hardware DSD_U32 is unavailable.
/// </summary>
internal sealed class AlsaDsdOutput : IDisposable
{
    const string Lib = "libasound.so.2";
    const int SND_PCM_STREAM_PLAYBACK = 0;
    const int SND_PCM_ACCESS_RW_INTERLEAVED = 3;
    const int SND_PCM_FORMAT_DSD_U32_LE = 50;
    const int SND_PCM_FORMAT_DSD_U32_BE = 51;

    [DllImport(Lib)] static extern int snd_pcm_open(out IntPtr pcm, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int stream, int mode);
    [DllImport(Lib)] static extern int snd_pcm_close(IntPtr pcm);
    [DllImport(Lib)] static extern int snd_pcm_prepare(IntPtr pcm);
    [DllImport(Lib)] static extern int snd_pcm_drop(IntPtr pcm);
    [DllImport(Lib)] static extern IntPtr snd_pcm_writei(IntPtr pcm, byte[] buffer, IntPtr size);
    [DllImport(Lib)] static extern int snd_pcm_recover(IntPtr pcm, int err, int silent);
    [DllImport(Lib)] static extern int snd_pcm_hw_params_malloc(out IntPtr ptr);
    [DllImport(Lib)] static extern void snd_pcm_hw_params_free(IntPtr ptr);
    [DllImport(Lib)] static extern int snd_pcm_hw_params_any(IntPtr pcm, IntPtr paramsPtr);
    [DllImport(Lib)] static extern int snd_pcm_hw_params_set_access(IntPtr pcm, IntPtr paramsPtr, int access);
    [DllImport(Lib)] static extern int snd_pcm_hw_params_set_format(IntPtr pcm, IntPtr paramsPtr, int format);
    [DllImport(Lib)] static extern int snd_pcm_hw_params_set_channels(IntPtr pcm, IntPtr paramsPtr, uint val);
    [DllImport(Lib)] static extern int snd_pcm_hw_params_set_rate(IntPtr pcm, IntPtr paramsPtr, uint val, int dir);
    [DllImport(Lib)] static extern int snd_pcm_hw_params_test_rate(IntPtr pcm, IntPtr paramsPtr, uint val, int dir);
    [DllImport(Lib)] static extern int snd_pcm_hw_params(IntPtr pcm, IntPtr paramsPtr);

    IntPtr _pcm;
    bool _bigEndian;
    Pipeline? _source;
    Thread? _thread;
    volatile bool _running, _stop;

    public static bool SupportsAutoDop(string? deviceName)
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            if (deviceName != null && (deviceName.Contains("Built-in", StringComparison.OrdinalIgnoreCase)
                || deviceName.Contains("HDMI", StringComparison.OrdinalIgnoreCase)
                || deviceName.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                || deviceName.Contains("HDA", StringComparison.OrdinalIgnoreCase)))
                return false;
            if (!Directory.Exists("/proc/asound")) return false;
            foreach (var dir in Directory.EnumerateDirectories("/proc/asound", "card*"))
            {
                if (!File.Exists(Path.Combine(dir, "usbid"))) continue;
                if (string.IsNullOrEmpty(deviceName)) return true;
                var idFile = Path.Combine(dir, "id");
                var cardId = File.Exists(idFile) ? File.ReadAllText(idFile).Trim() : "";
                if (deviceName.Contains("USB", StringComparison.OrdinalIgnoreCase) || (cardId != "" && deviceName.Contains(cardId, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }
        catch { return false; }
    }

    public static int FindBestRate(string? deviceName, int desiredRate)
    {
        if (!OperatingSystem.IsLinux() || desiredRate <= 0) return desiredRate;
        return FindBestRateLinux(deviceName, desiredRate);
    }

    [SupportedOSPlatform("linux")]
    static int FindBestRateLinux(string? deviceName, int desiredRate)
    {
        IntPtr pcm = IntPtr.Zero, hw = IntPtr.Zero;
        try
        {
            string alsaName = string.IsNullOrEmpty(deviceName) ? "default" : deviceName;
            if (snd_pcm_open(out pcm, alsaName, SND_PCM_STREAM_PLAYBACK, 0) < 0 || pcm == IntPtr.Zero) return desiredRate;
            if (snd_pcm_hw_params_malloc(out hw) < 0 || hw == IntPtr.Zero) return desiredRate;
            if (snd_pcm_hw_params_any(pcm, hw) < 0) return desiredRate;
            return DeviceOutput.RankRates(desiredRate, sr => snd_pcm_hw_params_test_rate(pcm, hw, (uint)sr, 0) == 0, 48000);
        }
        catch { return desiredRate; }
        finally
        {
            if (hw != IntPtr.Zero) snd_pcm_hw_params_free(hw);
            if (pcm != IntPtr.Zero) snd_pcm_close(pcm);
        }
    }

    public void Open(string? deviceName, int dsdRate, Pipeline source)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("ALSA Native DSD is only supported on Linux.");
        OpenLinux(deviceName, dsdRate, source);
    }

    [SupportedOSPlatform("linux")]
    void OpenLinux(string? deviceName, int dsdRate, Pipeline source)
    {
        Close();
        _source = source;
        string alsaName = string.IsNullOrEmpty(deviceName) ? "default" : deviceName;
        int err = snd_pcm_open(out _pcm, alsaName, SND_PCM_STREAM_PLAYBACK, 0);
        if (err < 0 || _pcm == IntPtr.Zero) throw new InvalidOperationException($"ALSA open '{alsaName}' failed ({err}).");

        IntPtr hw = IntPtr.Zero;
        try
        {
            if (snd_pcm_hw_params_malloc(out hw) < 0) throw new InvalidOperationException("ALSA hw_params_malloc failed.");
            if (snd_pcm_hw_params_any(_pcm, hw) < 0) throw new InvalidOperationException("ALSA hw_params_any failed.");
            if (snd_pcm_hw_params_set_access(_pcm, hw, SND_PCM_ACCESS_RW_INTERLEAVED) < 0) throw new InvalidOperationException("ALSA set_access failed.");

            if (snd_pcm_hw_params_set_format(_pcm, hw, SND_PCM_FORMAT_DSD_U32_LE) >= 0) _bigEndian = false;
            else if (snd_pcm_hw_params_set_format(_pcm, hw, SND_PCM_FORMAT_DSD_U32_BE) >= 0) _bigEndian = true;
            else throw new NotSupportedException("ALSA device does not support Native DSD (DSD_U32_LE/BE).");

            if (snd_pcm_hw_params_set_channels(_pcm, hw, 2) < 0) throw new InvalidOperationException("ALSA set_channels(2) failed.");
            uint u32Rate = (uint)(dsdRate / 32);
            if (snd_pcm_hw_params_set_rate(_pcm, hw, u32Rate, 0) < 0) throw new NotSupportedException($"ALSA device rejected DSD rate {dsdRate}.");
            if (snd_pcm_hw_params(_pcm, hw) < 0) throw new InvalidOperationException("ALSA hw_params failed.");
            snd_pcm_prepare(_pcm);
        }
        catch { Close(); throw; }
        finally { if (hw != IntPtr.Zero) snd_pcm_hw_params_free(hw); }
    }

    public void Start()
    {
        if (_pcm == IntPtr.Zero || _running) return;
        _stop = false; _running = true;
        snd_pcm_prepare(_pcm);
        _thread = new Thread(Run) { IsBackground = true, Name = "alsa-dsd", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Pause()
    {
        if (!_running) return;
        _running = false; _stop = true;
        _thread?.Join(500);
        _thread = null;
        if (_pcm != IntPtr.Zero) try { snd_pcm_drop(_pcm); } catch { }
    }

    void Run()
    {
        const int frames = 1024; // 1024 U32 frames = 4096 DSD bytes per channel
        var ch0 = new byte[frames * 4];
        var ch1 = new byte[frames * 4];
        var interleaved = new byte[frames * 8];
        while (!_stop && _running && _source is { } src)
        {
            int got = src.ReadNativeDsd(ch0, ch1);
            if (got <= 0) { Thread.Sleep(10); continue; }
            int u32Frames = (got + 3) / 4;
            for (var i = got; i < u32Frames * 4; i++) ch0[i] = ch1[i] = 0x69; // DSD silence
            for (var f = 0; f < u32Frames; f++)
            {
                int s = f * 4, d = f * 8;
                if (_bigEndian)
                {
                    interleaved[d] = ch0[s]; interleaved[d + 1] = ch0[s + 1]; interleaved[d + 2] = ch0[s + 2]; interleaved[d + 3] = ch0[s + 3];
                    interleaved[d + 4] = ch1[s]; interleaved[d + 5] = ch1[s + 1]; interleaved[d + 6] = ch1[s + 2]; interleaved[d + 7] = ch1[s + 3];
                }
                else
                {
                    interleaved[d] = ch0[s + 3]; interleaved[d + 1] = ch0[s + 2]; interleaved[d + 2] = ch0[s + 1]; interleaved[d + 3] = ch0[s];
                    interleaved[d + 4] = ch1[s + 3]; interleaved[d + 5] = ch1[s + 2]; interleaved[d + 6] = ch1[s + 1]; interleaved[d + 7] = ch1[s];
                }
            }
            int written = 0;
            while (written < u32Frames && !_stop)
            {
                var n = (int)snd_pcm_writei(_pcm, interleaved, (IntPtr)(u32Frames - written));
                if (n < 0)
                {
                    if (snd_pcm_recover(_pcm, n, 1) < 0) break;
                }
                else written += n;
            }
        }
    }

    public void Close()
    {
        Pause();
        if (_pcm != IntPtr.Zero) { try { snd_pcm_close(_pcm); } catch { } _pcm = IntPtr.Zero; }
    }

    public void Dispose() => Close();
}
