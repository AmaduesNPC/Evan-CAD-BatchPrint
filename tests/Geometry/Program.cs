using Evan;
using System.Text.Json;
using System.Diagnostics;
void Assert(bool ok,string text){if(!ok)throw new Exception(text);}
FrameEvidence E(double x,double y,double w,double h,string kind,bool baseline,bool border,bool name=false)=>new(){Box=new FrameRules.Bounds(x,y,w,h),Kind=kind,Label=kind,LegacyRecommended=baseline,Border=border,ExplicitName=name};
// independent unknown test: both horizontal and vertical edges split, no full side
var segs2=new[]{new FrameRules.Segment(0,0,45,0),new FrameRules.Segment(45,0,100,0),new FrameRules.Segment(0,150,40,150),new FrameRules.Segment(40,150,100,150),new FrameRules.Segment(0,0,0,60),new FrameRules.Segment(0,60,0,150),new FrameRules.Segment(100,0,100,75),new FrameRules.Segment(100,75,100,150)};
var stitched=FrameEngine.StitchedCandidates(segs2,out bool cap);
Assert(!cap&&stitched.Any(x=>Math.Abs(x[2]-100)<.01&&Math.Abs(x[3]-150)<.01),"all sides stitched");
Assert(FrameEngine.StitchedCandidates(segs2.Take(7),out cap).Count==0,"open side rejected");
var unknown=E(200,0,100,150,"拼接拓扑",false,true);
var baseline=E(0,0,100,150,"图块",true,false,true);
var inner=E(10,10,20,20,"多段线",false,true);
var output=FrameEngine.Resolve(new[]{baseline,unknown,inner},e=>e,e=>e==baseline?3:0,new[]{new FrameRules.Bounds(220,30,5,5)},true);
Assert(output.Count==3&&baseline.Recommended&&!unknown.Recommended&&inner.Score<45,"review and containment");
var primitives=new[]{new FrameEngine.Primitive("Line",0,0,100,0),new FrameEngine.Primitive("Line",0,150,100,0),new FrameEngine.Primitive("Line",0,0,0,150),new FrameEngine.Primitive("Line",100,0,0,150),new FrameEngine.Primitive("Line",25,120,75,0)};
var sig=FrameEngine.Fingerprint(primitives);
var scaled=FrameEngine.Fingerprint(primitives.Reverse().Select(p=>new FrameEngine.Primitive(p.Kind,500+p.X*7,-300+p.Y*7,p.W*7,p.H*7)));
Assert(FrameLibrary.Valid(sig)&&sig==scaled,"signature translation, scale and order");
Assert(sig!=FrameEngine.Fingerprint(primitives.Take(4)),"changed structure");
var path=Path.Combine(Path.GetTempPath(),"evan-test-"+Guid.NewGuid().ToString("N")+".json");
try{
 var lib=new FrameLibrary();Assert(lib.Add(sig,"未知图框")&&!lib.Add(sig,"重复"),"learn/dedupe");lib.Save(path);
 var read=FrameLibrary.Read(path);Assert(read.Match(scaled)&&read.Patterns.Count==1,"persist");
 var merged=new FrameLibrary();Assert(merged.Merge(read)==1&&merged.Merge(read)==0,"import merge");
 var learned=E(400,0,100,150,"图块",false,true);learned.Fingerprint=scaled;learned.Learned=merged.Match(scaled);
 FrameEngine.Evaluate(new(){learned});Assert(learned.Recommended,"learned geometry recommends");
 learned.Border=false;FrameEngine.Evaluate(new(){learned});Assert(!learned.Recommended,"learned requires border");
 File.WriteAllText(path,"{bad json");bool rejected=false;try{FrameLibrary.Read(path);}catch{rejected=true;}Assert(rejected,"bad file rejected");
}finally{if(File.Exists(path))File.Delete(path);}
var perimeter=new List<FrameEngine.Primitive>(primitives){
 new("Line",20,140,50,0),new("Line",80,0,0,12)
};
var b0=new FrameRules.Bounds(0,0,100,150);var b1=new FrameRules.Bounds(500,-300,700,1050);
var pf=FrameEngine.PerimeterFingerprint(b0,perimeter);
var pfs=FrameEngine.PerimeterFingerprint(b1,perimeter.Select(p=>new FrameEngine.Primitive(p.Kind,500+p.X*7,-300+p.Y*7,p.W*7,p.H*7)));
Assert(FrameLibrary.Valid(pf)&&pf==pfs,"perimeter scale match");
Assert(FrameEngine.PerimeterFingerprint(b0,primitives.Take(4))==null,"bare rectangle cannot be learned");
Console.WriteLine("PASS: perimeter structural fingerprint, scaling, bare rectangle rejection.");
Console.WriteLine("PASS: synthetic geometry; unseen four-stitched-side rectangle; open gap; pending vs auto; normalized fingerprint; persistent library import/dedupe/validation.");

