using System;
namespace Evan {
 public static class PlotGeometry {
  public static int Rotation(double w,double h,double paperW,double paperH,string direction){
   bool landscape=direction=="横向"||(direction!="纵向"&&w>=h);
   return (paperW>=paperH)==landscape?0:90;
  }
  public static bool AlignedTop(double x,double y,double z,double twist){
   double norm=Math.Sqrt(x*x+y*y+z*z);
   return norm>0&&z>0&&Math.Abs(x/norm)<1e-8&&Math.Abs(y/norm)<1e-8&&Math.Abs(Math.Sin(twist/2))<1e-8;
  }
  public static double[] Bounds(double[] x,double[] y){
   if(x==null||y==null||x.Length!=4||y.Length!=4)throw new ArgumentException("四个角点必需");
   double a=double.PositiveInfinity,b=a,c=double.NegativeInfinity,d=c;
   for(int i=0;i<4;i++){
    if(double.IsNaN(x[i])||double.IsInfinity(x[i])||double.IsNaN(y[i])||double.IsInfinity(y[i]))throw new ArgumentException("窗口坐标无效");
    a=Math.Min(a,x[i]);b=Math.Min(b,y[i]);c=Math.Max(c,x[i]);d=Math.Max(d,y[i]);
   }
   if(c<=a||d<=b)throw new ArgumentException("窗口尺寸无效");
   return new[]{a,b,c,d};
  }
 }
}


