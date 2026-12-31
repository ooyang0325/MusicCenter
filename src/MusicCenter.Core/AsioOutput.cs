using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
namespace MusicCenter.Core;

/// <summary>
/// Minimal Windows ASIO (IASIO COM) output driver with zero external dependencies.
/// Enumerates drivers under HKLM\SOFTWARE\ASIO and streams stereo float32 from Pipeline.
/// </summary>
internal sealed class AsioOutput : IDisposable
{
    [DllImport("ole32")] static extern int CoInitializeEx(IntPtr r, int f);
    [DllImport("ole32")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DInit(IntPtr t, IntPtr sysHandle);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate void DVoid(IntPtr t);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DGetCh(IntPtr t, out int numIn, out int numOut);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DGetBufSz(IntPtr t, out int min, out int max, out int pref, out int gran);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DCanRate(IntPtr t, double rate);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DSetRate(IntPtr t, double rate);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DCreateBuf(IntPtr t, IntPtr infos, int numCh, int bufSize, IntPtr callbacks);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DStart(IntPtr t);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DGetChInfo(IntPtr t, IntPtr info);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int DFuture(IntPtr t, int selector, IntPtr opt);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DBufSwitch(int doubleBufferIndex, int directProcess);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DRateChanged(double sRate);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DAsioMsg(int selector, int value, IntPtr message, IntPtr opt);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr DBufSwitchTime(IntPtr paramsPtr, int doubleBufferIndex, int directProcess);

    [StructLayout(LayoutKind.Sequential)]
    struct AsioBufferInfo { public int IsInput, ChannelNum; public IntPtr Buf0, Buf1; }

    [StructLayout(LayoutKind.Sequential)]
    struct AsioCallbacks { public IntPtr BufferSwitch, SampleRateDidChange, AsioMessage, BufferSwitchTimeInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct AsioChannelInfo
    {
        public int Channel, IsInput, IsActive, ChannelGroup, Type;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Name;
    }

    const int ASE_OK = 0, ASE_SUCCESS = 0x3F4847A0;
    const int ASIOSTInt16LSB = 16, ASIOSTInt24LSB = 17, ASIOSTInt32LSB = 18, ASIOSTFloat32LSB = 19;
    const int ASIOSTDSDInt8LSB1 = 32, ASIOSTDSDInt8MSB1 = 33, ASIOSTDSDInt8NER8 = 40;
    const int kAsioSetIoFormat = 0x23111961, kASIOPCMFormat = 0, kASIODSDFormat = 1;
    static readonly byte[] BitRev = CreateBitRev();
    static byte[] CreateBitRev()
    {
        var t = new byte[256];
        for (var i = 0; i < 256; i++) { int b = i, r = 0; for (var k = 0; k < 8; k++) { r = (r << 1) | (b & 1); b >>= 1; } t[i] = (byte)r; }
        return t;
    }

    IntPtr _asio, _bufInfosPtr, _callbacksPtr;
    readonly List<object> _keep = [];
    readonly int[] _sampleTypes = new int[2];
    readonly IntPtr[,] _chBufs = new IntPtr[2, 2];
    int _bufFrames;
    bool _nativeDsd, _dop;
    float[] _mix = [];
    int[] _dopInt = [];
    byte[] _dsdCh0 = [], _dsdCh1 = [];
    byte _dopSilenceMarker = 0x05;
    Pipeline? _source;
    bool _running;

    public static IReadOnlyList<(string Name, bool Default)> ListDrivers()
    {
        if (!OperatingSystem.IsWindows()) return [];
        return ListDriversWin();
    }

    [SupportedOSPlatform("windows")]
    static IReadOnlyList<(string Name, bool Default)> ListDriversWin()
    {
        var list = new List<(string, bool)>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASIO");
            if (root == null) return list;
            foreach (var name in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(name);
                if (sub?.GetValue("CLSID") is string clsid && Guid.TryParse(clsid, out _))
                    list.Add((name, list.Count == 0));
            }
        }
        catch { }
        return list;
    }

    static T V<T>(IntPtr o, int slot) where T : class
        => (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size), typeof(T));

