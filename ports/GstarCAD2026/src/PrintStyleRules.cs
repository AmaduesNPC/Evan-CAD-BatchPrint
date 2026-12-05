using System;
using System.Collections.Generic;
using System.Linq;
namespace Evan {
 internal static class PrintStyleRules {
  public const string None="无（按对象颜色）";
  public static bool IsNone(string name)=>string.Equals(name,None,StringComparison.Ordinal);
  public static bool IsMono(string name)=>string.Equals(name,"monochrome.ctb",StringComparison.OrdinalIgnoreCase)||string.Equals(name,"monochrome.stb",StringComparison.OrdinalIgnoreCase);
  public static string Find(IEnumerable<string> names,string name)=>names.FirstOrDefault(n=>string.Equals(n,name,StringComparison.OrdinalIgnoreCase));
  public static string Initial(IEnumerable<string> names,string saved,bool mono){
   var a=names.ToList();
   // Keep unavailable saved styles visible as an invalid preference until explicitly changed.
   if(!string.IsNullOrWhiteSpace(saved))return Find(a,saved)??saved;
   if(mono)return a.FirstOrDefault(IsMono)??(a.Any(n=>n.EndsWith(".stb",StringComparison.OrdinalIgnoreCase))?"monochrome.stb":"monochrome.ctb");
   return None;
  }
  public static string Resolve(IEnumerable<string> names,string requested,bool mono,bool colorDependent){
   if(IsNone(requested))return null;
   string ext=colorDependent?".ctb":".stb";
   if(string.IsNullOrWhiteSpace(requested)){
    if(!mono)return null;
    requested="monochrome"+ext;
   }
   if(!requested.EndsWith(ext,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("打印样式类型与当前图纸不符："+requested+"；需要 "+ext);
   string actual=Find(names,requested);
   if(actual==null)throw new InvalidOperationException("找不到打印样式："+requested+"。请重新选择可用样式或检查CAD打印样式搜索路径。");
   return actual;
  }
 }
}



