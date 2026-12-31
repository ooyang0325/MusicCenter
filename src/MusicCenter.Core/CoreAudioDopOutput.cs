using System.Runtime.InteropServices;
using System.Runtime.Versioning;
namespace MusicCenter.Core;

/// <summary>
/// Pure-integer macOS CoreAudio DoP output using Hog Mode and non-mixable Integer Mode.
/// Bypasses both SoundFlow and CoreAudio's float32 mixer so 0x05/0xFA DoP markers reach USB DACs bit-exactly.
/// </summary>
internal sealed class CoreAudioDopOutput : IDisposable
{
    const string CoreAudioLib = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    const uint SystemObject = 1;
    const uint ScopeGlobal = 0x676C6F62; // 'glob'
    const uint ScopeOutput = 0x6F757470; // 'outp'
    const uint ElementMain = 0;

    const uint PropDevices = 0x64657623;                  // 'dev#'
    const uint PropDefaultOutputDevice = 0x644F7574;      // 'dOut'
    const uint PropObjectName = 0x6C6E616D;               // 'lnam'
    const uint PropNominalSampleRate = 0x6E737274;        // 'nsrt'
    const uint PropAvailableNominalSampleRates = 0x6E737223; // 'nsr#'
    const uint PropTransportType = 0x7472616E;          // 'tran'
    const uint TransportBuiltIn = 0x626C746E;           // 'bltn'
    const uint TransportBluetooth = 0x626C7565;         // 'blue'
    const uint TransportBluetoothLE = 0x626C6561;       // 'blea'
    const uint TransportAirPlay = 0x61697270;           // 'airp'
    const uint TransportVirtual = 0x76697274;           // 'virt'
    const uint PropHogMode = 0x6F696E6B;                  // 'oink'
    const uint PropStreams = 0x73746D23;                  // 'stm#'
    const uint PropPhysicalFormat = 0x70667420;           // 'pft '
    const uint PropAvailablePhysicalFormats = 0x70667461; // 'pfta'

    const uint FormatLinearPcm = 0x6C70636D;              // 'lpcm'
    const uint FlagIsSignedInteger = 1u << 2;
    const uint FlagIsPacked = 1u << 3;
    const uint FlagIsAlignedHigh = 1u << 4;
    const uint FlagIsNonMixable = 1u << 6;

    const uint CFStringEncodingUtf8 = 0x08000100;

