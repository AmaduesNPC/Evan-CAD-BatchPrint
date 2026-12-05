using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
namespace Evan {
public static class FrameRules {
 public static bool Ancillary(string n) {
  n=n??""; string u=n.ToUpperInvariant();
  return n.Contains("图签")||n.Contains("附件栏")||n.Contains("标题栏")||n.Contains("签名栏")||n.Contains("管口号")||n.Contains("粗糙度")||u.Contains("TITLEBLOCK")||u.Contains("TITLE_BLOCK");
 }
 public static bool Named(string n) {
  n=n??""; return !Ancillary(n)&&(n.Contains("图框")||n.IndexOf("FRAME",StringComparison.OrdinalIgnoreCase)>=0||Regex.IsMatch(n,@"(?:^|[^A-Za-z])TK",RegexOptions.IgnoreCase));
 }
 // Recognize standard paper names (A0-A6, ISO A series, optional direction/scale suffix).
 // A size alone does not make an arbitrary symbol a sheet: require a plausible ISO aspect ratio.
 public static bool PaperNamed(string n,double w,double h) {
  if(!Shape(w,h)||Ancillary(n))return false;
  n=(n??"").Trim();
  if(!Regex.IsMatch(n,@"^(?:ISO[\s_-]*)?A[0-6](?:$|[\s_\-（(横竖纵直加图])",RegexOptions.IgnoreCase))return false;
  double ratio=Math.Max(w,h)/Math.Min(w,h);
  return ratio>=1.30&&ratio<=1.60;
 }
 public static int BlockRank(string n,double w,double h,bool taught=false) {
  if(!Shape(w,h)||(!taught&&Ancillary(n)))return -1;
  if(taught||Named(n)||PaperNamed(n,w,h))return 3;
  return 0; // still a candidate; caller examines its border geometry
 }
 public class Bounds {
  public double X,Y,W,H;
  public Bounds(double x,double y,double w,double h){X=x;Y=y;W=w;H=h;}
 }
 // A blank loose rectangle cannot count itself or its touching border lines as drawing content.
 public static bool HasInteriorContent(Bounds frame,IEnumerable<Bounds> entities) {
  double eps=Math.Max(0.000001,Math.Min(frame.W,frame.H)*0.003);
  foreach(var e in entities){
   if(e.W<0||e.H<0)continue;
   double cx=e.X+e.W/2,cy=e.Y+e.H/2;
   if(cx<=frame.X+eps||cx>=frame.X+frame.W-eps||cy<=frame.Y+eps||cy>=frame.Y+frame.H-eps)continue;
   if(e.X>=frame.X-eps&&e.Y>=frame.Y-eps&&e.X+e.W<=frame.X+frame.W+eps&&e.Y+e.H<=frame.Y+frame.H+eps&&
      (e.W>eps||e.H>eps)&&!(e.W>=frame.W-2*eps&&e.H>=frame.H-2*eps))return true;
  }
  return false;
 } public static bool Shape(double w,double h) {
  if(w<=0||h<=0) return false;
  double r=Math.Max(w,h)/Math.Min(w,h);
  return r<=8;
 }
 public static bool RectLike(double w,double h,double area) { return Shape(w,h)&&Math.Abs(area)/(w*h)>=0.97&&Math.Abs(area)/(w*h)<=1.001; }
 public class Segment {public double X1,Y1,X2,Y2; public Segment(double x1,double y1,double x2,double y2){X1=x1;Y1=y1;X2=x2;Y2=y2;}}
 public static List<double[]> LineRectangles(IEnumerable<Segment> segs){
  var source=segs.ToList();
  var result=LineRectanglesOneAxis(source);
  var primary=OuterOrder(result,q=>q[0],q=>q[1],q=>q[2]-q[0],q=>q[3]-q[1],q=>0);
  foreach(var p in LineRectanglesOneAxis(source.Select(z=>new Segment(z.Y1,z.X1,z.Y2,z.X2)))){
   var q=new[]{p[1],p[0],p[3],p[2]};
   if(result.Any(t=>Math.Abs(t[0]-q[0])<=.01&&Math.Abs(t[1]-q[1])<=.01&&Math.Abs(t[2]-q[2])<=.01&&Math.Abs(t[3]-q[3])<=.01))continue;
   // Reversed scan must not combine multiple independent original rectangles
   // sharing aligned edges into a larger synthetic rectangle.
   var b=new Bounds(q[0],q[1],q[2]-q[0],q[3]-q[1]);
   if(primary.Count(t=>Contains(b,new Bounds(t[0],t[1],t[2]-t[0],t[3]-t[1]))&&
     (t[2]-t[0])*(t[3]-t[1])<b.W*b.H*.8)>=2)continue;
   result.Add(q);
  }
  return result;
 }
 public static bool Contains(Bounds a,Bounds b){
  double e=Math.Max(a.W,a.H)*.001;
  return b.X>=a.X-e&&b.Y>=a.Y-e&&b.X+b.W<=a.X+a.W+e&&b.Y+b.H<=a.Y+a.H+e;
 }
 static bool SameDimensions(Bounds a,Bounds b){
  return Math.Abs(a.W-b.W)<=Math.Max(a.W,b.W)*.01&&Math.Abs(a.H-b.H)<=Math.Max(a.H,b.H)*.01;
 }
 public static List<T> MixedOuterOrder<T>(IEnumerable<T> source,Func<T,double> x,Func<T,double> y,Func<T,double> w,Func<T,double> h,Func<T,int> rank){
  var all=source.ToList();
  Bounds B(T f)=>new Bounds(x(f),y(f),w(f),h(f));
  var trusted=OuterOrder(all.Where(f=>rank(f)>=3),x,y,w,h,rank);
  // Explicit frame blocks outrank loose table/overview rectangles.
  var remaining=all.Where(f=>rank(f)<3&&!trusted.Any(t=>Contains(B(t),B(f))||Contains(B(f),B(t)))).ToList();
  var lines=OuterOrder(remaining.Where(f=>rank(f)==2),x,y,w,h,rank);
  var repeated=lines.Where(f=>lines.Count(g=>SameDimensions(B(f),B(g)))>=3).ToList();
  // Treat a weak enclosure of multiple independent repeated frames as a grouping border.
  remaining.RemoveAll(f=>rank(f)<2&&repeated.Count(g=>Contains(B(f),B(g))&&B(g).W*B(g).H<B(f).W*B(f).H*.4)>=2);
  return OuterOrder(trusted.Concat(remaining),x,y,w,h,rank);
 } static List<double[]> LineRectanglesOneAxis(IEnumerable<Segment> segs){
  const double tol=0.01;
  long Q(double x)=>checked((long)Math.Round(x/tol));
  var horizontal=new Dictionary<(long,long),List<long>>();
  var vertical=new Dictionary<long,List<(long lo,long hi)>>();
  foreach(var s in segs){
   if(Math.Abs(s.Y1-s.Y2)<=tol&&Math.Abs(s.X1-s.X2)>tol){
    var k=(Q(Math.Min(s.X1,s.X2)),Q(Math.Max(s.X1,s.X2)));
    if(!horizontal.TryGetValue(k,out var ys)){ys=new List<long>();horizontal.Add(k,ys);}
    long y=Q((s.Y1+s.Y2)/2);if(!ys.Contains(y))ys.Add(y);
   }else if(Math.Abs(s.X1-s.X2)<=tol&&Math.Abs(s.Y1-s.Y2)>tol){
    long x=Q((s.X1+s.X2)/2);
    if(!vertical.TryGetValue(x,out var list)){list=new List<(long,long)>();vertical[x]=list;}
    list.Add((Q(Math.Min(s.Y1,s.Y2)),Q(Math.Max(s.Y1,s.Y2))));
   }
  }
  // A side may be formed by multiple overlapping or abutting segments.
  // Preserve the original horizontal spans so neighbouring frames are not joined into one.
  foreach(var x in vertical.Keys.ToList()){
   var merged=new List<(long lo,long hi)>();
   foreach(var v in vertical[x].OrderBy(v=>v.lo).ThenBy(v=>v.hi)){
    if(merged.Count==0||v.lo>merged[merged.Count-1].hi+1)merged.Add(v);
    else {var last=merged[merged.Count-1];merged[merged.Count-1]=(last.lo,Math.Max(last.hi,v.hi));}
   }
   vertical[x]=merged;
  }
  bool Covers(long x,long lo,long hi){
   for(long dx=-1;dx<=1;dx++)
    if(vertical.TryGetValue(x+dx,out var vs)&&vs.Any(v=>v.lo<=lo+1&&v.hi>=hi-1))return true;
   return false;
  }
  var result=new List<double[]>();
  foreach(var kv in horizontal){
   var ys=kv.Value;ys.Sort();
   for(int a=0;a<ys.Count;a++)for(int b=a+1;b<ys.Count;b++){
    long x1=kv.Key.Item1,x2=kv.Key.Item2,y1=ys[a],y2=ys[b];
    if(!Shape((x2-x1)*tol,(y2-y1)*tol))continue;
    if(Covers(x1,y1,y2)&&Covers(x2,y1,y2))result.Add(new[]{x1*tol,y1*tol,x2*tol,y2*tol});
   }
  }
  return result;
 } public static List<T> OuterOrder<T>(IEnumerable<T> source,Func<T,double> x,Func<T,double> y,Func<T,double> w,Func<T,double> h,Func<T,int> rank) {
  var ordered=source.OrderByDescending(f=>w(f)*h(f)).ThenByDescending(rank).ToList();
  var kept=new List<T>();
  foreach(var f in ordered) {
   bool inner=false;
   foreach(var k in kept) {
    double eps=Math.Max(w(k),h(k))*0.001;
    if(x(f)>=x(k)-eps&&y(f)>=y(k)-eps&&x(f)+w(f)<=x(k)+w(k)+eps&&y(f)+h(f)<=y(k)+h(k)+eps){inner=true;break;}
   }
   if(!inner) kept.Add(f);
  }
  var result=new List<T>();
  // Group by row using vertical centre overlap, then left-to-right.
  var remaining=kept.OrderByDescending(f=>y(f)+h(f)/2).ToList();
  while(remaining.Count>0){
   var first=remaining[0]; double cy=y(first)+h(first)/2;
   var row=remaining.Where(f=>Math.Abs(y(f)+h(f)/2-cy)<=Math.Min(h(first),h(f))*0.35).OrderBy(x).ThenByDescending(y).ToList();
   result.AddRange(row); foreach(var f in row) remaining.Remove(f);
  }
  return result;
 }
}
}







