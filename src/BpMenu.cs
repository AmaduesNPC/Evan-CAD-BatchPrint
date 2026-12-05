using System;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
namespace Evan {
 public class BpMenu {
  const string Group="EVANPRINT",Title="Evan-批量打印";
  const string MenuText=@"***MENUGROUP=EVANPRINT
***POP1
**EVANPOP
[Evan-批量打印]
[单张打印到文件]^C^C_EVANSINGLE 
[--]
[批打到文件（通用型）]^C^C_EVANPLOT 
[批打到文件（图框型）]^C^C_EVANFRAMETYPE 
[--]
[批打到纸张]^C^C_EVANPAPER 
[--]
[打印设置]^C^C_EVANSETTINGS 
[->其余设置]
[按默认设置快速批打]^C^C_EVANFAST 
[全图批打到文件]^C^C_EVANFULL 
[<-高级列表打印]^C^C_EVANADV 
[--]
[->辅助功能]
[手动窗口批打到文件]^C^C_EVANWINDOW 
[手动窗口批打到纸张]^C^C_EVANPAPERWINDOW 
[单张打印预览]^C^C_EVANPREVIEW 
[DWG 按图框拆分]^C^C_EVANSPLIT 
[<-图框学习]^C^C_EVANTEACH 
[--]
[帮助...]^C^C_EVANHELP 
[关于...]^C^C_EVANABOUT 
";
  public static void Install(){
   try{
    dynamic app=Application.AcadApplication;
    foreach(dynamic g in app.MenuGroups){
     if(string.Equals((string)g.Name,Group,StringComparison.OrdinalIgnoreCase)){
      foreach(dynamic p in g.Menus)if((string)p.Name==Title){if(!(bool)p.OnMenuBar)p.InsertInMenuBar(app.MenuBar.Count);if(!((string)g.MenuFileName).EndsWith("Evan-menu-v2.cuix",StringComparison.OrdinalIgnoreCase)){Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nEvan: 旧菜单缓存仍在使用。保存图纸后输入 CUIUNLOAD 卸载 EVANPRINT，再输入 EVANMENU 更新菜单。\n");}return;}
     }
    }
    var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Evan");Directory.CreateDirectory(dir);
    var path=Path.Combine(dir,"Evan-menu-v2.mnu");
    Compat.RegisterEncodings();File.WriteAllText(path,MenuText,Encoding.GetEncoding(936));
    string cui=Path.ChangeExtension(path,".cuix");
    dynamic grp=app.MenuGroups.Load(File.Exists(cui)?cui:path);
    foreach(dynamic p in grp.Menus)if((string)p.Name==Title){if(!(bool)p.OnMenuBar)p.InsertInMenuBar(app.MenuBar.Count);break;}
   }catch(System.Exception e){try{Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nEvan 菜单初始化失败："+e.Message+"\n可在命令行输入 EVANPLOT 或 EVANPAPER。\n");}catch{}}
  }
  [CommandMethod("EVANMENU")]public void Menu(){try{Application.SetSystemVariable("MENUBAR",1);}catch{}Install();}
  [CommandMethod("EVANHELP")]public void Help(){Application.ShowAlertDialog("Evan 2.1.4 批量打印\nEVANPLOT 批量 PDF / EVANPAPER 实体打印\nEVANWINDOW / EVANPAPERWINDOW 手动窗口\nEVANSETTINGS 打印设置 / EVANLIBRARY 图框学习库");}
  [CommandMethod("EVANABOUT")]public void About(){Application.ShowAlertDialog("Evan 2.1.4 — CAD 批量打印\n开源社区测试版\n基于 BPPlot，原作者 hwdemtv (MIT)\nhttps://github.com/hwdemtv/batchplot-plugin\n许可文本随安装包分发。");}
 }
}










