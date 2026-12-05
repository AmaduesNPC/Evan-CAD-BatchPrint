using Evan;
void A(bool ok,string message){if(!ok)throw new Exception(message);}
double x=123000,y=-34000,w=100000,h=56000,tx=45678.25,ty=9876.75;
var b=PlotGeometry.Bounds(new[]{x-tx,x+w-tx,x+w-tx,x-tx},new[]{y-ty,y-ty,y+h-ty,y+h-ty});
A(Math.Abs(b[0]-(x-tx))<1e-7&&Math.Abs(b[1]-(y-ty))<1e-7&&Math.Abs(b[2]-b[0]-w)<1e-7&&Math.Abs(b[3]-b[1]-h)<1e-7,"nonzero target and large frame");
A(PlotGeometry.AlignedTop(0,0,1,0)&&PlotGeometry.AlignedTop(0,0,100,2*Math.PI),"top view");
A(!PlotGeometry.AlignedTop(0,0,1,Math.PI/2)&&!PlotGeometry.AlignedTop(1,0,1,0)&&!PlotGeometry.AlignedTop(0,0,-1,0),"unsafe view rejection");
A(PlotGeometry.Rotation(w,h,420,297,"自动")==0&&PlotGeometry.Rotation(w,h,297,420,"自动")==90,"landscape");
A(PlotGeometry.Rotation(h,w,420,297,"自动")==90&&PlotGeometry.Rotation(h,w,297,420,"自动")==0,"portrait");
A(PlotGeometry.Rotation(w,h,420,297,"纵向")==90&&PlotGeometry.Rotation(h,w,297,420,"横向")==90,"forced direction");
try{PlotGeometry.Bounds(new[]{0d,0,0,0},new[]{0d,1,2,3});throw new Exception("degenerate accepted");}catch(ArgumentException){}
Console.WriteLine("PASS: target-offset bounding box arithmetic, orientation selection, unsafe view rejection and degenerate bounds.");

