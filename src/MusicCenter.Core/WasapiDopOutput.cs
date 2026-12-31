using System.Runtime.InteropServices;
using System.Runtime.Versioning;
namespace MusicCenter.Core;

/// <summary>
/// Pure-integer Windows WASAPI Exclusive DoP output via IAudioClient/IAudioRenderClient.
/// Bypasses float32 mixers completely so 0x05/0xFA DoP markers reach the DAC bit-exactly.
/// </summary>
internal sealed class WasapiDopOutput : IDisposable
{
    [DllImport("ole32")] static extern int CoInitializeEx(IntPtr r, int f);
    [DllImport("ole32")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, out IntPtr ppv);
    [DllImport("ole32")] static extern void CoTaskMemFree(IntPtr pv);
    [DllImport("ole32")] static extern int PropVariantClear(ref PROPVARIANT pvar);
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateEventW(IntPtr attr, bool manualReset, bool initialState, string? name);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32")] static extern bool SetEvent(IntPtr handle);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("avrt", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);
    [DllImport("avrt")] static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    static Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    static Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    static Guid IID_IAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    static Guid IID_IAudioClock = new("CD63314F-3FBA-4a1b-812C-EF96358728E7");
    static Guid KSDATAFORMAT_SUBTYPE_PCM = new("00000001-0000-0010-8000-00aa00389b71");
    static PROPERTYKEY PKEY_Device_FriendlyName = new() { fmtid = new("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
    static PROPERTYKEY PKEY_Device_EnumeratorName = new() { fmtid = new("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 24 };

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p1, p2; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WAVEFORMATEXTENSIBLE
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize, wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DEnumEndpoints(IntPtr t, int flow, int mask, out IntPtr col);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetDefaultEndpoint(IntPtr t, int flow, int role, out IntPtr dev);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetCount(IntPtr t, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DItem(IntPtr t, uint idx, out IntPtr dev);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DActivate(IntPtr t, ref Guid iid, uint clsCtx, IntPtr actParams, out IntPtr iface);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DOpenPropStore(IntPtr t, int stgm, out IntPtr props);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DPropGetValue(IntPtr t, ref PROPERTYKEY key, out PROPVARIANT pv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DInit(IntPtr t, int shareMode, uint flags, long bufDur, long period, IntPtr fmt, IntPtr sess);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DIsFormatSupported(IntPtr t, int shareMode, IntPtr fmt, IntPtr closestMatch);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetBufSize(IntPtr t, out uint frames);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetPadding(IntPtr t, out uint frames);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetPeriod(IntPtr t, out long defPer, out long minPer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetMixFormat(IntPtr t, out IntPtr fmt);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DVoidCall(IntPtr t);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DSetEvent(IntPtr t, IntPtr hEvent);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetService(IntPtr t, ref Guid iid, out IntPtr ppv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetFrequency(IntPtr t, out ulong freq);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DGetBuffer(IntPtr t, uint frames, out IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DReleaseBuffer(IntPtr t, uint frames, uint flags);

    static T V<T>(IntPtr o, int slot) where T : class
        => (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size), typeof(T));

    IntPtr _client, _render, _event;
    uint _bufFrames;
    int _bitsPerSample, _validBits; // container (16/24/32), valid (16/24/32)
    bool _isDop;
    Pipeline? _source;
    Thread? _thread;
    volatile bool _running, _stop;

    public string ResolvedDeviceName { get; private set; } = "";
    public int ValidBits => _validBits;
    public int ActualRate { get; private set; }

    public void Open(string? deviceName, int rate, Pipeline source, bool dop = true, int desiredBits = 24)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        OpenWin(deviceName, rate, source, dop, desiredBits);
    }

    [SupportedOSPlatform("windows")]
    void OpenWin(string? deviceName, int rate, Pipeline source, bool dop, int desiredBits)
    {
        Close();
        _source = source;
        _isDop = dop;
        ActualRate = rate;
        CoInitializeEx(IntPtr.Zero, 0);
        int hr = CoCreateInstance(ref CLSID_MMDeviceEnumerator, IntPtr.Zero, 1, ref IID_IMMDeviceEnumerator, out IntPtr enumPtr);
        if (hr < 0 || enumPtr == IntPtr.Zero) throw new InvalidOperationException($"MMDeviceEnumerator failed (0x{hr:X8}).");

        IntPtr devPtr = IntPtr.Zero;
        try
        {
            if (string.IsNullOrEmpty(deviceName))
            {
                hr = V<DGetDefaultEndpoint>(enumPtr, 4)(enumPtr, 0, 0, out devPtr);
                if (hr < 0 || devPtr == IntPtr.Zero) throw new InvalidOperationException($"No default audio device (0x{hr:X8}).");
            }
            else
            {
                V<DEnumEndpoints>(enumPtr, 3)(enumPtr, 0, 1, out IntPtr colPtr);
                if (colPtr != IntPtr.Zero)
                {
                    try
                    {
                        V<DGetCount>(colPtr, 3)(colPtr, out uint cnt);
                        for (uint i = 0; i < cnt; i++)
                        {
                            V<DItem>(colPtr, 4)(colPtr, i, out IntPtr cand);
                            if (cand == IntPtr.Zero) continue;
                            if (FriendlyName(cand) == deviceName) { devPtr = cand; break; }
                            Marshal.Release(cand);
                        }
                    }
                    finally { Marshal.Release(colPtr); }
                }
                if (devPtr == IntPtr.Zero) throw new InvalidOperationException($"Audio device '{deviceName}' not found.");
            }

            ResolvedDeviceName = FriendlyName(devPtr) ?? deviceName ?? "Default Audio Device";
            hr = V<DActivate>(devPtr, 3)(devPtr, ref IID_IAudioClient, 1, IntPtr.Zero, out _client);
            if (hr < 0 || _client == IntPtr.Zero) throw new InvalidOperationException($"IAudioClient Activate failed (0x{hr:X8}).");

            V<DGetPeriod>(_client, 9)(_client, out long defPer, out _);
            long period = defPer > 0 ? defPer : 100_000; // default device period (~10 ms)

            (int bits, int valid)[] candidates = dop
                ? [(32, 24), (32, 32), (24, 24)]
                : desiredBits switch
                {
                    <= 16 => [(16, 16), (32, 24), (24, 24), (32, 32)],
                    <= 24 => [(32, 24), (24, 24), (32, 32), (16, 16)],
                    _ => [(32, 32), (32, 24), (24, 24), (16, 16)]
                };
            int initHr = -1;
            const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
            const int AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED = unchecked((int)0x88890019);
            var isSupp = V<DIsFormatSupported>(_client, 7);
            IntPtr wfxPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEXTENSIBLE>());
            try
            {
                foreach (var (bits, valid) in candidates)
                {
                    ushort align = (ushort)(2 * (bits / 8));
                    var wfx = new WAVEFORMATEXTENSIBLE
                    {
                        wFormatTag = 0xFFFE,
                        nChannels = 2,
                        nSamplesPerSec = (uint)rate,
                        nAvgBytesPerSec = (uint)rate * align,
                        nBlockAlign = align,
                        wBitsPerSample = (ushort)bits,
                        cbSize = 22,
                        wValidBitsPerSample = (ushort)valid,
                        dwChannelMask = 3,
                        SubFormat = KSDATAFORMAT_SUBTYPE_PCM,
                    };
                    Marshal.StructureToPtr(wfx, wfxPtr, false);
                    if (isSupp(_client, 1, wfxPtr, IntPtr.Zero) != 0) continue;
                    // Event-driven Exclusive: hnsBufferDuration == hnsPeriodicity == hardware period
                    initHr = V<DInit>(_client, 3)(_client, 1 /* AUDCLNT_SHAREMODE_EXCLUSIVE */, AUDCLNT_STREAMFLAGS_EVENTCALLBACK, period, period, wfxPtr, IntPtr.Zero);
                    if (initHr == AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED)
                    {
                        V<DGetBufSize>(_client, 4)(_client, out uint alignedFrames);
                        long alignedDur = (long)(10_000_000.0 * alignedFrames / rate + 0.5);
                        Marshal.Release(_client); _client = IntPtr.Zero;
                        if (V<DActivate>(devPtr, 3)(devPtr, ref IID_IAudioClient, 1, IntPtr.Zero, out _client) >= 0 && _client != IntPtr.Zero)
                            initHr = V<DInit>(_client, 3)(_client, 1, AUDCLNT_STREAMFLAGS_EVENTCALLBACK, alignedDur, alignedDur, wfxPtr, IntPtr.Zero);
                    }
                    if (initHr >= 0) { _bitsPerSample = bits; _validBits = valid; break; }
                    if (_client != IntPtr.Zero) { Marshal.Release(_client); _client = IntPtr.Zero; }
                    if (V<DActivate>(devPtr, 3)(devPtr, ref IID_IAudioClient, 1, IntPtr.Zero, out _client) < 0 || _client == IntPtr.Zero) break;
                    isSupp = V<DIsFormatSupported>(_client, 7);
                }
            }
            finally { Marshal.FreeHGlobal(wfxPtr); }

            if (initHr < 0)
            {
                Close();
                throw new InvalidOperationException($"WASAPI Exclusive {(dop ? "DoP" : "PCM")} init failed at {rate} Hz (0x{initHr:X8}).");
            }

            _event = CreateEventW(IntPtr.Zero, false, false, null);
            if (_event == IntPtr.Zero || V<DSetEvent>(_client, 13)(_client, _event) < 0)
            {
                Close();
                throw new InvalidOperationException("WASAPI SetEventHandle failed.");
            }
        }
        finally
        {
            if (devPtr != IntPtr.Zero) Marshal.Release(devPtr);
            Marshal.Release(enumPtr);
        }

        V<DGetBufSize>(_client, 4)(_client, out _bufFrames);
        hr = V<DGetService>(_client, 14)(_client, ref IID_IAudioRenderClient, out _render);
        if (hr < 0 || _render == IntPtr.Zero) { Close(); throw new InvalidOperationException($"IAudioRenderClient failed (0x{hr:X8})."); }

        // Verify hardware stream clock via IAudioClock::GetFrequency (in Exclusive PCM, frequency == nAvgBytesPerSec or nSamplesPerSec)
        if (V<DGetService>(_client, 14)(_client, ref IID_IAudioClock, out IntPtr clockPtr) >= 0 && clockPtr != IntPtr.Zero)
        {
            try
            {
                if (V<DGetFrequency>(clockPtr, 3)(clockPtr, out ulong freq) >= 0 && freq > 0)
                {
                    ulong blockAlign = (ulong)(2 * (_bitsPerSample / 8));
                    ulong expectedBytes = (ulong)rate * blockAlign;
                    if (freq != expectedBytes && freq != (ulong)rate && blockAlign > 0 && freq % blockAlign == 0)
                    {
                        var clockRate = (int)(freq / blockAlign);
                        int maxClockRate = dop ? 1536000 : 768000;
                        if (clockRate >= 8000 && clockRate <= maxClockRate) ActualRate = clockRate;
                    }
                }
            }
            finally { Marshal.Release(clockPtr); }
        }
    }

    public static bool SupportsAutoDop(string? deviceName)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return SupportsAutoDopWin(deviceName);
    }

    public static (int SampleRate, int BitsPerSample)? QuerySharedMixFormat(string? deviceName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        return QuerySharedMixFormatWin(deviceName);
    }

    public static int FindBestExclusiveRate(string? deviceName, int desiredRate, int desiredBits)
    {
        if (!OperatingSystem.IsWindows() || desiredRate <= 0) return desiredRate;
        return FindBestExclusiveRateWin(deviceName, desiredRate, desiredBits);
    }

    [SupportedOSPlatform("windows")]
    static int FindBestExclusiveRateWin(string? deviceName, int desiredRate, int desiredBits)
    {
        try
        {
            CoInitializeEx(IntPtr.Zero, 0);
            if (CoCreateInstance(ref CLSID_MMDeviceEnumerator, IntPtr.Zero, 1, ref IID_IMMDeviceEnumerator, out IntPtr enumPtr) < 0 || enumPtr == IntPtr.Zero)
                return desiredRate;
            IntPtr devPtr = IntPtr.Zero, clientPtr = IntPtr.Zero;
            try
            {
                if (string.IsNullOrEmpty(deviceName))
                {
                    if (V<DGetDefaultEndpoint>(enumPtr, 4)(enumPtr, 0, 0, out devPtr) < 0 || devPtr == IntPtr.Zero) return desiredRate;
                }
                else
                {
                    V<DEnumEndpoints>(enumPtr, 3)(enumPtr, 0, 1, out IntPtr colPtr);
                    if (colPtr != IntPtr.Zero)
                    {
                        try
                        {
                            V<DGetCount>(colPtr, 3)(colPtr, out uint cnt);
                            for (uint i = 0; i < cnt; i++)
                            {
                                if (V<DItem>(colPtr, 4)(colPtr, i, out IntPtr cand) < 0 || cand == IntPtr.Zero) continue;
                                var friendly = FriendlyName(cand);
                                if (string.Equals(friendly, deviceName, StringComparison.OrdinalIgnoreCase) ||
                                    (friendly != null && friendly.Contains(deviceName, StringComparison.OrdinalIgnoreCase)))
                                { devPtr = cand; break; }
                                Marshal.Release(cand);
                            }
                        }
                        finally { Marshal.Release(colPtr); }
                    }
                    if (devPtr == IntPtr.Zero) V<DGetDefaultEndpoint>(enumPtr, 4)(enumPtr, 0, 0, out devPtr);
                    if (devPtr == IntPtr.Zero) return desiredRate;
                }
                if (V<DActivate>(devPtr, 3)(devPtr, ref IID_IAudioClient, 23, IntPtr.Zero, out clientPtr) < 0 || clientPtr == IntPtr.Zero)
                    return desiredRate;

                var isSupp = V<DIsFormatSupported>(clientPtr, 7);
                (ushort container, ushort valid)[] bitSpecs = desiredBits switch
                {
                    <= 16 => [(16, 16), (32, 24), (24, 24), (32, 32)],
                    <= 24 => [(32, 24), (24, 24), (32, 32), (16, 16)],
                    _ => [(32, 32), (32, 24), (24, 24), (16, 16)]
                };

                bool Supports(int sr)
                {
                    var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEXTENSIBLE>());
                    try
                    {
                        foreach (var (container, valid) in bitSpecs)
                        {
                            var blockAlign = (ushort)(2 * (container / 8));
                            var wf = new WAVEFORMATEXTENSIBLE
                            {
                                wFormatTag = 0xFFFE,
                                nChannels = 2,
                                nSamplesPerSec = (uint)sr,
                                nAvgBytesPerSec = (uint)(sr * blockAlign),
                                nBlockAlign = blockAlign,
                                wBitsPerSample = container,
                                cbSize = 22,
                                wValidBitsPerSample = valid,
                                dwChannelMask = 3,
                                SubFormat = KSDATAFORMAT_SUBTYPE_PCM
                            };
                            Marshal.StructureToPtr(wf, ptr, false);
                            // AUDCLNT_SHAREMODE_EXCLUSIVE = 1; S_OK = 0
                            if (isSupp(clientPtr, 1, ptr, IntPtr.Zero) == 0) return true;
                        }
                        return false;
                    }
                    finally { Marshal.FreeHGlobal(ptr); }
                }

                var sharedFallback = QuerySharedMixFormatWin(deviceName)?.SampleRate ?? 48000;
                return DeviceOutput.RankRates(desiredRate, Supports, sharedFallback);
            }
            finally
            {
                if (clientPtr != IntPtr.Zero) Marshal.Release(clientPtr);
                if (devPtr != IntPtr.Zero) Marshal.Release(devPtr);
                Marshal.Release(enumPtr);
            }
        }
        catch { return desiredRate; }
    }

    [SupportedOSPlatform("windows")]
    static (int SampleRate, int BitsPerSample)? QuerySharedMixFormatWin(string? deviceName)
    {
        try
        {
            CoInitializeEx(IntPtr.Zero, 0);
            if (CoCreateInstance(ref CLSID_MMDeviceEnumerator, IntPtr.Zero, 1, ref IID_IMMDeviceEnumerator, out IntPtr enumPtr) < 0 || enumPtr == IntPtr.Zero)
                return null;
            IntPtr devPtr = IntPtr.Zero, clientPtr = IntPtr.Zero, fmtPtr = IntPtr.Zero;
            try
            {
                if (string.IsNullOrEmpty(deviceName))
                {
                    if (V<DGetDefaultEndpoint>(enumPtr, 4)(enumPtr, 0, 0, out devPtr) < 0 || devPtr == IntPtr.Zero) return null;
                }
                else
                {
                    V<DEnumEndpoints>(enumPtr, 3)(enumPtr, 0, 1, out IntPtr colPtr);
                    if (colPtr != IntPtr.Zero)
                    {
                        try
                        {
                            V<DGetCount>(colPtr, 3)(colPtr, out uint cnt);
                            for (uint i = 0; i < cnt; i++)
                            {
                                if (V<DItem>(colPtr, 4)(colPtr, i, out IntPtr cand) < 0 || cand == IntPtr.Zero) continue;
                                var friendly = FriendlyName(cand);
                                if (string.Equals(friendly, deviceName, StringComparison.OrdinalIgnoreCase) ||
                                    (friendly != null && friendly.Contains(deviceName, StringComparison.OrdinalIgnoreCase)))
                                { devPtr = cand; break; }
                                Marshal.Release(cand);
                            }
                        }
                        finally { Marshal.Release(colPtr); }
                    }
                    if (devPtr == IntPtr.Zero) V<DGetDefaultEndpoint>(enumPtr, 4)(enumPtr, 0, 0, out devPtr);
                    if (devPtr == IntPtr.Zero) return null;
                }
                if (V<DActivate>(devPtr, 3)(devPtr, ref IID_IAudioClient, 23, IntPtr.Zero, out clientPtr) < 0 || clientPtr == IntPtr.Zero)
                    return null;
                // IAudioClient::GetMixFormat is vtable slot 8
                if (V<DGetMixFormat>(clientPtr, 8)(clientPtr, out fmtPtr) < 0 || fmtPtr == IntPtr.Zero)
                    return null;
                var wf = Marshal.PtrToStructure<WAVEFORMATEXTENSIBLE>(fmtPtr);
                var bits = wf.wFormatTag == 0xFFFE && wf.wValidBitsPerSample > 0 ? wf.wValidBitsPerSample : wf.wBitsPerSample;
                return ((int)wf.nSamplesPerSec, bits);
            }
            finally
            {
                if (fmtPtr != IntPtr.Zero) CoTaskMemFree(fmtPtr);
                if (clientPtr != IntPtr.Zero) Marshal.Release(clientPtr);
                if (devPtr != IntPtr.Zero) Marshal.Release(devPtr);
                Marshal.Release(enumPtr);
            }
        }
        catch { return null; }
    }

    [SupportedOSPlatform("windows")]
    static bool SupportsAutoDopWin(string? deviceName)
    {
        CoInitializeEx(IntPtr.Zero, 0);
        if (CoCreateInstance(ref CLSID_MMDeviceEnumerator, IntPtr.Zero, 1, ref IID_IMMDeviceEnumerator, out IntPtr enumPtr) < 0 || enumPtr == IntPtr.Zero)
            return false;
        IntPtr devPtr = IntPtr.Zero;
        try
        {
            if (string.IsNullOrEmpty(deviceName))
            {
                if (V<DGetDefaultEndpoint>(enumPtr, 4)(enumPtr, 0, 0, out devPtr) < 0 || devPtr == IntPtr.Zero) return false;
            }
            else
            {
                V<DEnumEndpoints>(enumPtr, 3)(enumPtr, 0, 1, out IntPtr colPtr);
                if (colPtr != IntPtr.Zero)
                {
                    try
                    {
                        V<DGetCount>(colPtr, 3)(colPtr, out uint cnt);
                        for (uint i = 0; i < cnt; i++)
                        {
                            V<DItem>(colPtr, 4)(colPtr, i, out IntPtr cand);
                            if (cand == IntPtr.Zero) continue;
                            if (FriendlyName(cand) == deviceName) { devPtr = cand; break; }
                            Marshal.Release(cand);
                        }
                    }
                    finally { Marshal.Release(colPtr); }
                }
                if (devPtr == IntPtr.Zero) return false;
            }
            var bus = ReadStringProp(devPtr, ref PKEY_Device_EnumeratorName);
            return string.Equals(bus, "USB", StringComparison.OrdinalIgnoreCase)
                || string.Equals(bus, "1394", StringComparison.OrdinalIgnoreCase)
                || string.Equals(bus, "THUNDERBOLT", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
        finally
        {
            if (devPtr != IntPtr.Zero) Marshal.Release(devPtr);
            Marshal.Release(enumPtr);
        }
    }

    static string? FriendlyName(IntPtr devPtr) => ReadStringProp(devPtr, ref PKEY_Device_FriendlyName);

    static string? ReadStringProp(IntPtr devPtr, ref PROPERTYKEY key)
    {
        if (V<DOpenPropStore>(devPtr, 4)(devPtr, 0, out IntPtr ps) < 0 || ps == IntPtr.Zero) return null;
        try
        {
            if (V<DPropGetValue>(ps, 5)(ps, ref key, out var pv) < 0) return null;
            try { return pv.vt == 31 ? Marshal.PtrToStringUni(pv.p1) : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.Release(ps); }
    }

    public void Start()
    {
        if (_client == IntPtr.Zero || _running) return;
        // Pre-fill initial buffer with silence before starting event-driven exclusive DMA
        if (V<DGetBuffer>(_render, 3)(_render, _bufFrames, out IntPtr pre) >= 0 && pre != IntPtr.Zero)
            V<DReleaseBuffer>(_render, 4)(_render, _bufFrames, 2 /* AUDCLNT_BUFFERFLAGS_SILENT */);
        _stop = false; _running = true;
        _thread = new Thread(Run) { IsBackground = true, Name = "wasapi-exclusive", Priority = ThreadPriority.Highest };
        _thread.Start();
        V<DVoidCall>(_client, 10)(_client);
    }

    public void Pause()
    {
        if (!_running) return;
        _running = false; _stop = true;
        if (_event != IntPtr.Zero) SetEvent(_event);
        _thread?.Join(500);
        _thread = null;
        if (_client != IntPtr.Zero) try { V<DVoidCall>(_client, 11)(_client); } catch { }
    }

    unsafe void Run()
    {
        uint mmcssIdx = 0;
        IntPtr mmcss = IntPtr.Zero;
        try { mmcss = AvSetMmThreadCharacteristicsW("Pro Audio", ref mmcssIdx); } catch { }
        try
        {
            RunLoop();
        }
        finally
        {
            if (mmcss != IntPtr.Zero) try { AvRevertMmThreadCharacteristics(mmcss); } catch { }
        }
    }

    unsafe void RunLoop()
    {
        var dop = _isDop ? new int[_bufFrames * 2] : [];
        var pcmDouble = _isDop ? [] : new double[_bufFrames * 2];
        var pcmInt24 = _isDop ? [] : new int[_bufFrames * 2];
        byte dopSilenceMarker = 0x05;
        while (!_stop && _running && _source is { } src)
        {
            if (WaitForSingleObject(_event, 200) != 0) continue;
            if (_stop || !_running) break;
            if (V<DGetBuffer>(_render, 3)(_render, _bufFrames, out IntPtr data) < 0 || data == IntPtr.Zero) continue;

            int need = (int)_bufFrames * 2;
            if (_isDop)
            {
                int got = src.ReadDopInt32(dop.AsSpan(0, need));
                if (got >= 2)
                {
                    byte last = (byte)((uint)dop[got - 1] >> 24);
                    if (last is 0x05 or 0xFA) dopSilenceMarker = last == 0x05 ? (byte)0xFA : (byte)0x05;
                }
                for (var i = got & ~1; i + 1 < need; i += 2)
                {
                    int sil = (dopSilenceMarker << 24) | 0x00696900;
                    dop[i] = sil;
                    dop[i + 1] = sil;
                    dopSilenceMarker = dopSilenceMarker == 0x05 ? (byte)0xFA : (byte)0x05;
                }
                if (_bitsPerSample == 32)
                {
                    var p = (int*)data;
                    for (var i = 0; i < need; i++) p[i] = dop[i];
                }
                else
                {
                    var p = (byte*)data;
                    for (var i = 0; i < need; i++)
                    {
                        int v = dop[i] >> 8;
                        p[3 * i] = (byte)v; p[3 * i + 1] = (byte)(v >> 8); p[3 * i + 2] = (byte)(v >> 16);
                    }
                }
            }
            else
            {
                int got = src.ReadDouble(pcmDouble.AsSpan(0, need));
                if (got < need) pcmDouble.AsSpan(got, need - got).Clear();
                if (_bitsPerSample == 16)
                {
                    src.Dsp.Dither.QuantizeToInt16(pcmDouble.AsSpan(0, need), new Span<short>((short*)data, need), src.Dsp.Clipping);
                }
                else if (_bitsPerSample == 24)
                {
                    src.Dsp.Dither.QuantizeToInt24(pcmDouble.AsSpan(0, need), pcmInt24.AsSpan(0, need), src.Dsp.Clipping);
                    var p = (byte*)data;
                    for (var i = 0; i < need; i++)
                    {
                        int v = pcmInt24[i];
                        p[3 * i] = (byte)v; p[3 * i + 1] = (byte)(v >> 8); p[3 * i + 2] = (byte)(v >> 16);
                    }
                }
                else if (_validBits == 24)
                {
                    var dst = new Span<int>((int*)data, need);
                    src.Dsp.Dither.QuantizeToInt24(pcmDouble.AsSpan(0, need), dst, src.Dsp.Clipping);
                    for (var i = 0; i < need; i++) dst[i] <<= 8;
                }
                else
                {
                    src.Dsp.Dither.QuantizeToInt32(pcmDouble.AsSpan(0, need), new Span<int>((int*)data, need), src.Dsp.Clipping);
                }
            }
            V<DReleaseBuffer>(_render, 4)(_render, _bufFrames, 0);
        }
    }

    public void Close()
    {
        Pause();
        if (_render != IntPtr.Zero) { try { Marshal.Release(_render); } catch { } _render = IntPtr.Zero; }
        if (_client != IntPtr.Zero) { try { Marshal.Release(_client); } catch { } _client = IntPtr.Zero; }
        if (_event != IntPtr.Zero) { CloseHandle(_event); _event = IntPtr.Zero; }
    }

    public void Dispose() => Close();
}