    [StructLayout(LayoutKind.Sequential)]
    struct AudioObjectPropertyAddress
    {
        public uint Selector;
        public uint Scope;
        public uint Element;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioStreamBasicDescription
    {
        public double SampleRate;
        public uint FormatID;
        public uint FormatFlags;
        public uint BytesPerPacket;
        public uint FramesPerPacket;
        public uint BytesPerFrame;
        public uint ChannelsPerFrame;
        public uint BitsPerChannel;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioValueRange
    {
        public double Minimum;
        public double Maximum;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioStreamRangedDescription
    {
        public AudioStreamBasicDescription Format;
        public AudioValueRange SampleRateRange;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioBuffer
    {
        public uint NumberChannels;
        public uint DataByteSize;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioBufferList
    {
        public uint NumberBuffers;
        public AudioBuffer FirstBuffer;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int AudioDeviceIOProc(
        uint inDevice,
        IntPtr inNow,
        IntPtr inInputData,
        IntPtr inInputTime,
        IntPtr outOutputData,
        IntPtr inOutputTime,
        IntPtr inClientData);

    [DllImport(CoreAudioLib)]
    static extern int AudioObjectGetPropertyDataSize(uint objectID, ref AudioObjectPropertyAddress address, uint qualifierDataSize, IntPtr qualifierData, out uint dataSize);

    [DllImport(CoreAudioLib)]
    static extern int AudioObjectGetPropertyData(uint objectID, ref AudioObjectPropertyAddress address, uint qualifierDataSize, IntPtr qualifierData, ref uint dataSize, IntPtr data);

    [DllImport(CoreAudioLib)]
    static extern int AudioObjectSetPropertyData(uint objectID, ref AudioObjectPropertyAddress address, uint qualifierDataSize, IntPtr qualifierData, uint dataSize, IntPtr data);

    [DllImport(CoreAudioLib)]
    static extern int AudioDeviceCreateIOProcID(uint device, AudioDeviceIOProc proc, IntPtr clientData, out IntPtr ioProcID);

    [DllImport(CoreAudioLib)]
    static extern int AudioDeviceDestroyIOProcID(uint device, IntPtr ioProcID);

    [DllImport(CoreAudioLib)]
    static extern int AudioDeviceStart(uint device, IntPtr ioProcID);

    [DllImport(CoreAudioLib)]
    static extern int AudioDeviceStop(uint device, IntPtr ioProcID);

    [DllImport(CoreFoundationLib)]
    static extern nint CFStringGetLength(IntPtr theString);

    [DllImport(CoreFoundationLib)]
    static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);

    [DllImport(CoreFoundationLib)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool CFStringGetCString(IntPtr theString, byte[] buffer, nint bufferSize, uint encoding);

    [DllImport(CoreFoundationLib)]
    static extern void CFRelease(IntPtr cf);

    uint _deviceId, _streamId;
    bool _ownsHog, _savedFormatValid;
    AudioStreamBasicDescription _savedFormat;
    AudioDeviceIOProc? _ioProc;
    IntPtr _ioProcId;
    Pipeline? _source;
    byte _silenceMarker = 0x05;
    bool _shiftRight8;
    int[] _scratch = [];
    volatile bool _running;

    public static bool SupportsAutoDop(string? deviceName)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        try
        {
            uint devId = FindDevice(deviceName);
            if (devId == 0) return false;
            if (!GetProperty(devId, PropTransportType, ScopeGlobal, out uint transport))
                return false;
            return transport is not (TransportBuiltIn or TransportBluetooth or TransportBluetoothLE or TransportAirPlay or TransportVirtual);
        }
        catch { return false; }
    }

    public void Open(string? deviceName, int rate, Pipeline source)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        OpenMac(deviceName, rate, source);
    }

    [SupportedOSPlatform("macos")]
    void OpenMac(string? deviceName, int rate, Pipeline source)
    {
        Close();
        _source = source;
        _silenceMarker = 0x05;

        uint devId = FindDevice(deviceName);
        if (devId == 0) throw new InvalidOperationException($"CoreAudio output device not found: {deviceName ?? "(default)"}.");
        _deviceId = devId;

        try
        {
            // 1. Acquire Hog Mode so CoreAudio bypasses the shared float32 system mixer.
            int pid = Environment.ProcessId;
            if (!SetProperty(devId, PropHogMode, ScopeGlobal, ref pid))
                throw new InvalidOperationException("Failed to acquire CoreAudio Hog Mode (device may be in use by another app).");
            _ownsHog = true;

            // 2. Find primary output stream and save its current physical format for restore on Close().
            uint streamId = GetFirstOutputStream(devId);
            if (streamId == 0) throw new InvalidOperationException("CoreAudio device has no output stream.");
            _streamId = streamId;

            if (GetProperty(streamId, PropPhysicalFormat, ScopeGlobal, out AudioStreamBasicDescription curFmt))
            {
                _savedFormat = curFmt;
                _savedFormatValid = true;
            }

            // 3. Pick a non-mixable 2-channel Integer Mode physical format at the exact DoP rate (prefer Int32, fallback Int24 in 32-bit container).
            if (!TryFindIntegerDopFormat(streamId, rate, out AudioStreamBasicDescription targetFmt))
                throw new NotSupportedException($"Device does not support Integer Mode DoP at {rate} Hz.");

            // 4. Switch nominal sample rate first and wait for the USB DAC to lock.
            double targetRate = rate;
            if (GetProperty(devId, PropNominalSampleRate, ScopeGlobal, out double curRate) && Math.Abs(curRate - targetRate) > 1.0)
            {
                if (!SetProperty(devId, PropNominalSampleRate, ScopeGlobal, ref targetRate))
                    throw new InvalidOperationException($"Failed to set CoreAudio nominal sample rate to {rate} Hz.");
                WaitForSampleRate(devId, targetRate, 2000);
            }

            // 5. Switch physical stream format to non-mixable integer (32-bit or 24-bit in 32-bit frame).
            if (!SetProperty(streamId, PropPhysicalFormat, ScopeGlobal, ref targetFmt))
                throw new InvalidOperationException($"Failed to set CoreAudio Integer Mode physical format ({targetFmt.BitsPerChannel}-bit @ {rate} Hz).");
            WaitForPhysicalFormat(streamId, targetFmt, 1500);
            _shiftRight8 = targetFmt.BitsPerChannel == 24 && (targetFmt.FormatFlags & FlagIsAlignedHigh) == 0;

            // 6. Stop background float decoding only for native DoP files (PCM->DSD SDM needs the PCM decode thread).
            if (source.Current?.IsDop == true)
                source.EnableDirectDop();

            // 7. Register IOProc callback (keep delegate rooted on instance).
            _ioProc = RenderCallback;
            int st = AudioDeviceCreateIOProcID(devId, _ioProc, IntPtr.Zero, out _ioProcId);
            if (st != 0 || _ioProcId == IntPtr.Zero)
                throw new InvalidOperationException($"AudioDeviceCreateIOProcID failed ({st}).");
        }
        catch
        {
            Close();
            throw;
        }
    }

    int RenderCallback(
        uint inDevice,
        IntPtr inNow,
        IntPtr inInputData,
        IntPtr inInputTime,
        IntPtr outOutputData,
        IntPtr inOutputTime,
        IntPtr inClientData)
    {
        try
        {
            if (outOutputData == IntPtr.Zero) return 0;
            var list = Marshal.ReadIntPtr(outOutputData); // not used directly; read AudioBufferList header
            _ = list;
            uint numBufs = (uint)Marshal.ReadInt32(outOutputData, 0);
            if (numBufs == 0) return 0;

            int bufOffset = 8; // uint NumberBuffers (4) + 4 bytes alignment on 64-bit macOS
            uint dataByteSize = (uint)Marshal.ReadInt32(outOutputData, bufOffset + 4);
            IntPtr dataPtr = Marshal.ReadIntPtr(outOutputData, bufOffset + 8);
            if (dataPtr == IntPtr.Zero || dataByteSize < 8) return 0;

            int samples = (int)(dataByteSize / 4); // interleaved Int32 stereo (L, R, ...)
            int frames = samples / 2;
            if (frames <= 0) return 0;

            if (_scratch.Length < frames * 2) _scratch = new int[frames * 2];
            var span = _scratch.AsSpan(0, frames * 2);

            int got = _source?.ReadDopInt32(span) ?? 0;
            if (got < frames * 2)
            {
                // Fill remaining frames with valid DoP silence (0x69 bytes + alternating 0x05/0xFA markers)
                // so USB DACs stay cleanly locked during seeks/end-of-stream instead of seeing 0x00 PCM.
                for (int f = got / 2; f < frames; f++)
                {
                    int w = (_silenceMarker << 24) | 0x00696900;
                    span[2 * f] = w;
                    span[2 * f + 1] = w;
                    _silenceMarker = _silenceMarker == 0x05 ? (byte)0xFA : (byte)0x05;
                }
            }
            else if (frames > 0)
            {
                // Keep silence marker phase aligned with the last emitted DoP marker.
                byte last = (byte)((span[(frames - 1) * 2] >> 24) & 0xFF);
                if (last is 0x05 or 0xFA) _silenceMarker = last == 0x05 ? (byte)0xFA : (byte)0x05;
            }

            if (_shiftRight8)
            {
                for (int i = 0; i < frames * 2; i++) span[i] >>= 8;
            }

            Marshal.Copy(_scratch, 0, dataPtr, frames * 2);
        }
        catch
        {
            // Never unwind managed exceptions into CoreAudio realtime thread.
        }
        return 0;
    }

    public void Start()
    {
        if (_deviceId == 0 || _ioProcId == IntPtr.Zero || _running) return;
        int st = AudioDeviceStart(_deviceId, _ioProcId);
        if (st == 0) _running = true;
    }

    public void Pause()
    {
        if (_deviceId == 0 || _ioProcId == IntPtr.Zero || !_running) return;
        AudioDeviceStop(_deviceId, _ioProcId);
        _running = false;
    }

    void Close()
    {
        Pause();
        if (_deviceId != 0 && _ioProcId != IntPtr.Zero)
        {
            AudioDeviceDestroyIOProcID(_deviceId, _ioProcId);
            _ioProcId = IntPtr.Zero;
        }
        _ioProc = null;

        if (_streamId != 0 && _savedFormatValid)
        {
            var fmt = _savedFormat;
            SetProperty(_streamId, PropPhysicalFormat, ScopeGlobal, ref fmt);
            _savedFormatValid = false;
        }
        _streamId = 0;

        if (_deviceId != 0 && _ownsHog)
        {
            int release = -1;
            SetProperty(_deviceId, PropHogMode, ScopeGlobal, ref release);
            _ownsHog = false;
        }
        _deviceId = 0;
    }

    public void Dispose() => Close();

    public static int? QueryCurrentNominalRate(string? deviceName)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            uint devId = FindDevice(deviceName);
            if (devId == 0) return null;
            return GetProperty(devId, PropNominalSampleRate, ScopeGlobal, out double sr) && sr > 0 ? (int)Math.Round(sr) : null;
        }
        catch { return null; }
    }

    public static int FindBestRate(string? deviceName, int desiredRate)
    {
        if (!OperatingSystem.IsMacOS() || desiredRate <= 0) return desiredRate;
        return FindBestRateMac(deviceName, desiredRate);
    }

    [SupportedOSPlatform("macos")]
    static int FindBestRateMac(string? deviceName, int desiredRate)
    {
        try
        {
            uint devId = FindDevice(deviceName);
            if (devId == 0) return desiredRate;
            int? curRate = GetProperty(devId, PropNominalSampleRate, ScopeGlobal, out double sr0) && sr0 > 0 ? (int)Math.Round(sr0) : null;
            var addr = new AudioObjectPropertyAddress { Selector = PropAvailableNominalSampleRates, Scope = ScopeGlobal, Element = ElementMain };
            if (AudioObjectGetPropertyDataSize(devId, ref addr, 0, IntPtr.Zero, out uint size) != 0 || size == 0) return curRate ?? desiredRate;
            int count = (int)(size / (uint)Marshal.SizeOf<AudioValueRange>());
            if (count <= 0) return curRate ?? desiredRate;
            var ranges = new AudioValueRange[count];
            var h = GCHandle.Alloc(ranges, GCHandleType.Pinned);
            try
            {
                if (AudioObjectGetPropertyData(devId, ref addr, 0, IntPtr.Zero, ref size, h.AddrOfPinnedObject()) != 0)
                    return curRate ?? desiredRate;
            }
            finally { h.Free(); }
            return DeviceOutput.RankRates(desiredRate, sr => ranges.Any(r => sr >= r.Minimum - 0.5 && sr <= r.Maximum + 0.5), curRate);
        }
        catch { return desiredRate; }
    }

    static uint FindDevice(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return GetProperty(SystemObject, PropDefaultOutputDevice, ScopeGlobal, out uint defId) ? defId : 0;
        }
        var addr = new AudioObjectPropertyAddress { Selector = PropDevices, Scope = ScopeGlobal, Element = ElementMain };
        if (AudioObjectGetPropertyDataSize(SystemObject, ref addr, 0, IntPtr.Zero, out uint size) != 0 || size == 0) return 0;
        int count = (int)(size / sizeof(uint));
        var ids = new uint[count];
        var handle = GCHandle.Alloc(ids, GCHandleType.Pinned);
        try
        {
            if (AudioObjectGetPropertyData(SystemObject, ref addr, 0, IntPtr.Zero, ref size, handle.AddrOfPinnedObject()) != 0) return 0;
        }
        finally { handle.Free(); }

        foreach (var id in ids)
        {
            if (string.Equals(GetDeviceName(id), name, StringComparison.Ordinal)) return id;
        }
        return 0;
    }

