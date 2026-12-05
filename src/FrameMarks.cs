using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.EditorInput;
namespace Evan {
 // One display sequence supplied by the review dialog. Graphics only, never database entities.
 internal sealed class FrameMarks:IDisposable {
  readonly List<Entity> marks=new List<Entity>();
  readonly List<Entity> focusMarks=new List<Entity>();
  readonly IntegerCollection views=new IntegerCollection();
  readonly Editor editor;
  readonly Database database;
  TransientManager manager;
  bool reported;
  // Continuous vector digit paths; deliberately independent of DWG fonts and text styles.
  static readonly double[][] Glyph={
   new[]{0d,0,0,1,.62,1,.62,0,0,0},
   new[]{.08,.80,.31,1,.31,0},
   new[]{0d,1,.62,1,.62,.52,0,.52,0,0,.62,0},
   new[]{0d,1,.62,1,.62,0,0,0,.62,0,.62,.52,0,.52},
   new[]{0d,1,0,.52,.62,.52,.62,1,.62,0},
   new[]{.62,1,0,1,0,.52,.62,.52,.62,0,0,0},
   new[]{.62,1,0,1,0,0,.62,0,.62,.52,0,.52},
   new[]{0d,1,.62,1,.22,0},
   new[]{0d,.52,0,1,.62,1,.62,0,0,0,0,.52,.62,.52},
   new[]{.62,.52,0,.52,0,1,.62,1,.62,0,0,0}
  };
  public FrameMarks(List<FrameInfo> frames=null){
   var doc=Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
   editor=doc?.Editor;database=doc?.Database;
   try{manager=TransientManager.CurrentTransientManager;if(frames!=null)Refresh(frames,null);}
   catch(System.Exception ex){Report(ex);}
  }
  void Report(System.Exception ex){if(reported)return;reported=true;try{editor?.WriteMessage("\nEvan 临时编号显示异常："+ex.Message+"\n");}catch{}}
  void Add(Entity e,List<Entity> target){
   try{
    if(manager!=null&&manager.AddTransient(e,TransientDrawingMode.DirectTopmost,128,views))target.Add(e);
    else {e.Dispose();Report(new System.Exception("CAD 未接受临时图形"));}
   }catch(System.Exception ex){e.Dispose();Report(ex);}
  }
  void Clear(List<Entity> items){foreach(var e in items){try{manager?.EraseTransient(e,views);}catch{}try{e.Dispose();}catch{}}items.Clear();}
  void Update(){try{editor?.UpdateScreen();}catch(System.Exception ex){Report(ex);}}
  Autodesk.AutoCAD.DatabaseServices.Polyline Path(double[] xy,double width,short color,bool closed){
   var p=new Autodesk.AutoCAD.DatabaseServices.Polyline(xy.Length/2);
   try{
    if(database!=null)p.SetDatabaseDefaults(database);
    for(int j=0;j<xy.Length/2;j++)p.AddVertexAt(j,new Point2d(xy[j*2],xy[j*2+1]),0,width,width);
    p.Closed=closed;p.ColorIndex=color;p.LineWeight=LineWeight.LineWeight050;return p;
   }catch{p.Dispose();throw;}
  }
  static bool Valid(FrameInfo f)=>f!=null&&f.MaxX>f.MinX&&f.MaxY>f.MinY;
  void Border(FrameInfo f,short color,double factor,List<Entity> target){
   if(!Valid(f))return;
   double w=Math.Min(f.MaxX-f.MinX,f.MaxY-f.MinY)*factor;
   Add(Path(new[]{f.MinX,f.MinY,f.MaxX,f.MinY,f.MaxX,f.MaxY,f.MinX,f.MaxY},w,color,true),target);
  }
  void Number(FrameInfo f,int id,short color){
   if(!Valid(f))return;
   string n=id.ToString(System.Globalization.CultureInfo.InvariantCulture);
   double w=f.MaxX-f.MinX,h=f.MaxY-f.MinY;
   double units=.62*n.Length+.20*(n.Length-1);
   double scale=Math.Min(h*.62,w*.75/units),stroke=scale*.075;
   double x=f.MinX+(w-units*scale)/2,y=f.MinY+(h-scale)/2;
   for(int i=0;i<n.Length;i++){
    var g=Glyph[n[i]-'0'];var xy=new double[g.Length];
    for(int k=0;k<g.Length;k+=2){xy[k]=x+(i*.82+g[k])*scale;xy[k+1]=y+g[k+1]*scale;}
    Add(Path(xy,stroke,color,false),marks);
   }
  }
  public void Refresh(IList<FrameInfo> visible,ISet<FrameInfo> selected){
   Clear(focusMarks);Clear(marks);
   try{
    if(manager==null)return;
    for(int i=0;i<visible.Count;i++){
     var f=visible[i];if(!Valid(f))continue;
     short color=(short)((selected!=null?selected.Contains(f):true)?1:30);
     Border(f,color,.018,marks);Number(f,i+1,color);
    }
   }catch(System.Exception ex){Report(ex);}
   Update();
  }
  public void Focus(FrameInfo f){
   Clear(focusMarks);
   try{if(manager!=null&&Valid(f))Border(f,2,.035,focusMarks);}catch(System.Exception ex){Report(ex);}
   Update();
  }
  public void Dispose(){Clear(focusMarks);Clear(marks);Update();}
 }
}

