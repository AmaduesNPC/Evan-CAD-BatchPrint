using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
#if !NETFRAMEWORK
using System.Text.Json;
#endif
using System.Drawing.Printing;
using Microsoft.Win32;
namespace Evan {
 public static class PaperCatalog {
  static string CachePath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Evan","paper-catalog-v12.json");
  static readonly object Gate=new object();
  static bool Physical(string n){string u=n.ToUpperInvariant();return !u.Contains("PDF")&&!u.Contains("ONENOTE")&&!u.Contains("XPS")&&!u.Contains("FAX")&&!u.Contains("WPS");}
  public static List<string> LocalDevices(){
   var a=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   try{using var k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Printers");if(k!=null)foreach(string n in k.GetSubKeyNames())if(Physical(n))a.Add(n);}catch{}
   try{using var k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Devices");if(k!=null)foreach(string n in k.GetValueNames())if(Physical(n))a.Add(n);}catch{}
   return a.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
  }
  static Dictionary<string,List<PaperChoice>> Load(){try{return JsonSerializer.Deserialize<Dictionary<string,List<PaperChoice>>>(File.ReadAllText(CachePath))??new();}catch{return new();}}
  public static List<PaperChoice> Cached(string dev){lock(Gate){var c=Load();return c.TryGetValue(dev,out var a)?a:new();}}
  public static List<PaperChoice> QueryWindows(string dev){
   var p=new PrinterSettings{PrinterName=dev};
   if(!p.IsValid)throw new Exception("打印驱动不可用");
   var list=new List<PaperChoice>();var ids=new HashSet<string>();
   foreach(PaperSize m in p.PaperSizes){
    double w=m.Width*.254,h=m.Height*.254;
    if(w<=0||h<=0||m.PaperName.IndexOf("custom",StringComparison.OrdinalIgnoreCase)>=0||m.PaperName.Contains("自定义"))continue;
    string label=m.PaperName.Trim();
    string id=label+"|"+m.Width+"x"+m.Height;
    if(ids.Add(id))list.Add(new PaperChoice{Id=id,Label=label,W=w,H=h});
   }
   if(list.Count==0)throw new Exception("驱动未返回纸张");
   lock(Gate){try{var a=Load();a[dev]=list;Directory.CreateDirectory(Path.GetDirectoryName(CachePath));File.WriteAllText(CachePath+".tmp",JsonSerializer.Serialize(a));Compat.ReplaceFile(CachePath+".tmp",CachePath);}catch{}}
   return list;
  }
  public static bool SameSize(double w,double h,double x,double y){return Math.Abs(Math.Min(w,h)-Math.Min(x,y))<=1.5&&Math.Abs(Math.Max(w,h)-Math.Max(x,y))<=1.5;}
  public static string Key(string n){return new string((n??"").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());}
  public static string Standard(string n){var m=System.Text.RegularExpressions.Regex.Match(n??"", @"^\s*(A[0-6])(?:\s|\(|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase);return m.Success?m.Groups[1].Value.ToUpperInvariant():"";}
 }
}




