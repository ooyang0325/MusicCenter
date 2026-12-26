using System; using System.IO; using System.Runtime.InteropServices;
// Runs the user's own OmgFsConvFilter.ax without registration, 16-bit 44.1 kHz stereo output (local comparison only).
static class O {
 [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryExW(string f,IntPtr z,int fl);
 [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate IntPtr Ctor(IntPtr t,IntPtr outer,ref int hr);
 [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int T0(IntPtr t);
 [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int Conv(IntPtr t,IntPtr src,ref IntPtr dst,IntPtr wfx,int frames,ref int got);
 [UnmanagedFunctionPointer(CallingConvention.ThisCall)] delegate int Flush(IntPtr t,IntPtr dst);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void To16(IntPtr a,IntPtr b);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetOut(IntPtr t,int bits,int rate,int ch);
 static T F<T>(IntPtr b,int a) where T:class { return (T)(object)Marshal.GetDelegateForFunctionPointer(new IntPtr(b.ToInt64()+a-0x61c60000),typeof(T)); }
 static int Main(string[] a){
  // in.raw rate channels bits(-32 = float) framesPerCall out.raw
  var h=LoadLibraryExW(@"C:\Program Files (x86)\Sony\Music Center\Sony.Earth\OmgFsConvFilter.ax",IntPtr.Zero,8); if(h==IntPtr.Zero){Console.WriteLine("load "+Marshal.GetLastWin32Error());return 1;}
  foreach(var job in a.Length==1?File.ReadAllLines(a[0]):new[]{string.Join("|",a)}){ var j=job.Split('|'); int rate=int.Parse(j[1]),ch=int.Parse(j[2]),bits=int.Parse(j[3]),per=int.Parse(j[4]); bool fl=bits<0; bits=Math.Abs(bits);
   var o=Marshal.AllocHGlobal(0x400); for(int i=0;i<0x400;i+=4) Marshal.WriteInt32(o,i,0); int hr=0; F<Ctor>(h,0x61c6567b)(o,IntPtr.Zero,ref hr); if(hr<0){Console.WriteLine("ctor");return 1;}
   Marshal.WriteInt16(o,0xb4,(short)ch); Marshal.WriteInt16(o,0xb6,(short)bits); Marshal.WriteInt32(o,0xb8,rate); Marshal.WriteInt32(o,0x17c,fl?0x13:bits==8?0x65:bits==16?0x10:bits==24?0x11:0x12);
   hr=F<T0>(h,0x61c63c43)(o); if(hr<0){Console.WriteLine("init");return 1;}
   var w=Marshal.AllocHGlobal(18); Marshal.WriteInt16(w,0,1); Marshal.WriteInt16(w,2,(short)ch); Marshal.WriteInt32(w,4,rate); Marshal.WriteInt16(w,12,(short)(ch*bits/8)); Marshal.WriteInt16(w,14,(short)bits);
   var d=File.ReadAllBytes(j[0]); int fr=ch*bits/8, oc=Math.Min(ch,2); var buf=Marshal.AllocHGlobal(per*fr); var conv=F<Conv>(h,0x61c643fd);
   using(var f=File.Create(j[5])){
    for(int p=0;p<d.Length/fr;p+=per){ int n=Math.Min(per,d.Length/fr-p); Marshal.Copy(d,p*fr,buf,n*fr); IntPtr x=IntPtr.Zero; int got=0; hr=conv(o,buf,ref x,w,n,ref got); if(hr<0){Console.WriteLine("conv "+hr.ToString("X"));return 1;} if(got>0){var r=new byte[got*oc*2]; Marshal.Copy(x,r,0,r.Length); f.Write(r,0,r.Length);} }
    var c=Marshal.ReadIntPtr(o,0x158); int cap=Marshal.ReadInt32(o,0x168); var fb=Marshal.AllocHGlobal(cap*oc*4+64); int m=F<Flush>(h,0x61c6c210)(c,fb); var t=F<To16>(h,0x61c6118d); var s=Marshal.AllocHGlobal(4);
    for(int i=0;i<m*oc;i++){ t(new IntPtr(fb.ToInt64()+4*i),s); f.WriteByte(Marshal.ReadByte(s,0)); f.WriteByte(Marshal.ReadByte(s,1)); }
    var q=Marshal.ReadIntPtr(Marshal.ReadIntPtr(c,0x24)); Console.WriteLine(Path.GetFileName(j[5])+" L="+Marshal.ReadInt32(q,0x10)+" up="+Marshal.ReadInt32(q,0x14)+" down="+Marshal.ReadInt32(q,0x18)+" band="+Marshal.ReadInt32(q,0xc)+" frames="+f.Length/oc/2+" tail="+m);
    if(j.Length>6) using(var g=File.Create(j[6])){ int L=Marshal.ReadInt32(q,0x10),up=Marshal.ReadInt32(q,0x14); var tb=Marshal.ReadIntPtr(q,0x2c); g.Write(BitConverter.GetBytes(Marshal.ReadInt32(q,0x38)),0,4); for(int i=0;i<up;i++) for(int k=0;k<L;k++) g.Write(BitConverter.GetBytes(Marshal.ReadInt32(Marshal.ReadIntPtr(tb,4*i),4*k)),0,4); }
   } }
  return 0; } }
