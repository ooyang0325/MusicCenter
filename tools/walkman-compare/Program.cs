using MusicCenter.Core; using System.Collections.Concurrent;
// Read-only comparison: data already in the player's files against our analysis of the same file. args: songs per format, folders separated by ";", seconds to run. Writes res.txt
var n=int.Parse(args[0]); var tables=ToneTables.Load(ToneTables.FindInstalled()!); var cc=new CoverCache(Directory.CreateTempSubdirectory("wmc").FullName);
var files=args[1].Split(';').SelectMany(d=>Library.Scan(d)).Where(f=>{ try{ return SmfmfTag.Read(f)!=null; }catch{ return false; } }).ToArray(); Console.WriteLine(files.Length+" songs with SMFMF"); var rnd=new Random(7); rnd.Shuffle(files); var groups=new ConcurrentDictionary<string,int>(); var res=new ConcurrentBag<(string g,string r,string f)>(); var sw=System.Diagnostics.Stopwatch.StartNew(); var limit=args.Length>2?int.Parse(args[2]):60;
Parallel.ForEach(files,new ParallelOptions{MaxDegreeOfParallelism=4},f=>{ if(sw.Elapsed.TotalSeconds>limit) return; string g; double dur; int rate;
 try{ using var t=TagLib.File.Create(f); g=$"{Path.GetExtension(f)} {t.Properties.AudioSampleRate}/{t.Properties.BitsPerSample}"; dur=t.Properties.Duration.TotalSeconds; rate=t.Properties.AudioSampleRate; }catch{ return; }
 if(groups.AddOrUpdate(g,1,(_,v)=>v+1)>n) return;
 try{ var a=SmfmfTag.Read(f)!; var b=ToneAnalyzer.Analyze(f,tables); var A=Smfmf.Read(a).ToDictionary(x=>x.Id); var B=Smfmf.Read(b).ToDictionary(x=>x.Id);
  var r=a.AsSpan().SequenceEqual(b)?"SAME":string.Join(" ",A.Keys.Union(B.Keys).Select(k=>!A.ContainsKey(k)||!B.ContainsKey(k)?k+":missing":A[k].Data.AsSpan().SequenceEqual(B[k].Data)?"":$"{k}:{(A[k].Data.Length==B[k].Data.Length?A[k].Data.Zip(B[k].Data).Count(x=>x.First!=x.Second)+"/"+A[k].Data.Length+" max"+A[k].Data.Zip(B[k].Data).Max(x=>Math.Abs(x.First-x.Second)):"len "+A[k].Data.Length+">"+B[k].Data.Length)}").Where(x=>x!=""));
  res.Add((g,r,f+$" {dur:0}s")); }catch(Exception e){ res.Add((g,"ERR "+e.Message,f)); } });
foreach(var g in res.GroupBy(x=>x.g)) { Console.WriteLine($"{g.Key}: {g.Count(x=>x.r=="SAME")}/{g.Count()} identical; GBPM same {g.Count(x=>!x.r.Contains("GBPM"))}, STMM same {g.Count(x=>!x.r.Contains("STMM"))}"); foreach(var x in g.Where(x=>x.r!="SAME").Take(3)) Console.WriteLine("    "+x.r); }
File.WriteAllLines("res.txt",res.Select(x=>x.g+"\t"+x.r+"\t"+x.f));
