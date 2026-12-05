using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.IO;
#if !NETFRAMEWORK
using System.Text.Json;
#endif
namespace Evan {
 // Pure geometry/evidence layer. No CAD API and no dependency on drawing names.
 public sealed class FrameEvidence {
  public FrameRules.Bounds Box;
  public string Kind,Label,Fingerprint,StructureFingerprint;
  public bool ExplicitName,Border,HasContent,LegacyRecommended,Learned,ExplicitSelection;
  public bool DoubleBorder,TitleCorner,StandardRatio,Rejected;
  public int InteriorCount;
  public int Score;
  public string Reason;
  public bool Recommended;
 }
 public static class FrameEngine {
  public static void Evaluate(List<FrameEvidence> items){
   foreach(var e in items){
    int s=0;var reasons=new List<string>();
    if(e.Border){s+=35;reasons.Add("矩形边界");}
    if(e.ExplicitName){s+=25;reasons.Add("图框命名");}
    if(e.HasContent){s+=15;reasons.Add("内部内容");}
    if(e.InteriorCount>=5){s+=10;reasons.Add("内容结构");}
    double a=Math.Max(e.Box.W,e.Box.H)/Math.Min(e.Box.W,e.Box.H);
    if(a>=1.25&&a<=1.65){s+=10;reasons.Add("常见图幅比例");}
    int peers=items.Count(f=>!ReferenceEquals(e,f)&&f.Kind==e.Kind&& !FrameRules.Contains(e.Box,f.Box)&&!FrameRules.Contains(f.Box,e.Box)&&Math.Abs(f.Box.W/f.Box.H-e.Box.W/e.Box.H)<=.015&&Math.Abs(f.Box.W/e.Box.W-1)<=.03);
    if(peers>=2){s+=10;reasons.Add("同尺寸重复");}
    if(e.LegacyRecommended){s+=15;reasons.Add("外框层级");}
    if(e.DoubleBorder){s+=25;reasons.Add("内外框配对");}
    if(e.TitleCorner){s+=20;reasons.Add("角部标题栏结构");}
    if(e.Learned){s+=65;reasons.Add("已学习几何");}
    if(e.ExplicitSelection){s+=100;reasons.Add("用户指定");}
    e.Score=Math.Min(100,s);
    // Keep 1.1's conservative baseline; newly discovered geometry is review-first.
    // A learned pattern is eligible only with an independently detected border.
    e.Recommended=e.ExplicitSelection||(!e.Rejected&&(
      (e.Kind=="图块"&&e.ExplicitName&&e.LegacyRecommended)||
      (e.Border&&e.HasContent&&e.DoubleBorder&&(e.StandardRatio||e.TitleCorner))||
      (e.Learned&&e.Border&&(e.Kind=="图块"||e.HasContent))));
    if(e.Rejected&&!e.ExplicitSelection){e.Score=Math.Min(e.Score,44);reasons.Add("已排除样本");}
    else if(!e.Recommended&&e.Kind!="图块"&&!e.DoubleBorder){e.Score=Math.Min(e.Score,44);reasons.Add("单矩形证据不足");}
    e.Reason=string.Join(" / ",reasons);
   }
   // Resolve actual sheet relationships after evidence scoring. Weak large enclosures cannot
   // suppress valid child sheets; multiple independently supported children beat group borders.
   var recommended=items.Where(e=>e.Recommended).ToList();
   foreach(var e in recommended.Where(e=>!e.ExplicitSelection)){
    var kids=recommended.Where(k=>!ReferenceEquals(e,k)&&SheetStructure.Inside(e.Box,k.Box)&&k.Box.W*k.Box.H<e.Box.W*e.Box.H*.65).ToList();
    if(kids.Any(k=>kids.Any(q=>!ReferenceEquals(k,q)&&Overlap(k.Box,q.Box)<.12))){
     e.Recommended=false;e.Score=Math.Min(e.Score,44);e.Reason+=" / 多张独立图框的总包络";
    }
   }
   var accepted=new List<FrameEvidence>();
   int Priority(FrameEvidence e)=>e.ExplicitSelection?5:e.Kind=="图块"&&e.ExplicitName?4:e.DoubleBorder&&e.TitleCorner?3:e.DoubleBorder?2:1;
   foreach(var e in items.Where(x=>x.Recommended).OrderByDescending(Priority).ThenByDescending(x=>x.Box.W*x.Box.H)){
    if(!e.ExplicitSelection&&accepted.Any(f=>!ReferenceEquals(f,e)&&Overlap(e.Box,f.Box)>.80)){
     e.Recommended=false;e.Score=Math.Min(e.Score,44);e.Reason+=" / 与可信图框重叠";
    }else accepted.Add(e);
   }
   foreach(var e in items.Where(x=>!x.Recommended)){
    if(accepted.Any(f=>Overlap(e.Box,f.Box)>.90)){e.Score=Math.Min(e.Score,44);e.Reason+=" / 图框内部或重复边界";}
   }
   var possible=items.Where(e=>!e.Recommended&&!e.Rejected&&e.Border&&e.HasContent&&e.StandardRatio&&e.InteriorCount>=5&&!accepted.Any(f=>Overlap(e.Box,f.Box)>.9)).ToList();
   var repeated=possible.Where(e=>possible.Count(q=>!ReferenceEquals(e,q)&&Overlap(e.Box,q.Box)<.05&&Math.Abs(q.Box.W/e.Box.W-1)<.012&&Math.Abs(q.Box.H/e.Box.H-1)<.012)>=2).ToList();
   foreach(var e in repeated){
    if(repeated.Any(q=>!ReferenceEquals(e,q)&&SheetStructure.Inside(q.Box,e.Box)))continue;
    e.Score=Math.Max(e.Score,45);e.Reason+=" / 同规格独立外框待确认";
   }
  }
  public static List<T> Resolve<T>(IEnumerable<T> source,Func<T,FrameEvidence> evidence,Func<T,int> rank,IEnumerable<FrameRules.Bounds> geometry,bool includePending,FrameLibrary library=null){
   var all=source.ToList();var contents=geometry.ToList();
   var borders=all.Select(evidence).Where(e=>e.Border).Select(e=>e.Box).ToList();
   foreach(var f in all){
    var e=evidence(f);e.HasContent=FrameRules.HasInteriorContent(e.Box,contents);
    e.InteriorCount=contents.Count(b=>FrameRules.Contains(e.Box,b)&&b.W*b.H<e.Box.W*e.Box.H*.8);
    if(e.Kind!="图块"&&e.Border){
     var structure=SheetStructure.Analyze(e.Box,borders,contents);
     e.DoubleBorder=structure.DoubleBorder;e.TitleCorner=structure.TitleCorner;e.StandardRatio=structure.StandardRatio;e.StructureFingerprint=structure.Signature;
    }
    if(library!=null){
     e.Rejected=library.IsRejected(e.Fingerprint)||library.IsRejected(e.StructureFingerprint);
     e.Learned=!e.Rejected&&(library.Match(e.Fingerprint)||library.Match(e.StructureFingerprint));
    }
   }
   var explicitOnly=all.Where(f=>evidence(f).ExplicitSelection).ToList();
   var explicitOuter=new HashSet<T>(FrameRules.MixedOuterOrder(explicitOnly,f=>evidence(f).Box.X,f=>evidence(f).Box.Y,f=>evidence(f).Box.W,f=>evidence(f).Box.H,rank));
   foreach(var f in explicitOnly)evidence(f).ExplicitSelection=explicitOuter.Contains(f);
   Evaluate(all.Select(evidence).ToList());
   var unique=new List<T>();
   foreach(var f in all.OrderByDescending(f=>evidence(f).Recommended).ThenByDescending(f=>evidence(f).Score)){
    var b=evidence(f).Box;
    if(unique.Any(g=>SheetStructure.Same(b,evidence(g).Box)))continue;
    unique.Add(f);
   }
   if(!includePending)unique.RemoveAll(f=>!evidence(f).Recommended);
   return SortRows(unique,f=>evidence(f).Box.X,f=>evidence(f).Box.Y,f=>evidence(f).Box.H);
  }
  // Independent topology provider: merge collinear fragments on both axes.
  // It proposes new review-only windows; cannot overrule established sheets.
  public static List<double[]> StitchedCandidates(IEnumerable<FrameRules.Segment> source,out bool limited){
   limited=false;
   var segs=source.Where(s=>Finite(s.X1)&&Finite(s.Y1)&&Finite(s.X2)&&Finite(s.Y2)).ToList();
   if(segs.Count==0)return new List<double[]>();
   if(segs.Count>50000){limited=true;return new List<double[]>();}
   var lengths=segs.Select(s=>Math.Max(Math.Abs(s.X2-s.X1),Math.Abs(s.Y2-s.Y1))).Where(x=>x>0).OrderBy(x=>x).ToList();
   if(lengths.Count==0)return new List<double[]>();
   double tol=Math.Max(1e-8,lengths[lengths.Count/2]*1e-5);
   double ox=segs.Min(s=>Math.Min(s.X1,s.X2)),oy=segs.Min(s=>Math.Min(s.Y1,s.Y2));
   if(segs.Any(s=>Math.Max(Math.Max(Math.Abs(s.X1-ox),Math.Abs(s.X2-ox)),Math.Max(Math.Abs(s.Y1-oy),Math.Abs(s.Y2-oy)))/tol>1e15)){limited=true;return new List<double[]>();}
   long Q(double x,double o)=>(long)Math.Round((x-o)/tol);
   var h=new Dictionary<long,List<(long lo,long hi)>>();var v=new Dictionary<long,List<(long lo,long hi)>>();
   void Add(Dictionary<long,List<(long lo,long hi)>> d,long key,long a,long b){
    if(!d.TryGetValue(key,out var z)){z=new List<(long,long)>();d[key]=z;}z.Add((Math.Min(a,b),Math.Max(a,b)));
   }
   foreach(var s in segs){
    if(Math.Abs(s.Y2-s.Y1)<=tol&&Math.Abs(s.X2-s.X1)>tol)Add(h,Q((s.Y1+s.Y2)/2,oy),Q(s.X1,ox),Q(s.X2,ox));
    else if(Math.Abs(s.X2-s.X1)<=tol&&Math.Abs(s.Y2-s.Y1)>tol)Add(v,Q((s.X1+s.X2)/2,ox),Q(s.Y1,oy),Q(s.Y2,oy));
   }
   void Merge(Dictionary<long,List<(long lo,long hi)>> d){
    foreach(var k in d.Keys.ToList()){var z=new List<(long lo,long hi)>();foreach(var p in d[k].OrderBy(x=>x.lo)){
      if(z.Count==0||p.lo>z[z.Count-1].hi+1)z.Add(p);else{var last=z[z.Count-1];z[z.Count-1]=(last.lo,Math.Max(last.hi,p.hi));}
    }d[k]=z;}
   }
   Merge(h);Merge(v);
   bool Covers(long x,long a,long b){for(long d=-1;d<=1;d++)if(v.TryGetValue(x+d,out var z)&&z.Any(p=>p.lo<=a+1&&p.hi>=b-1))return true;return false;}
   var rows=new Dictionary<(long,long),List<long>>();
   foreach(var kv in h)foreach(var p in kv.Value){var k=(p.lo,p.hi);if(!rows.TryGetValue(k,out var z)){z=new List<long>();rows[k]=z;}z.Add(kv.Key);}
   int checks=0;var result=new List<double[]>();
   foreach(var kv in rows){var ys=kv.Value.Distinct().OrderBy(y=>y).ToList();
    for(int a=0;a<ys.Count;a++)for(int b=a+1;b<ys.Count;b++){
     if(++checks>200000||result.Count>=5000){limited=true;return result;}
     long x1=kv.Key.Item1,x2=kv.Key.Item2,y1=ys[a],y2=ys[b];
     if(!FrameRules.Shape((x2-x1)*tol,(y2-y1)*tol)||!Covers(x1,y1,y2)||!Covers(x2,y1,y2))continue;
     result.Add(new[]{ox+x1*tol,oy+y1*tol,ox+x2*tol,oy+y2*tol});
    }
   }
   return result;
  }
  public static List<T> SortRows<T>(IEnumerable<T> source,Func<T,double> x,Func<T,double> y,Func<T,double> h){
   var remaining=source.OrderByDescending(f=>y(f)+h(f)/2).ToList();var result=new List<T>();
   while(remaining.Count>0){
    var first=remaining[0];double cy=y(first)+h(first)/2;
    var row=remaining.Where(f=>Math.Abs(y(f)+h(f)/2-cy)<=Math.Min(h(first),h(f))*.35).OrderBy(x).ThenByDescending(y).ToList();
    result.AddRange(row);foreach(var f in row)remaining.Remove(f);
   }
   return result;
  }  public static double Overlap(FrameRules.Bounds a,FrameRules.Bounds b){
   double w=Math.Max(0,Math.Min(a.X+a.W,b.X+b.W)-Math.Max(a.X,b.X));
   double h=Math.Max(0,Math.Min(a.Y+a.H,b.Y+b.H)-Math.Max(a.Y,b.Y));
   return w*h/Math.Max(1e-30,Math.Min(a.W*a.H,b.W*b.H));
  }
  public sealed class Primitive{
   public string Kind;public double X,Y,W,H;
   public Primitive(string kind,double x,double y,double w,double h){Kind=kind;X=x;Y=y;W=w;H=h;}
  }
  // Canonical normalized geometric signature; text values and block names are not stored.
  // Invariant to translation, positive uniform scale and primitive enumeration order.
  public static string Fingerprint(IEnumerable<Primitive> source){
   var a=source.Where(x=>x!=null&&Finite(x.X)&&Finite(x.Y)&&Finite(x.W)&&Finite(x.H)&&x.W>=0&&x.H>=0).ToList();
   if(a.Count<4||a.Count>20000)return null;
   double x0=a.Min(x=>x.X),y0=a.Min(x=>x.Y),w=a.Max(x=>x.X+x.W)-x0,h=a.Max(x=>x.Y+x.H)-y0;
   if(w<=0||h<=0)return null;
   double scale=Math.Max(w,h);
   string Q(double x)=>Math.Round(x/scale*10000).ToString(CultureInfo.InvariantCulture);
   var rows=a.Select(x=>x.Kind+":"+Q(x.X-x0)+","+Q(x.Y-y0)+","+Q(x.W)+","+Q(x.H)).OrderBy(x=>x,StringComparer.Ordinal);
   using(var sha=SHA256.Create())return "geom1:"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join(";",rows)))).Replace("-","").ToLowerInvariant();
  }
  // Learn loose-line/polyline frame templates from their normalized perimeter geometry.
  // Simple bare rectangles cannot become templates: require extra structural features.
  public static string PerimeterFingerprint(FrameRules.Bounds b,IEnumerable<Primitive> source){
   if(b.W<=0||b.H<=0)return null;
   double e=Math.Min(b.W,b.H)*.004,band=Math.Min(b.W,b.H)*.14;
   var result=new List<Primitive>{new Primitive("frame-window",b.X,b.Y,b.W,b.H)};
   int extra=0;
   foreach(var p in source){
    var q=new FrameRules.Bounds(p.X,p.Y,p.W,p.H);
    if(!FrameRules.Contains(b,q))continue;
    if(p.W<=e&&p.H<=e)continue;
    bool outerHorizontal=p.H<=e&&(Math.Abs(p.Y-b.Y)<=e||Math.Abs(p.Y-b.Y-b.H)<=e);
    bool outerVertical=p.W<=e&&(Math.Abs(p.X-b.X)<=e||Math.Abs(p.X-b.X-b.W)<=e);
    bool sameBox=FrameRules.Contains(q,b);
    // Use near-edge features rather than equipment content in the centre.
    bool inBand=p.X+p.W<=b.X+band||p.X>=b.X+b.W-band||p.Y+p.H<=b.Y+band||p.Y>=b.Y+b.H-band;
    if(!outerHorizontal&&!outerVertical&&!sameBox&&!inBand)continue;
    if(!outerHorizontal&&!outerVertical&&!sameBox)extra++;
    result.Add(new Primitive("window-"+p.Kind,p.X,p.Y,p.W,p.H));
    if(result.Count>20000)return null;
   }
   return extra>=2&&result.Count>=5?Fingerprint(result):null;
  }
  static bool Finite(double x)=>!double.IsNaN(x)&&!double.IsInfinity(x);
 }
 public sealed class FramePattern {
  public string Fingerprint{get;set;}
  public string Label{get;set;}
  public string CreatedUtc{get;set;}
  public bool Negative{get;set;}
 }
 public sealed class FrameLibrary {
  public int Schema{get;set;}=1;
  public List<FramePattern> Patterns{get;set;}=new List<FramePattern>();
  public static string DefaultPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Evan","frame-library-v3.json");
  public static bool Valid(string s)=>SheetStructure.Valid(s)||(s!=null&&System.Text.RegularExpressions.Regex.IsMatch(s,@"^geom1:[0-9a-f]{64}$"));
  public static FrameLibrary Read(string path){
   if(!File.Exists(path))return new FrameLibrary();
   if(new FileInfo(path).Length>4*1024*1024)throw new InvalidDataException("图框库过大");
   var a=JsonSerializer.Deserialize<FrameLibrary>(File.ReadAllText(path));
   if(a==null||a.Schema!=1||a.Patterns==null||a.Patterns.Count>10000||a.Patterns.Any(p=>p==null||!Valid(p.Fingerprint)))throw new InvalidDataException("图框库格式不正确");
   return a;
  }
  public static FrameLibrary Load(){return Read(File.Exists(DefaultPath)?DefaultPath:Path.Combine(Path.GetDirectoryName(DefaultPath),"frame-library-v2.json"));}
  static bool Equivalent(string a,string b)=>Valid(a)&&Valid(b)&&(a==b||SheetStructure.Match(a,b));
  public bool IsRejected(string s)=>Valid(s)&&Patterns.Any(p=>p.Negative&&Equivalent(p.Fingerprint,s));
  public bool Match(string s)=>Valid(s)&&!IsRejected(s)&&Patterns.Any(p=>!p.Negative&&Equivalent(p.Fingerprint,s));
  public bool Add(string s,string label)=>Record(s,label,false);
  public bool Reject(string s,string label)=>Record(s,label,true);
  bool Record(string s,string label,bool negative){
   if(!Valid(s))return false;
   var p=Patterns.FirstOrDefault(x=>x.Fingerprint==s);
   if(p!=null){if(p.Negative==negative)return false;p.Negative=negative;return true;}
   if(Patterns.Count>=10000)throw new InvalidDataException("图框库已达到上限");
   label=(label??"图框").Trim();if(label.Length>100)label=label.Substring(0,100);
   Patterns.Add(new FramePattern{Fingerprint=s,Label=label,CreatedUtc=DateTime.UtcNow.ToString("o"),Negative=negative});return true;
  }
  public int Merge(FrameLibrary other){int n=0;foreach(var p in other.Patterns){if(p.Negative){if(Reject(p.Fingerprint,p.Label))n++;}else if(!IsRejected(p.Fingerprint)&&Add(p.Fingerprint,p.Label))n++;}return n;}
  public void Save(string path){
   Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
   string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
   try{File.WriteAllText(tmp,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false));Compat.ReplaceFile(tmp,path);}
   finally{if(File.Exists(tmp))File.Delete(tmp);}
  }
 }
}








