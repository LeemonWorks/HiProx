using System.Net.Http.Headers;

sealed record SubscriptionRequest {
 public string Mode {get;init;}="auto";
 public string UserAgent {get;init;}="";
 public Dictionary<string,string> Headers {get;init;}=new();
 public bool CrossOrigin {get;init;}

 internal SubscriptionRequest Validate(){
  if(Mode is not ("auto" or "direct" or "proxy"))throw new InvalidDataException("下载方式无效");
  static bool ValidValue(string value,int limit)=>value!=null&&value.Length<=limit&&value.All(c=>c is >= ' ' and <= '~');
  if(!ValidValue(UserAgent,512))throw new InvalidDataException("自定义 UA 必须是最多 512 个可打印 ASCII 字符");
  if(Headers==null||Headers.Count>16)throw new InvalidDataException("自定义请求头最多 16 个");
  var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var (name,value) in Headers){
   if(name.Length is <1 or >64||!Regex.IsMatch(name,@"\A[!#$%&'*+\-.^_`|~0-9A-Za-z]+\z")||
      !ValidValue(value,2048)||!headers.TryAdd(name,value)||
      name.StartsWith("Proxy-",StringComparison.OrdinalIgnoreCase)||name.StartsWith("Sec-",StringComparison.OrdinalIgnoreCase)||
      name.StartsWith("Content-",StringComparison.OrdinalIgnoreCase)||
      name.ToLowerInvariant() is "host" or "connection" or "keep-alive" or "upgrade" or "transfer-encoding" or "te" or "trailer" or
       "expect" or "referer" or "origin" or "user-agent" or "range" or "accept-encoding" or "forwarded" or "via")
    throw new InvalidDataException("请求头无效、重复或由下载器管理");
  }
  using var request=new HttpRequestMessage();
  if(headers.Any(x=>!request.Headers.TryAddWithoutValidation(x.Key,x.Value)))
   throw new InvalidDataException("不支持此自定义请求头");
  return this with{UserAgent=UserAgent.Trim(),Headers=headers};
 }
}

static class SubscriptionDownload {
 const int MaxBytes=8_000_000;
 static readonly UTF8Encoding Utf8=new(false,true);
 static readonly string[] Agents={"clash-verge/2.5.10","mihomo","sing-box","v2rayN"};

  internal static async Task<Source> Fetch(Source source,int localPort,string fileName="",Func<int,HttpMessageHandler> handlerFactory=null,
   CancellationToken cancellation=default){
  var origin=Address(source.Url);
  var options=(source.Request??new()).Validate();
  if(options.Mode=="proxy"&&(localPort is <1 or >65535))throw new InvalidDataException("本地代理尚未可用");
  var routes=options.Mode=="proxy"?new[]{localPort}:options.Mode=="auto"&&localPort is >0 and <=65535?new[]{0,localPort}:new[]{0};
  var agents=options.UserAgent!=""?new[]{options.UserAgent}:Agents.OrderByDescending(x=>x==source.DetectedAgent).ToArray();
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
   deadline.CancelAfter(TimeSpan.FromSeconds(42));
  string failure="订阅下载失败";
  foreach(int port in routes){
   using var client=new HttpClient(handlerFactory?.Invoke(port)??new HttpClientHandler{
     AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All,MaxResponseHeadersLength=32,
    UseProxy=port!=0,Proxy=port==0?null:new WebProxy("http://127.0.0.1:"+port)
   }){Timeout=Timeout.InfiniteTimeSpan};
   foreach(string agent in agents){
    for(int attempt=0;attempt<2;attempt++){
      using var timeout=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
      timeout.CancelAfter(TimeSpan.FromSeconds(10));
      cancellation.ThrowIfCancellationRequested();
      if(deadline.IsCancellationRequested)throw new InvalidDataException("订阅下载超时");
     try{
       var (response,final)=await Send(client,origin,options,agent,timeout.Token).ConfigureAwait(false);
       using var reply=response;
      int status=(int)reply.StatusCode;
      if(status!=200){
       failure="订阅返回 HTTP "+status;
       if((status is 408 or 500 or 502 or 503 or 504)&&attempt==0)continue;
       if(status is 400 or 403 or 404 or 406 or 415 or 422)break;
       // A rate limit or request requiring credentials should not be retried via a different exit.
       if(status is 401 or 407 or 429)throw new InvalidDataException(failure);
       goto NextRoute;
      }
      var body=await ReadBody(reply,timeout.Token).ConfigureAwait(false);
       var issues=new List<string>();
       var rows=ImportCodec.Parse(body,issues,out var title,out bool complete);
       cancellation.ThrowIfCancellationRequested();
       if(deadline.IsCancellationRequested)throw new InvalidDataException("订阅下载超时");
      if(!complete||rows.Count==0){
       failure=issues.FirstOrDefault()??"订阅未返回可导入的节点";
       break;
      }
      var disposition=reply.Content.Headers.ContentDisposition;
      var (name,profile)=SubscriptionNames.Resolve(origin,Header(reply.Headers,"profile-title"),
       disposition?.FileNameStar??disposition?.FileName,fileName,
       Header(reply.Headers,"subscription-name"),title,final,source.AutomaticTitle);
      string usage=SubscriptionUsage.Describe(Header(reply.Headers,"Subscription-Userinfo"),out var remaining,out var expires);
      return source with{Name=name,AutomaticTitle=profile,Body=body,Updated=DateTime.UtcNow,Request=options,
       DetectedAgent=options.UserAgent==""?agent:"",Usage=usage,RemainingPercent=remaining,Expires=expires};
      }catch(Exception e)when(e is HttpRequestException or OperationCanceledException||(e is IOException&&e is not InvalidDataException)){
       cancellation.ThrowIfCancellationRequested();
      failure=e is OperationCanceledException?"订阅连接超时":"订阅连接失败";
      if(deadline.IsCancellationRequested)throw new InvalidDataException("订阅下载超时");
      if(attempt!=0)goto NextRoute;
     }
    }
   }
   NextRoute:;
  }
  throw new InvalidDataException(failure);
 }

