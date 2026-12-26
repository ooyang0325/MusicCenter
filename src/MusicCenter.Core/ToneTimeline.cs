using System.Buffers.Binary;
namespace MusicCenter.Core;

/// <summary>The STMM block: key segments, then beats, chords and sections as timed events.</summary>
static class ToneTimeline
{
    static readonly (uint Degree, uint Accidental)[] Degrees = [(1, 0), (1, 2), (2, 0), (3, 1), (3, 0), (4, 0), (4, 2), (5, 0), (5, 2), (6, 0), (7, 1), (7, 0)];

    public static byte[] Build(ToneRhythm r, ToneStructure s, int rate, int channels, int bits, int lead)
    {
        var ev = new List<(ushort At, uint Code, uint Time)>(); var segments = new List<(int First, int Last, int Measures, int Key)>();
        var parts = Parts(r, s, i => Samples(r.Time[i], rate)); int nb = r.Beats, first = 0, measures = 1;
        ushort at = 0; uint time = 0, nm = 1;
        void Event(uint code) => ev.Add((at, code, time));
        void Meta(uint kind, int value) => Event((0x5E | nm) << 23 | (uint)(value & 0xFFFF) << 7 | kind);
        void Chord(int i) { var (d, a) = Degrees[(r.Chord[i] % 12 - s.Key[i] + 12) % 12]; Event(0x09000000 | (r.Chord[i] < 12 ? 0x24u : 0x22u) << 5 | d << 2 | a); }
        void Part(int i, bool due)
        {
            if (parts.Count == 0) return;
            var t = (uint)(parts[0].Time + lead); if (due ? t <= time : t == time) Event(0x10000000 | nm << 23 | (uint)parts[0].Kind << 7);
            if (t <= time) parts.RemoveAt(0);
        }
        void Close(int key) { segments.Add((first, ev.Count - 1, measures, key)); measures = 1; }

        for (var i = 0; i < nb; i++)
        {
            int bar = ToneRhythm.Bar(i) - ToneRhythm.Bar(0) + 1; nm = i == 0 || ToneRhythm.Bar(i) != ToneRhythm.Bar(i - 1) ? 1u : 0;
            at = (ushort)(bar << 4 | ToneRhythm.InBar(i) & 15); time = (uint)(Samples(r.Time[i], rate) + lead);
            if (i == 0) { Meta(1, 0); Meta(0x10, 0); Meta(2, s.Key[0] + 1); Meta(3, (int)r.Bpm); Meta(4, 0); Part(i, true); Chord(i); }
            measures += (int)nm;
            if (i > 0 && s.Key[i] != s.Key[i - 1]) { Meta(1, segments.Count + 1); Close(s.Key[i - 1]); first = ev.Count - 1; Meta(2, s.Key[i] + 1); }
            if (i > 0 && r.Chord[i] % 12 != r.Chord[i - 1] % 12) Chord(i);
            Event(0x010000FF | nm << 21); Part(i, false);
        }
        Meta(0x11, 0); Meta(1, 0xFFFF); Close(s.Key[nb - 1]);

        var m = new MemoryStream();
        void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); m.Write(b); }
        void U16(int v) { m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
        U32((uint)(segments.Count * 58 + 2)); U16(segments.Count);
        for (var i = 0; i < segments.Count; i++)
        {
            var g = segments[i]; U16(i); U32((uint)g.First * 10); U32((uint)g.Last * 10); for (var k = 0; k < 4; k++) U32(uint.MaxValue);
            U32(BitConverter.SingleToUInt32Bits(r.Bpm)); m.WriteByte(4); m.WriteByte(4); U16(g.Measures); U16(g.Key + 1 | 0x80); m.Write(new byte[22]);
        }
        var types = ev.GroupBy(e => e.Code >> 24).OrderBy(x => x.Key).ToArray(); var end = ev[^1].Time;
        U32((uint)(0x24 + 4 * types.Length + 10 * ev.Count)); U32((uint)(0x1C + 4 * types.Length)); U32((uint)rate); U32(end); U32(0); U32(end == 0 ? 0 : end - 1);
        m.WriteByte((byte)channels); m.WriteByte((byte)bits); U16(types.Length); U32(uint.MaxValue); U32((uint)ev.Count);
        foreach (var x in types) U32(x.Key << 24 | (uint)x.Count());
        U32((uint)ev.Count * 10); foreach (var e in ev) { U16(e.At); U32(e.Code); U32(e.Time); }
        return m.ToArray();
    }

    static int Samples(float ms, int rate) => (int)(rate * (double)0.0010000000474974513f * ms);

    /// <summary>1 intro, 2..7 sections, 8 chorus, 10 unrepeated, 31 ending.</summary>
    static List<(int Kind, int Time)> Parts(ToneRhythm r, ToneStructure s, Func<int, int> time)
    {
        var o = new List<(int, int)>(); int prev = -2, cnt = 0, nb = r.Beats;
        for (var i = nb - 1; i >= 0; i--)
        {
            if (i != nb - 1 && (s.Label[i] != prev || i == 0))
            {
                var kind = prev == s.ChorusLabel || i + 1 == s.ChorusBeat ? 8 : prev == -1 ? i == 0 ? 1 : cnt == 0 ? 31 : 10 : i == 0 ? 1 : prev is >= 0 and <= 5 ? prev + 2 : 0;
                if (kind != 0) o.Insert(0, (kind, kind == 1 ? 0 : time(i + 1)));
                cnt++;
            }
            prev = s.Label[i];
        }
        return o;
    }
}
