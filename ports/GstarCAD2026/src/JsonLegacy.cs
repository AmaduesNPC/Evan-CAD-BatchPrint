#if NETFRAMEWORK
using System;
using System.IO;
using System.Text;
using System.Runtime.Serialization.Json;
namespace Evan {
 internal sealed class JsonSerializerOptions{public bool WriteIndented{get;set;}}
 internal static class JsonSerializer{
  static DataContractJsonSerializer Make<T>(){return new DataContractJsonSerializer(typeof(T),new DataContractJsonSerializerSettings{UseSimpleDictionaryFormat=true});}
  public static string Serialize<T>(T value,JsonSerializerOptions options=null){using(var m=new MemoryStream()){Make<T>().WriteObject(m,value);return Encoding.UTF8.GetString(m.ToArray());}}
  public static T Deserialize<T>(string text){using(var m=new MemoryStream(Encoding.UTF8.GetBytes(text)))return (T)Make<T>().ReadObject(m);}
 }
}
#endif


