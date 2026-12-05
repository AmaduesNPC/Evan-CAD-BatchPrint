using System;
using System.IO;
using System.Text;
namespace Evan {
 internal static class Compat {
  public static int Clamp(int x,int min,int max){return Math.Max(min,Math.Min(max,x));}
  public static void ReplaceFile(string src,string dest){if(File.Exists(dest))File.Replace(src,dest,null);else File.Move(src,dest);}
  public static void RegisterEncodings(){
#if !NETFRAMEWORK
   Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
  }
 }
}


