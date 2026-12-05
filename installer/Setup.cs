using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Xml.Linq;
class Setup {
 static string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Autodesk","ApplicationPlugins");
 static string[] Series={"R24.0","R24.1","R24.2","R24.3","R25.0","R25.1","R26.0"};
 static string[] Commands={"EVANMENU","EVANPLOT","EVANPAPER","EVANWINDOW","EVANPAPERWINDOW","EVANSETTINGS","EVANADV","EVANFRAMETYPE","EVANFAST","EVANSINGLE","EVANFULL","EVANPREVIEW","EVANSPLIT","EVANTEACH","EVANABOUT","EVANHELP","EVANFRAMECHECK","EVANLIBRARY"};
 class Host {public string Series,Product,Dir,Target,Key;}
 static string Bundle(string s){return Path.Combine(Root,"EvanCADPrint-"+s+".bundle");}
 static List<Host> Detect(){
  var all=new List<Host>();
  using(var baseKey=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
  using(var root=baseKey.OpenSubKey(@"SOFTWARE\Autodesk\AutoCAD")){
   if(root==null)return all;
   foreach(var series in Series)using(var sk=root.OpenSubKey(series)){
    if(sk==null)continue;
    foreach(var name in sk.GetSubKeyNames())using(var p=sk.OpenSubKey(name)){
     if(p==null)continue;
     string dir=Convert.ToString(p.GetValue("AcadLocation",p.GetValue("Location","")));
     string product=Convert.ToString(p.GetValue("ProductName",name));
     if(string.IsNullOrEmpty(dir)||!File.Exists(Path.Combine(dir,"acad.exe"))||product.IndexOf("AutoCAD LT",StringComparison.OrdinalIgnoreCase)>=0)continue;
     int i=Array.IndexOf(Series,series);string target="ACAD"+(2021+i);
     if(i==4||i==5){
      string cfg=Path.Combine(dir,"acdbmgd.runtimeconfig.json");
      if(!File.Exists(cfg))target=null;
      else {string json=File.ReadAllText(cfg);if(Regex.IsMatch(json,"\"tfm\"\\s*:\\s*\"net10\\.0\""))target+="-net10";else if(!Regex.IsMatch(json,"\"tfm\"\\s*:\\s*\"net8\\.0\""))target=null;}
     }
     all.Add(new Host{Series=series,Product=product,Dir=dir,Target=target,Key=@"SOFTWARE\Autodesk\AutoCAD\"+series+"\\"+name});
    }
   }
  }
  return all;
 }
 static void Log(string msg,bool silent){if(silent)Console.WriteLine(msg);else MessageBox.Show(msg,"Evan 2.1.4 TEST",MessageBoxButtons.OK,MessageBoxIcon.Information);}
 static bool Busy(){return Process.GetProcessesByName("acad").Length>0||Process.GetProcessesByName("accoreconsole").Length>0;}
 static void RemoveRegistration(){using(var root=Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Autodesk\AutoCAD",true)){if(root==null)return;foreach(var s in Series)using(var sk=root.OpenSubKey(s,true)){if(sk==null)continue;foreach(var p in sk.GetSubKeyNames())using(var pk=sk.OpenSubKey(p+"\\Applications",true)){if(pk!=null)pk.DeleteSubKeyTree("EvanCADPrint",false);}}}}
 static void Install(Host h,ZipArchive zip){
  string dst=Bundle(h.Series),tmp=dst+".staging-"+Guid.NewGuid().ToString("N"),backup=dst+".backup-"+Guid.NewGuid().ToString("N");
  Directory.CreateDirectory(Path.Combine(tmp,"Contents"));
  try{
   foreach(var n in new[]{"Evan.dll","PdfSharp.dll","Evan.deps.json"}){
    var e=zip.Entries.FirstOrDefault(x=>x.FullName.Replace('\\','/')==h.Target+"/"+n);if(e==null){if(n=="Evan.deps.json")continue;throw new Exception("缺少 "+h.Target+"/"+n);}
    using(var a=e.Open())using(var b=File.Create(Path.Combine(tmp,"Contents",n)))a.CopyTo(b);
   }
   foreach(var n in new[]{"LICENSE-BPPlot.txt","LICENSE-PDFsharp.txt","README.txt"}){var e=zip.GetEntry(n);if(e!=null)using(var a=e.Open())using(var b=File.Create(Path.Combine(tmp,n)))a.CopyTo(b);}
   var manifest=new XDocument(new XDeclaration("1.0","utf-8",null),
    new XElement("ApplicationPackage",new XAttribute("SchemaVersion","1.0"),new XAttribute("AppVersion","2.1.4"),new XAttribute("Name","Evan 2.1.4 TEST"),new XAttribute("Author","Evan / BPPlot (hwdemtv)"),
     new XElement("CompanyDetails",new XAttribute("Name","Evan")),
     new XElement("RuntimeRequirements",new XAttribute("OS","Win64"),new XAttribute("Platform","AutoCAD"),new XAttribute("SeriesMin",h.Series),new XAttribute("SeriesMax",h.Series)),
     new XElement("Components",new XElement("ComponentEntry",new XAttribute("AppName","EvanCADPrint"),new XAttribute("LoadOnAutoCADStartup","True"),new XAttribute("ModuleName","./Contents/Evan.dll"),new XAttribute("AppType","NET")))));
   manifest.Save(Path.Combine(tmp,"PackageContents.xml"));
   if(Directory.Exists(dst))Directory.Move(dst,backup);
   try{Directory.Move(tmp,dst);}catch{if(Directory.Exists(backup)&&!Directory.Exists(dst))Directory.Move(backup,dst);throw;}
  }finally{if(Directory.Exists(tmp))Directory.Delete(tmp,true);}
 }
 static void Register(Host h){
  using(var root=Registry.CurrentUser.OpenSubKey(h.Key,true)){
   if(root==null)return; // package auto-loader handles fresh profiles
   using(var k=root.CreateSubKey("Applications\\EvanCADPrint")){
    k.SetValue("DESCRIPTION","Evan 2.1.4 TEST CAD batch printing");k.SetValue("LOADCTRLS",6,RegistryValueKind.DWord);k.SetValue("MANAGED",1,RegistryValueKind.DWord);k.SetValue("LOADER",Path.Combine(Bundle(h.Series),"Contents","Evan.dll"));
    using(var c=k.CreateSubKey("COMMANDS"))foreach(var n in Commands)c.SetValue(n,n);
   }
  }
 }
 [STAThread] static int Main(string[] args){
  bool dry=args.Contains("/inspect"),silent=args.Contains("/silent")||dry,uninstall=args.Contains("/uninstall");
  try{
   if(uninstall){if(Busy())throw new Exception("请先关闭 AutoCAD。");if(!silent&&MessageBox.Show("卸载 Evan 2.1.4 TEST？保留其他插件。","Evan",MessageBoxButtons.YesNo)!=DialogResult.Yes)return 0;RemoveRegistration();foreach(var s in Series){string b=Bundle(s);if(Directory.Exists(b))Directory.Delete(b,true);}Log("Evan 已卸载。CAD 持久菜单如有残留可用 CUIUNLOAD 卸载 EVANPRINT。",silent);return 0;}
   var hosts=Detect();var groups=hosts.GroupBy(h=>h.Series).ToList();var valid=groups.Where(g=>g.All(h=>h.Target!=null)&&g.Select(h=>h.Target).Distinct().Count()==1).ToList();
   string desc=string.Join("\r\n",hosts.Select(h=>h.Product+" → "+(h.Target??"运行时无法确定，跳过")));
   if(dry){Console.WriteLine(desc);Console.WriteLine("Installable series: "+valid.Count);return valid.Count>0?0:2;}
   if(Busy())throw new Exception("请先保存并完全关闭 AutoCAD 后再安装。");
   if(valid.Count==0)throw new Exception("未检测到可适配的 AutoCAD 2021—2027 完整版。\r\n"+desc);
   if(!silent&&MessageBox.Show("安装 Evan 2.1.4 TEST 到以下已检测的 CAD：\r\n"+desc+"\r\n原 BPPlot 和 MSteel 不改动。未实机验证版本仅用于测试。","Evan 2.1.4 TEST 安装",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return 0;
   Directory.CreateDirectory(Root);
   using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
    foreach(var g in valid){Install(g.First(),zip);foreach(var h in g)Register(h);}
   }
   Log("已安装 "+valid.Count+" 个版本系列。\r\n"+desc+"\r\n打开 CAD，使用 Evan-批量打印；如未出现输入 EVANMENU。",silent);return 0;
  }catch(Exception e){Log("操作失败："+e.Message,silent);return 1;}
 }
}