    static string? GetDeviceName(uint deviceId)
    {
        if (!GetProperty(deviceId, PropObjectName, ScopeGlobal, out IntPtr cfStr) || cfStr == IntPtr.Zero) return null;
        try
        {
            nint len = CFStringGetLength(cfStr);
            nint maxBytes = CFStringGetMaximumSizeForEncoding(len, CFStringEncodingUtf8) + 1;
            var buf = new byte[maxBytes];
            if (!CFStringGetCString(cfStr, buf, maxBytes, CFStringEncodingUtf8)) return null;
            int nul = Array.IndexOf(buf, (byte)0);
            return System.Text.Encoding.UTF8.GetString(buf, 0, nul >= 0 ? nul : buf.Length);
        }
        finally { CFRelease(cfStr); }
    }

    static uint GetFirstOutputStream(uint deviceId)
    {
        var addr = new AudioObjectPropertyAddress { Selector = PropStreams, Scope = ScopeOutput, Element = ElementMain };
        if (AudioObjectGetPropertyDataSize(deviceId, ref addr, 0, IntPtr.Zero, out uint size) != 0 || size < sizeof(uint)) return 0;
        var ids = new uint[size / sizeof(uint)];
        var handle = GCHandle.Alloc(ids, GCHandleType.Pinned);
        try
        {
            if (AudioObjectGetPropertyData(deviceId, ref addr, 0, IntPtr.Zero, ref size, handle.AddrOfPinnedObject()) != 0) return 0;
            return ids[0];
        }
        finally { handle.Free(); }
    }

