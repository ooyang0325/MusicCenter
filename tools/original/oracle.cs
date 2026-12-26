using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Runtime.InteropServices; using System.Security.Cryptography; using System.Text; using System.Threading;

// Runs the user's own MMLib11.dll without registration, in the call order of Music Center (local comparison only).
static class Oracle
{
    const CallingConvention S = CallingConvention.StdCall;
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string f);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);
    [DllImport("ole32")] static extern int CoInitializeEx(IntPtr r, int f);
    [DllImport("oleaut32")] static extern int VariantClear(IntPtr v);
    [DllImport("oleaut32")] static extern int SafeArrayAccessData(IntPtr a, out IntPtr p);
    [DllImport("oleaut32")] static extern int SafeArrayUnaccessData(IntPtr a);
    [DllImport("oleaut32")] static extern int SafeArrayGetUBound(IntPtr a, int d, out int u);
    [DllImport("oleaut32")] static extern int SafeArrayGetLBound(IntPtr a, int d, out int l);
    [UnmanagedFunctionPointer(S)] delegate int DGetClass(ref Guid c, ref Guid i, out IntPtr p);
    [UnmanagedFunctionPointer(S)] delegate int DCreate(IntPtr t, IntPtr outer, ref Guid i, out IntPtr p);
    [UnmanagedFunctionPointer(S)] delegate int DQI(IntPtr t, ref Guid i, out IntPtr p);
    [UnmanagedFunctionPointer(S)] delegate int D0(IntPtr t);
    [UnmanagedFunctionPointer(S)] delegate int DOut(IntPtr t, out IntPtr p);
    [UnmanagedFunctionPointer(S)] delegate int DAdvise(IntPtr t, IntPtr s, out int c);
    [UnmanagedFunctionPointer(S)] delegate int DSetParam(IntPtr t, int id, int a, int b, int c, int d); // VARIANT by value
    [UnmanagedFunctionPointer(S)] delegate int DGetVar(IntPtr t, int id, IntPtr v);
    [UnmanagedFunctionPointer(S)] delegate int DInput(IntPtr t, IntPtr buf, int n, int last, int async_);
    [UnmanagedFunctionPointer(S)] delegate int DFormat(IntPtr t, ushort ch, int rate, ushort bits);
    [UnmanagedFunctionPointer(S)] delegate int DCheck(IntPtr t, IntPtr p, int n);
    [UnmanagedFunctionPointer(S)] delegate int DMerge(IntPtr t, IntPtr a, int na, IntPtr b, int nb, IntPtr v);
    [UnmanagedFunctionPointer(S)] delegate int DRef(IntPtr t);
    [UnmanagedFunctionPointer(S)] delegate int DReady(IntPtr t, int err);
    [UnmanagedFunctionPointer(S)] delegate int DProgress(IntPtr t, int state, int err);

    static T V<T>(IntPtr o, int slot) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * 4), typeof(T)); }
    static readonly List<object> Keep = new List<object>();
    static readonly List<string> Events = new List<string>();
    static readonly ManualResetEvent Done = new ManualResetEvent(false);
    static int doneState = -1, doneErr = -1, readyCount, readyBad;
    static Guid IidUnk = new Guid("00000000-0000-0000-C000-000000000046"), IidFactory = new Guid("00000001-0000-0000-C000-000000000046"),
        IidCpc = new Guid("B196B284-BAB4-101A-B69C-00AA00341D07"), IidEvents = new Guid("750F4B11-E128-418C-AAF7-581C3E4BB2FE"),
        Clsid = new Guid("8DE9ED2D-8CFB-4B33-B8E3-CEE06F2903E3"), IidAnalysis = new Guid("0959C485-A191-4508-A338-9E2B3813A166");

    [UnmanagedFunctionPointer(S)] delegate int DNext(IntPtr t, int n, IntPtr v, out int got);
    static string Ids(IntPtr o, int slot)
    {
        IntPtr u, e; Guid g = new Guid("00020404-0000-0000-C000-000000000046"); if (V<DOut>(o, slot)(o, out u) < 0 || V<DQI>(u, 0)(u, ref g, out e) < 0) return "failed";
        var next = V<DNext>(e, 3); var v = Marshal.AllocHGlobal(16); int got; var l = new List<string>(); while (l.Count < 500 && next(e, 1, v, out got) == 0 && got == 1) l.Add(Marshal.ReadInt32(v, 8).ToString("X")); return string.Join(" ", l.ToArray());
    }
    static int Params(string dll)
    {
        var o = Create(dll); Hr("Run", V<D0>(o, 7)(o)); Console.WriteLine("EnumParameterIDs (hex): " + Ids(o, 12)); Console.WriteLine("EnumResultIDs (hex): " + Ids(o, 18));
        foreach (int id in new[] { 0, 1, 2, 3, 4, 5, 0xf8e0001, 0xf8e0002, 0xf8e0003, 0xf8e0004 }) Console.WriteLine("GetParameter " + id.ToString("X") + " = " + Read(o, id, Path.Combine(Path.GetTempPath(), "oracle_param"), ".x", 14));
        foreach (int r in new[] { 7999, 8000, 11025, 12345, 44100, 96000, 96001, 192000 }) foreach (ushort c in new ushort[] { 1, 2, 3 }) foreach (ushort b in new ushort[] { 8, 16, 24, 32 }) { int hr = V<DFormat>(o, 16)(o, c, r, b); if (hr == 0 || (c == 2 && b == 16)) Console.WriteLine("SetInputPCMFormat ch=" + c + " rate=" + r + " bits=" + b + " -> 0x" + hr.ToString("X8")); }
        foreach (int ms in new[] { 29999, 30000, 3600000, 3600001 }) Console.WriteLine("SetParameter(5," + ms + ") -> 0x" + V<DSetParam>(o, 13)(o, 5, 22, 0, ms, 0).ToString("X8"));
        return 0;
    }
    static IntPtr MakeSink()
    {
        DQI qi = delegate(IntPtr t, ref Guid i, out IntPtr p) { p = i == IidUnk || i == IidEvents ? t : IntPtr.Zero; return p == IntPtr.Zero ? unchecked((int)0x80004002) : 0; };
        DRef ar = t => 1; DReady rd = (t, e) => { readyCount++; if (e != 0) { readyBad++; lock (Events) Events.Add("ready err=" + e); } return 0; };
        DProgress pr = (t, s, e) => { lock (Events) Events.Add("progress state=" + s + " err=" + e); doneState = s; doneErr = e; Done.Set(); return 0; };
        var o = Marshal.AllocHGlobal(4); var vt = Marshal.AllocHGlobal(20); int k = 0;
        foreach (Delegate d in new Delegate[] { qi, ar, ar, rd, pr }) { Keep.Add(d); Marshal.WriteIntPtr(vt, 4 * k++, Marshal.GetFunctionPointerForDelegate(d)); }
        Marshal.WriteIntPtr(o, vt); return o;
    }
    static void Hr(string what, int hr) { if (hr < 0) throw new Exception(what + " hr=0x" + hr.ToString("X8")); }

    static IntPtr Create(string dll)
    {
        CoInitializeEx(IntPtr.Zero, 0);
        var h = LoadLibraryW(dll); if (h == IntPtr.Zero) throw new Exception("LoadLibrary failed, win32=" + Marshal.GetLastWin32Error());
        var f = (DGetClass)Marshal.GetDelegateForFunctionPointer(GetProcAddress(h, "DllGetClassObject"), typeof(DGetClass));
        IntPtr cf, o; Hr("DllGetClassObject", f(ref Clsid, ref IidFactory, out cf));
        Hr("CreateInstance", V<DCreate>(cf, 3)(cf, IntPtr.Zero, ref IidAnalysis, out o)); return o;
    }
    static byte[] Bytes(IntPtr v)
    {
        var a = Marshal.ReadIntPtr(v, 8); int u, l; IntPtr p; SafeArrayGetUBound(a, 1, out u); SafeArrayGetLBound(a, 1, out l); Hr("SafeArrayAccessData", SafeArrayAccessData(a, out p));
        var b = new byte[u - l + 1]; Marshal.Copy(p, b, 0, b.Length); SafeArrayUnaccessData(a); return b;
    }
    static string Sha(byte[] b) { using (var s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }
    static string J(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\""; }

    // Reads one result id: scalar -> JSON value, blob/text -> file <base>.<suffix>.
    static string Read(IntPtr res, int id, string file, string suffix, int slot = 8)
    {
        var v = Marshal.AllocHGlobal(16); for (int i = 0; i < 16; i += 4) Marshal.WriteInt32(v, i, 0);
        try
        {
            int hr = V<DGetVar>(res, slot)(res, id, v); if (hr != 0) return "{\"hr\":\"0x" + hr.ToString("X8") + "\"}";
            int vt = (ushort)Marshal.ReadInt16(v); string head = "{\"vt\":" + vt + ",";
            if (vt == 2 || vt == 11) return head + "\"value\":" + Marshal.ReadInt16(v, 8) + "}";
            if (vt == 4) { int bits = Marshal.ReadInt32(v, 8); return head + "\"value\":" + BitConverter.ToSingle(BitConverter.GetBytes(bits), 0).ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ",\"bits\":\"" + bits.ToString("X8") + "\"}"; }
            if (vt == 3 || vt == 22) return head + "\"value\":" + Marshal.ReadInt32(v, 8) + "}";
            byte[] b = vt == 8 ? Encoding.UTF8.GetBytes(Marshal.PtrToStringBSTR(Marshal.ReadIntPtr(v, 8))) : (vt & 0x2000) != 0 ? Bytes(v) : null;
            if (b == null) return head + "\"value\":null}";
            File.WriteAllBytes(file + suffix, b); return head + "\"file\":" + J(Path.GetFileName(file + suffix)) + ",\"size\":" + b.Length + ",\"sha256\":\"" + Sha(b) + "\"}";
        }
        finally { VariantClear(v); Marshal.FreeHGlobal(v); }
    }

    static int Main(string[] a)
    {
        try
        {
            string dll = Environment.GetEnvironmentVariable("MMLIB11"); var pos = new List<string>(); var opt = new Dictionary<string, string>();
            foreach (var s in a) if (s.StartsWith("--")) { int e = s.IndexOf('='); opt[e < 0 ? s.Substring(2) : s.Substring(2, e - 2)] = e < 0 ? "" : s.Substring(e + 1); } else pos.Add(s);
            if (opt.ContainsKey("dll")) dll = opt["dll"];
            dll = Path.GetFullPath(dll ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\re_tone\bin\MMLib11.dll"));
            if (pos.Count == 1 && pos[0] == "params") return Params(dll);
            if (pos.Count > 0 && pos[0] == "check") return Check(dll, pos);
            if (pos.Count > 0 && pos[0] == "merge") return Merge(dll, pos);
            if (pos.Count != 2) { Console.Error.WriteLine("oracle in.wav outdir [--dll=] [--chunk=4096] [--untrimmed] [--loud] [--debug=1..4 digits, 1=frame features] [--extra] [--maxms=N]\noracle params\noracle check a.smfmf...\noracle merge base.smfmf new.smfmf out.smfmf"); return 2; }
            return Analyse(dll, pos[0], pos[1], opt);
        }
        catch (Exception ex) { Console.WriteLine("{\"error\":" + J(ex.Message) + "}"); return 1; }
    }

    static int Analyse(string dll, string wav, string dir, Dictionary<string, string> opt)
    {
        var w = File.ReadAllBytes(wav); ushort ch = 0, bits = 0; int rate = 0, off = 0, len = 0;
        for (int p = 12; p + 8 <= w.Length;)
        {
            string id = Encoding.ASCII.GetString(w, p, 4); int n = BitConverter.ToInt32(w, p + 4); p += 8;
            if (id == "fmt ") { ch = BitConverter.ToUInt16(w, p + 2); rate = BitConverter.ToInt32(w, p + 4); bits = BitConverter.ToUInt16(w, p + 14); }
            if (id == "data") { off = p; len = Math.Min(n, w.Length - p); break; }
            p += n + (n & 1);
        }
        Directory.CreateDirectory(dir); string file = Path.Combine(dir, Path.GetFileNameWithoutExtension(wav));
        int chunk = opt.ContainsKey("chunk") ? int.Parse(opt["chunk"]) : 4096; bool trim = !opt.ContainsKey("untrimmed");
        var o = Create(dll); var log = new List<string>(); IntPtr cpc, cp; int cookie;
        Hr("QI IConnectionPointContainer", V<DQI>(o, 0)(o, ref IidCpc, out cpc)); Hr("FindConnectionPoint", V<DQI>(cpc, 4)(cpc, ref IidEvents, out cp));
        Hr("Advise", V<DAdvise>(cp, 5)(cp, MakeSink(), out cookie));
        Hr("Run", V<D0>(o, 7)(o));
        int hf = V<DFormat>(o, 16)(o, ch, rate, bits); string j = "{\"channels\":" + ch + ",\"rate\":" + rate + ",\"bits\":" + bits + ",\"bytes\":" + len + ",\"hrFormat\":\"0x" + hf.ToString("X8") + "\"";
        if (hf < 0) { Console.WriteLine(j + "}"); File.WriteAllText(file + ".json", j + "}"); return 3; }
        // Music Center passes VT_BOOL 1 here, not VARIANT_TRUE (-1); the DLL therefore leaves loudness measurement off. --loud sends -1.
        int on = opt.ContainsKey("loud") ? 0xffff : 1; Hr("SetParameter(4)", V<DSetParam>(o, 13)(o, 4, 11, 0, on, 0));
        if (opt.ContainsKey("maxms")) Hr("SetParameter(5)", V<DSetParam>(o, 13)(o, 5, 22, 0, int.Parse(opt["maxms"]), 0));
        if (opt.ContainsKey("debug")) foreach (char c in opt["debug"].Length > 0 ? opt["debug"] : "1") Hr("SetParameter(debug)", V<DSetParam>(o, 13)(o, 0xf8e0000 + c - 48, 11, 0, 0xffff, 0));
        if (opt.ContainsKey("extra")) Hr("SetParameter(extra)", V<DSetParam>(o, 13)(o, 0xf8e0004, 11, 0, 0xffff, 0));
        int unit = trim ? bits / ch : 1, hi = 0, calls = 0; var sw = Stopwatch.StartNew(); var buf = Marshal.AllocHGlobal(chunk + 16);
        for (int p = 0; ;)
        {
            int n = Math.Min(chunk, len - p); Marshal.Copy(w, off + p, buf, n); p += n; bool last = n < chunk; int send = n / unit * unit; // the DLL overwrites buf
            hi = V<DInput>(o, 15)(o, buf, send, last ? 1 : 0, 0); calls++;
            if (hi < 0 || last) break;
        }
        double t = sw.Elapsed.TotalSeconds; j += ",\"chunk\":" + chunk + ",\"calls\":" + calls + ",\"hrInput\":\"0x" + hi.ToString("X8") + "\",\"analysisSeconds\":" + t.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
        if (hi >= 0 && !Done.WaitOne(60000)) j += ",\"timeout\":true";
        j += ",\"state\":" + doneState + ",\"mmer\":" + doneErr + ",\"readyEvents\":" + readyCount + ",\"readyErrors\":" + readyBad; lock (Events) j += ",\"events\":[" + string.Join(",", Events.ConvertAll(J).ToArray()) + "]";
        IntPtr res; int hg = V<DOut>(o, 17)(o, out res); j += ",\"hrGetResult\":\"0x" + hg.ToString("X8") + "\"";
        if (hg >= 0)
        {
            j += ",\"results\":{"; var parts = new List<string>();
            parts.Add("\"89\":" + Read(res, 0x59, file, ".smfmf"));
            for (int id = 0; id < 0x59; id++) parts.Add("\"" + id + "\":" + Read(res, id, file, "." + id));
            parts.Add("\"90\":" + Read(res, 0x5a, file, ".r90"));
            if (opt.ContainsKey("debug"))
            {
                parts.Add("\"frames\":" + Read(res, 0xfee0001, file, ".frames")); parts.Add("\"text2\":" + Read(res, 0xfee0002, file, ".dbg2.txt"));
                parts.Add("\"text3\":" + Read(res, 0xfee0003, file, ".dbg3.txt")); parts.Add("\"block4\":" + Read(res, 0xfee0004, file, ".dbg4"));
                for (int k = 0; k < 0x24; k++) parts.Add("\"dbg" + k + "\":" + Read(res, 0xfee1000 + k, file, ".x"));
            }
            j += string.Join(",", parts.ToArray()) + "}";
        }
        j += "}"; File.WriteAllText(file + ".json", j); Console.WriteLine(Path.GetFileName(wav) + " mmer=" + doneErr + " t=" + t.ToString("F2") + "s");
        return doneErr == 0 ? 0 : 4;
    }
    static IntPtr Pin(byte[] b) { var p = Marshal.AllocHGlobal(b.Length + 16); Marshal.Copy(b, 0, p, b.Length); return p; }
    static int Check(string dll, List<string> pos)
    {
        var o = Create(dll);
        for (int i = 1; i < pos.Count; i++) { var b = File.ReadAllBytes(pos[i]); int hr = V<DCheck>(o, 19)(o, Pin(b), b.Length); Console.WriteLine(Path.GetFileName(pos[i]) + " IsSmfmfUpdatable=0x" + hr.ToString("X8") + (hr == 0 ? " S_OK" : hr == 1 ? " S_FALSE" : " error")); }
        return 0;
    }
    static int Merge(string dll, List<string> pos)
    {
        var o = Create(dll); byte[] x = File.ReadAllBytes(pos[1]), y = File.ReadAllBytes(pos[2]); var v = Marshal.AllocHGlobal(16); for (int i = 0; i < 16; i += 4) Marshal.WriteInt32(v, i, 0);
        int hr = V<DMerge>(o, 21)(o, Pin(x), x.Length, Pin(y), y.Length, v); Console.Write("MergeSmfmf=0x" + hr.ToString("X8")); if (hr != 0) { Console.WriteLine(); return 4; }
        var r = Bytes(v); File.WriteAllBytes(pos[3], r); Console.WriteLine(" size=" + r.Length + " sha256=" + Sha(r)); return 0;
    }
}