  internal static Uri Address(string value){
  if(string.IsNullOrEmpty(value)||value.Length>4096||!value.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||
     value.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||c=='\\'||c=='#')||
     !Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps||
      uri.UserInfo!=""||value[8..].Split('/','?')[0].Contains('@')||
     uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
   throw new InvalidDataException("请使用不含凭据或片段的 HTTPS 订阅地址");
  return uri;
 }

 static async Task<(HttpResponseMessage Reply,Uri Final)> Send(HttpClient client,Uri origin,SubscriptionRequest options,string agent,CancellationToken token){
  var current=origin;
  bool original=true;
  for(int redirects=0;;redirects++){
   using var request=new HttpRequestMessage(HttpMethod.Get,current);
   request.Headers.TryAddWithoutValidation("User-Agent",original?agent:Agents[0]);
   if(original)foreach(var (name,value) in options.Headers)request.Headers.TryAddWithoutValidation(name,value);
   var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
    if((int)reply.StatusCode is not (301 or 302 or 303 or 307 or 308))return (reply,current);
   using(reply){
    if(redirects>=4||reply.Headers.Location is not Uri location||!Uri.TryCreate(current,location,out var next))
     throw new InvalidDataException("订阅跳转无效或次数过多");
    next=Address(next.AbsoluteUri);
    if(!next.IdnHost.Equals(origin.IdnHost,StringComparison.OrdinalIgnoreCase)||next.Port!=origin.Port){
     if(!options.CrossOrigin)throw new InvalidDataException("订阅尝试跨源跳转，请核实后在下载设置中允许");
     original=false; // Never reattach credentials once the request leaves the original origin.
    }
    current=next;
   }
  }
 }

 static string Header(HttpHeaders headers,string name)=>
  headers.TryGetValues(name,out var values)?string.Join(";",values):"";

 static async Task<string> ReadBody(HttpResponseMessage reply,CancellationToken token){
  if(reply.Content.Headers.ContentLength>MaxBytes)throw new InvalidDataException("订阅超过 8 MB");
  await using var input=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
  using var data=new MemoryStream();
  var buffer=new byte[32768];
  int count;
  while((count=await input.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false))!=0){
   if(data.Length+count>MaxBytes)throw new InvalidDataException("订阅超过 8 MB");
   data.Write(buffer,0,count);
  }
  try{
   byte[] bytes=data.GetBuffer();
   int size=(int)data.Length;
   if(size>=2&&bytes[0]==0xff&&bytes[1]==0xfe)return new UnicodeEncoding(false,true,true).GetString(bytes,2,size-2);
   if(size>=2&&bytes[0]==0xfe&&bytes[1]==0xff)return new UnicodeEncoding(true,true,true).GetString(bytes,2,size-2);
   return Utf8.GetString(bytes,0,size);
  }catch(DecoderFallbackException){throw new InvalidDataException("订阅文本编码无效");}
 }
}