    static bool TryFindIntegerDopFormat(uint streamId, int rate, out AudioStreamBasicDescription best)
    {
        best = default;
        var addr = new AudioObjectPropertyAddress { Selector = PropAvailablePhysicalFormats, Scope = ScopeGlobal, Element = ElementMain };
        if (AudioObjectGetPropertyDataSize(streamId, ref addr, 0, IntPtr.Zero, out uint size) != 0 || size == 0) return false;
        int structSize = Marshal.SizeOf<AudioStreamRangedDescription>();
        int count = (int)(size / structSize);
        if (count <= 0) return false;

        var raw = Marshal.AllocHGlobal((int)size);
        try
        {
            if (AudioObjectGetPropertyData(streamId, ref addr, 0, IntPtr.Zero, ref size, raw) != 0) return false;
            int bestScore = -1;
            for (int i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<AudioStreamRangedDescription>(raw + i * structSize);
                var f = r.Format;
                if (f.FormatID != FormatLinearPcm) continue;
                if (f.ChannelsPerFrame != 2) continue;
                if (f.BytesPerFrame != 8) continue; // 2ch * 32-bit container so PackDopInt32 writes bits 31..8 directly
                if ((f.FormatFlags & FlagIsSignedInteger) == 0) continue;
                if (rate < r.SampleRateRange.Minimum - 1.0 || rate > r.SampleRateRange.Maximum + 1.0) continue;
                if (f.BitsPerChannel is not (32 or 24)) continue;

                bool nonMixable = (f.FormatFlags & FlagIsNonMixable) != 0;
                bool alignedHigh = (f.FormatFlags & FlagIsAlignedHigh) != 0;
                // Prefer nonMixable Int32 packed, then nonMixable Int24 aligned-high in 32-bit container.
                int score = (nonMixable ? 100 : 0) + (f.BitsPerChannel == 32 ? 20 : alignedHigh ? 10 : 5);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = f;
                    best.SampleRate = rate;
                }
            }
            return bestScore >= 0;
        }
        finally { Marshal.FreeHGlobal(raw); }
    }

