using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
namespace Evan {
 // Sheet evidence is derived from actual candidate boundaries, never from aspect alone.
 public static class SheetStructure {
  public sealed class Features {
   public bool DoubleBorder,TitleCorner,StandardRatio;
   public string Signature;
  }
  static double Area(FrameRules.Bounds b)=>b.W*b.H;
  public static bool Same(FrameRules.Bounds a,FrameRules.Bounds b){
   double t=Math.Min(Math.Min(a.W,a.H),Math.Min(b.W,b.H))*.002;
   return Math.Abs(a.X-b.X)<=t&&Math.Abs(a.Y-b.Y)<=t&&Math.Abs(a.W-b.W)<=t*2&&Math.Abs(a.H-b.H)<=t*2;
  }
  public static bool Inside(FrameRules.Bounds outer,FrameRules.Bounds inner)=>FrameRules.Contains(outer,inner)&&!Same(outer,inner)&&Area(inner)<Area(outer)*.96;
  // A sheet border usually has three small margins and optionally a larger binding margin.
  // Require all four margins, not rectangles sharing a side, and a nearly full-size inner border.
  public static bool Inset(FrameRules.Bounds a,FrameRules.Bounds b,out double[] m){
   m=null;if(!Inside(a,b))return false;
   double d=Math.Min(a.W,a.H);
   var t=new[]{(b.X-a.X)/d,(b.Y-a.Y)/d,(a.X+a.W-b.X-b.W)/d,(a.Y+a.H-b.Y-b.H)/d};
   if(t.Any(x=>x<.002||x>.13)||t.Count(x=>x<=.065)<3||Area(b)<Area(a)*.68)return false;
   if(Math.Abs(t[1]-t[3])>.045&&Math.Abs(t[0]-t[2])>.045)return false;
   m=t;return true;
  }
  static bool Corner(FrameRules.Bounds b,IEnumerable<FrameRules.Bounds> entities){
   // Detect a compact bottom corner grid (horizontal rows and vertical columns).
   // Do not count a long frame boundary, equipment outline, or a lone rectangle as a title grid.
   double d=Math.Min(b.W,b.H),eps=d*.001;
   foreach(bool right in new[]{true,false}){
    var hs=new HashSet<int>();var vs=new HashSet<int>();
    foreach(var q in entities){
     if(!FrameRules.Contains(b,q))continue;
     double x=(q.X-b.X)/b.W,y=(q.Y-b.Y)/b.H;
     if(y<.001||y>.22||q.Y+q.H>b.Y+b.H*.25)continue;
     if(right?x<.48:q.X+q.W>b.X+b.W*.52)continue;
     if(q.H<=eps&&q.W>=b.W*.045&&q.W<=b.W*.52)hs.Add((int)Math.Round(y*1000));
     if(q.W<=eps&&q.H>=b.H*.015&&q.H<=b.H*.22)vs.Add((int)Math.Round(x*1000));
    }
    if(hs.Count>=3&&vs.Count>=2)return true;
   }
   return false;
  }
  public static Features Analyze(FrameRules.Bounds b,IEnumerable<FrameRules.Bounds> borders,IEnumerable<FrameRules.Bounds> entities){
   var f=new Features();if(b.W<=0||b.H<=0)return f;
   double aspect=b.W/b.H,ratio=Math.Max(aspect,1/aspect);
   f.StandardRatio=ratio>=1.18&&ratio<=1.85;
   double[] best=null;double area=0;
   foreach(var q in borders)if(Area(q)>area&&Inset(b,q,out var m)){best=m;area=Area(q);}
   f.DoubleBorder=best!=null;
   if(!f.DoubleBorder)return f;
   f.TitleCorner=Corner(b,entities);
   // Structural matching is deliberately restricted to a double border plus a title grid.
   // Compact numeric descriptor: orientation/aspect, normalized four margins. No drawing content.
   if(f.TitleCorner){
    var a=new[]{(int)Math.Round(aspect*1000)}.Concat(best.Select(x=>(int)Math.Round(x*1000)));
    f.Signature="sheet2:"+string.Join(",",a.Select(x=>x.ToString(CultureInfo.InvariantCulture)));
   }
   return f;
  }
  public static bool Valid(string s){
   if(s==null||!s.StartsWith("sheet2:",StringComparison.Ordinal))return false;
   var a=s.Substring(7).Split(',');if(a.Length!=5)return false;
   var n=new int[5];for(int i=0;i<5;i++)if(!int.TryParse(a[i],NumberStyles.None,CultureInfo.InvariantCulture,out n[i]))return false;
   return n[0]>=125&&n[0]<=8000&&n.Skip(1).All(x=>x>=2&&x<=130)&&n.Skip(1).Count(x=>x<=65)>=3;
  }
  public static bool Match(string a,string b){
   if(!Valid(a)||!Valid(b))return false;
   var x=a.Substring(7).Split(',').Select(int.Parse).ToArray();var y=b.Substring(7).Split(',').Select(int.Parse).ToArray();
   if(Math.Abs(x[0]-y[0])>Math.Max(x[0],y[0])*.018)return false;
   for(int i=1;i<5;i++)if(Math.Abs(x[i]-y[i])>4)return false;
   return true;
  }
 }
}


