#if NET6_0
using System.Net.Http.Json;
using System.Globalization;

sealed class TcpListener(IPAddress address,int port):System.Net.Sockets.TcpListener(address,port),IDisposable{
 public void Dispose()=>Stop();
}

static class LegacyIO {
 public static Task<string> ReadToEndAsync(this StreamReader reader,CancellationToken token)=>reader.ReadToEndAsync().WaitAsync(token);
 public static void ReadExactly(this Stream stream,byte[] data){
  for(int offset=0;offset<data.Length;){
   int n=stream.Read(data,offset,data.Length-offset);
   if(n==0)throw new EndOfStreamException();
   offset+=n;
  }
 }
 public static async Task<HttpResponseMessage> PatchAsJsonAsync<T>(this HttpClient http,string path,T value,CancellationToken token=default){
  using var content=JsonContent.Create(value);
  return await http.PatchAsync(path,content,token);
 }
}

record RuleNetwork(IPAddress BaseAddress,int PrefixLength){
 public static bool TryParse(string value,out RuleNetwork network){
  network=null;
  var parts=value.Split('/');
  if(parts.Length!=2||!IPAddress.TryParse(parts[0],out var ip)||
     !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var prefix))return false;
  var bytes=ip.GetAddressBytes();
  if(prefix>bytes.Length*8)return false;
  for(int i=prefix;i<bytes.Length*8;i++)
   if((bytes[i/8]&(128>>(i%8)))!=0)return false;
  network=new(ip,prefix);
  return true;
 }
 public static RuleNetwork Parse(string value)=>TryParse(value,out var network)?network:throw new FormatException();
 public bool Contains(IPAddress ip){
  if(ip.IsIPv4MappedToIPv6&&BaseAddress.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork)ip=ip.MapToIPv4();
  if(ip.AddressFamily!=BaseAddress.AddressFamily)return false;
  var a=ip.GetAddressBytes();var b=BaseAddress.GetAddressBytes();
  for(int i=0;i<PrefixLength;i++)
   if(((a[i/8]^b[i/8])&(128>>(i%8)))!=0)return false;
  return true;
 }
 public override string ToString()=>$"{BaseAddress}/{PrefixLength}";
}
#endif