    static void WaitForSampleRate(uint deviceId, double targetRate, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (GetProperty(deviceId, PropNominalSampleRate, ScopeGlobal, out double cur) && Math.Abs(cur - targetRate) < 1.0)
                return;
            Thread.Sleep(25);
        }
    }

    static void WaitForPhysicalFormat(uint streamId, AudioStreamBasicDescription target, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (GetProperty(streamId, PropPhysicalFormat, ScopeGlobal, out AudioStreamBasicDescription cur) &&
                Math.Abs(cur.SampleRate - target.SampleRate) < 1.0 &&
                cur.BitsPerChannel == target.BitsPerChannel &&
                cur.BytesPerFrame == target.BytesPerFrame &&
                (cur.FormatFlags & FlagIsNonMixable) == (target.FormatFlags & FlagIsNonMixable))
                return;
            Thread.Sleep(25);
        }
    }

    static bool GetProperty<T>(uint objectId, uint selector, uint scope, out T value) where T : unmanaged
    {
        value = default;
        var addr = new AudioObjectPropertyAddress { Selector = selector, Scope = scope, Element = ElementMain };
        uint size = (uint)Marshal.SizeOf<T>();
        unsafe
        {
            fixed (T* p = &value)
                return AudioObjectGetPropertyData(objectId, ref addr, 0, IntPtr.Zero, ref size, (IntPtr)p) == 0;
        }
    }

    static bool SetProperty<T>(uint objectId, uint selector, uint scope, ref T value) where T : unmanaged
    {
        var addr = new AudioObjectPropertyAddress { Selector = selector, Scope = scope, Element = ElementMain };
        uint size = (uint)Marshal.SizeOf<T>();
        unsafe
        {
            fixed (T* p = &value)
                return AudioObjectSetPropertyData(objectId, ref addr, 0, IntPtr.Zero, size, (IntPtr)p) == 0;
        }
    }
}