    public static int FindBestRate(string? driverName, int desiredRate)
    {
        if (!OperatingSystem.IsWindows() || desiredRate <= 0) return desiredRate;
        return FindBestRateWin(driverName, desiredRate);
    }

    [SupportedOSPlatform("windows")]
    static int FindBestRateWin(string? driverName, int desiredRate)
    {
        IntPtr asio = IntPtr.Zero;
        try
        {
            var drivers = ListDriversWin();
            var chosen = driverName ?? drivers.FirstOrDefault().Name;
            if (string.IsNullOrEmpty(chosen)) return desiredRate;
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\ASIO\{chosen}");
            if (key?.GetValue("CLSID") is not string clsidStr || !Guid.TryParse(clsidStr, out var clsid)) return desiredRate;
            CoInitializeEx(IntPtr.Zero, 0);
            var iid = clsid;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out asio) < 0 || asio == IntPtr.Zero) return desiredRate;
            if (V<DInit>(asio, 3)(asio, IntPtr.Zero) == 0) return desiredRate;
            var canSr = V<DCanRate>(asio, 12);
            return DeviceOutput.RankRates(desiredRate, sr => canSr(asio, sr) == 0);
        }
        catch { return desiredRate; }
        finally { if (asio != IntPtr.Zero) try { Marshal.Release(asio); } catch { } }
    }

    public void Open(string? driverName, int rate, Pipeline source, bool nativeDsd = false, bool dop = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("ASIO is only supported on Windows.");
        OpenWin(driverName, rate, source, nativeDsd, dop);
    }

    [SupportedOSPlatform("windows")]
    void OpenWin(string? driverName, int rate, Pipeline source, bool nativeDsd, bool dop)
    {
        Close();
        _source = source;
        _nativeDsd = nativeDsd;
        _dop = dop;
        var drivers = ListDriversWin();
        var chosen = driverName ?? drivers.FirstOrDefault().Name ?? throw new InvalidOperationException("No ASIO drivers are installed.");
        using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\ASIO\{chosen}") ?? throw new InvalidOperationException($"ASIO driver '{chosen}' not found.");
        var clsid = Guid.Parse((string)key.GetValue("CLSID")!);
        CoInitializeEx(IntPtr.Zero, 0);
        var iid = clsid;
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out _asio);
        if (hr < 0 || _asio == IntPtr.Zero) throw new InvalidOperationException($"ASIO CoCreateInstance failed (0x{hr:X8}).");

        if (V<DInit>(_asio, 3)(_asio, IntPtr.Zero) == 0) throw new InvalidOperationException($"ASIO driver '{chosen}' init failed.");

        var ioFmt = Marshal.AllocHGlobal(512);
        try
        {
            for (var i = 0; i < 512; i++) Marshal.WriteByte(ioFmt, i, 0);
            Marshal.WriteInt32(ioFmt, 0, nativeDsd ? kASIODSDFormat : kASIOPCMFormat);
            int ioRes = V<DFuture>(_asio, 22)(_asio, kAsioSetIoFormat, ioFmt);
            if (nativeDsd && ioRes is not (ASE_OK or ASE_SUCCESS)) throw new NotSupportedException($"ASIO driver '{chosen}' does not support Native DSD (0x{ioRes:X8}).");
        }
        finally { Marshal.FreeHGlobal(ioFmt); }

        V<DGetCh>(_asio, 9)(_asio, out _, out int numOut);
        if (numOut < 2) throw new InvalidOperationException("ASIO driver has fewer than 2 output channels.");
        V<DGetBufSz>(_asio, 11)(_asio, out _, out _, out _bufFrames, out _);
        if (_bufFrames <= 0) _bufFrames = nativeDsd ? 4096 : 512;
        if (V<DCanRate>(_asio, 12)(_asio, rate) == ASE_OK) V<DSetRate>(_asio, 14)(_asio, rate);
        else if (nativeDsd) throw new NotSupportedException($"ASIO driver '{chosen}' does not support DSD rate {rate}.");

        int infoSize = Marshal.SizeOf<AsioBufferInfo>();
        _bufInfosPtr = Marshal.AllocHGlobal(infoSize * 2);
        for (var ch = 0; ch < 2; ch++)
            Marshal.StructureToPtr(new AsioBufferInfo { IsInput = 0, ChannelNum = ch }, _bufInfosPtr + ch * infoSize, false);

        DBufSwitch onSwitch = OnBufferSwitch;
        DRateChanged onRate = _ => { };
        DAsioMsg onMsg = (sel, val, _, _) => sel is 1 or 2 or 3 or 7 ? 1 : 0;
        DBufSwitchTime onSwitchTime = (_, idx, dp) => { OnBufferSwitch(idx, dp); return IntPtr.Zero; };
        _keep.AddRange([onSwitch, onRate, onMsg, onSwitchTime]);

        var cb = new AsioCallbacks
        {
            BufferSwitch = Marshal.GetFunctionPointerForDelegate(onSwitch),
            SampleRateDidChange = Marshal.GetFunctionPointerForDelegate(onRate),
            AsioMessage = Marshal.GetFunctionPointerForDelegate(onMsg),
            BufferSwitchTimeInfo = Marshal.GetFunctionPointerForDelegate(onSwitchTime),
        };
        _callbacksPtr = Marshal.AllocHGlobal(Marshal.SizeOf<AsioCallbacks>());
        Marshal.StructureToPtr(cb, _callbacksPtr, false);

        int err = V<DCreateBuf>(_asio, 19)(_asio, _bufInfosPtr, 2, _bufFrames, _callbacksPtr);
        if (err != ASE_OK) throw new InvalidOperationException($"ASIO createBuffers failed ({err}).");

        for (var ch = 0; ch < 2; ch++)
        {
            var bi = Marshal.PtrToStructure<AsioBufferInfo>(_bufInfosPtr + ch * infoSize);
            _chBufs[ch, 0] = bi.Buf0; _chBufs[ch, 1] = bi.Buf1;
            var ci = new AsioChannelInfo { Channel = ch, IsInput = 0, Name = new byte[32] };
            var ciPtr = Marshal.AllocHGlobal(Marshal.SizeOf<AsioChannelInfo>());
            Marshal.StructureToPtr(ci, ciPtr, false);
            V<DGetChInfo>(_asio, 18)(_asio, ciPtr);
            _sampleTypes[ch] = Marshal.ReadInt32(ciPtr, 16);
            Marshal.FreeHGlobal(ciPtr);
        }
        if (nativeDsd) { _dsdCh0 = new byte[Math.Max(1, _bufFrames / 8)]; _dsdCh1 = new byte[Math.Max(1, _bufFrames / 8)]; }
        else if (dop) _dopInt = new int[_bufFrames * 2];
        else _mix = new float[_bufFrames * 2];
    }

    unsafe void OnBufferSwitch(int index, int directProcess)
    {
        var src = _source;
        if (src == null) return;
        if (_nativeDsd)
        {
            int bytes = _bufFrames / 8;
            if (_dsdCh0.Length < bytes) return;
            int got = src.ReadNativeDsd(_dsdCh0.AsSpan(0, bytes), _dsdCh1.AsSpan(0, bytes));
            for (var i = got; i < bytes; i++) _dsdCh0[i] = _dsdCh1[i] = 0x69;
            for (var ch = 0; ch < 2; ch++)
            {
                var dst = (byte*)_chBufs[ch, index];
                if (dst == null) continue;
                var s = ch == 0 ? _dsdCh0 : _dsdCh1;
                if (_sampleTypes[ch] == ASIOSTDSDInt8LSB1)
                    for (var i = 0; i < bytes; i++) dst[i] = BitRev[s[i]];
                else
                    for (var i = 0; i < bytes; i++) dst[i] = s[i];
            }
            if (_asio != IntPtr.Zero) V<DVoid>(_asio, 23)(_asio); // outputReady
            return;
        }
        if (_dop)
        {
            if (_dopInt.Length < _bufFrames * 2) return;
            int got = src.ReadDopInt32(_dopInt.AsSpan(0, _bufFrames * 2));
            if (got >= 2)
            {
                byte last = (byte)((uint)_dopInt[got - 1] >> 24);
                if (last is 0x05 or 0xFA) _dopSilenceMarker = last == 0x05 ? (byte)0xFA : (byte)0x05;
            }
            for (var i = got & ~1; i + 1 < _bufFrames * 2; i += 2)
            {
                int sil = (_dopSilenceMarker << 24) | 0x00696900;
                _dopInt[i] = sil;
                _dopInt[i + 1] = sil;
                _dopSilenceMarker = _dopSilenceMarker == 0x05 ? (byte)0xFA : (byte)0x05;
            }
            for (var ch = 0; ch < 2; ch++)
            {
                var dst = _chBufs[ch, index];
                if (dst == IntPtr.Zero) continue;
                if (_sampleTypes[ch] == ASIOSTInt32LSB)
                {
                    var p = (int*)dst;
                    for (var i = 0; i < _bufFrames; i++) p[i] = _dopInt[2 * i + ch];
                }
                else if (_sampleTypes[ch] == ASIOSTInt24LSB)
                {
                    var p = (byte*)dst;
                    for (var i = 0; i < _bufFrames; i++)
                    {
                        int v = _dopInt[2 * i + ch] >> 8;
                        p[3 * i] = (byte)v; p[3 * i + 1] = (byte)(v >> 8); p[3 * i + 2] = (byte)(v >> 16);
                    }
                }
            }
            if (_asio != IntPtr.Zero) V<DVoid>(_asio, 23)(_asio); // outputReady
            return;
        }
        if (_mix.Length < _bufFrames * 2) return;
        src.Read(_mix.AsSpan(0, _bufFrames * 2));
        for (var ch = 0; ch < 2; ch++)
        {
            var dst = _chBufs[ch, index];
            if (dst == IntPtr.Zero) continue;
            switch (_sampleTypes[ch])
            {
                case ASIOSTFloat32LSB:
                {
                    var p = (float*)dst;
                    for (var i = 0; i < _bufFrames; i++) p[i] = _mix[2 * i + ch];
                    break;
                }
                case ASIOSTInt32LSB:
                {
                    var p = (int*)dst;
                    for (var i = 0; i < _bufFrames; i++) p[i] = (int)Math.Clamp(Math.Round(_mix[2 * i + ch] * 2147483648.0), int.MinValue, int.MaxValue);
                    break;
                }
                case ASIOSTInt24LSB:
                {
                    var p = (byte*)dst;
                    for (var i = 0; i < _bufFrames; i++)
                    {
                        int v = (int)Math.Clamp(Math.Round(_mix[2 * i + ch] * 8388608.0), -8388608, 8388607);
                        p[3 * i] = (byte)v; p[3 * i + 1] = (byte)(v >> 8); p[3 * i + 2] = (byte)(v >> 16);
                    }
                    break;
                }
                case ASIOSTInt16LSB:
                {
                    var p = (short*)dst;
                    for (var i = 0; i < _bufFrames; i++) p[i] = (short)Math.Clamp(_mix[2 * i + ch] * 32767.0, -32768, 32767);
                    break;
                }
            }
        }
        if (_asio != IntPtr.Zero) V<DVoid>(_asio, 23)(_asio); // outputReady
    }

    public void Start() { if (_asio != IntPtr.Zero && !_running) { V<DStart>(_asio, 7)(_asio); _running = true; } }
    public void Pause() { if (_asio != IntPtr.Zero && _running) { V<DStart>(_asio, 8)(_asio); _running = false; } }

    public void Close()
    {
        Pause();
        if (_asio != IntPtr.Zero)
        {
            try { V<DStart>(_asio, 20)(_asio); } catch { } // disposeBuffers
            try { Marshal.Release(_asio); } catch { }
            _asio = IntPtr.Zero;
        }
        if (_bufInfosPtr != IntPtr.Zero) { Marshal.FreeHGlobal(_bufInfosPtr); _bufInfosPtr = IntPtr.Zero; }
        if (_callbacksPtr != IntPtr.Zero) { Marshal.FreeHGlobal(_callbacksPtr); _callbacksPtr = IntPtr.Zero; }
        _keep.Clear();
    }

    public void Dispose() => Close();
}
