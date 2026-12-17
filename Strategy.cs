partial class Shell{
 async Task<bool> StrategyCommand(string op,JsonElement m){
  if(op is "localPortSave" or "localPortCheck" or "localPortCopy"){
   await LocalPortCommand(op,m);
   return true;
  }
  if(op is not ("strategySave" or "strategyStatus"))return false;
  if(smoke)return true;
  int request=m.GetProperty("request").GetInt32();
  string error=null;
  if(op=="strategySave"){
   try{
    var old=pref.Strategy??new();
    if(!m.TryGetProperty("strategy",out var value)||value.ValueKind!=JsonValueKind.Object)
     throw new InvalidDataException("缺少线路策略设置");
    StrategySettings settings;
    try{settings=(value.Deserialize<StrategySettings>() with{Port=old.Port}).Validate();}
    catch(JsonException e){throw new InvalidDataException("线路策略参数格式无效",e);}

    if(settings!=old){
     if(live is {Dead:false}&&live.Routes.Any(r=>r.Changing))
      throw new InvalidDataException("线路正在验证或切换，请稍后再更改策略");
     var p=pref.Copy();p.Strategy=settings;
     if(p.Sources.Count>0&&settings.RequiresReload(old))await Apply(p);
     else SaveStrategy(p,"线路策略");
    }
   }catch(Exception e){
    error=Explain(e);
    if(!quitting)Log(error);
   }
  }
  if(!quitting){
   var e=live;
   var status=JsonSerializer.Serialize(new{
     request,error,saved=op=="strategySave"&&error==null,
     strategy=pref.Strategy,
     online=e==null||e.Dead?(bool?)null:e.StrategyOnline
   });
   await view.CoreWebView2.ExecuteScriptAsync("window.strategyReply?.("+status+")");
  }
  return true;
 }

 void SaveStrategy(Pref p,string label){
  CaptureSnapshot(pref,label);live?.Remember(p);
  Store.Save("settings.bin",p);
  pref=p;
  live?.UpdateStrategy(p);
  Log(label+"已保存");
 }

 async Task LocalPortCommand(string op,JsonElement m){
  if(smoke)return;
  int request=m.GetProperty("request").GetInt32();
  string error=null;
  try{
   if(op=="localPortCopy"){
    if(live is not {Dead:false})throw new InvalidDataException("本地代理尚未监听");
    string scheme=m.GetProperty("scheme").GetString();
    if(scheme is not ("http" or "socks5"))throw new InvalidDataException("无效的代理协议");
    System.Windows.Clipboard.SetText($"{scheme}://127.0.0.1:{live.Port}");
   }else{
    if(!m.TryGetProperty("port",out var value)||value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out int port))
     throw new InvalidDataException("请输入 1024–65535 之间的整数，或选择自动分配");
    StrategySettings.ValidatePort(port);
    Engine.CheckLocalPort(port,live);
    if(op=="localPortSave"){
     var old=pref.Strategy??new();
     bool reload=pref.Sources.Count>0&&(port!=old.Port||live is not {Dead:false}||port!=0&&live.Port!=port);
     if(reload||port!=old.Port){
      if(reload&&live is {Dead:false}&&live.Routes.Any(r=>r.Changing))
       throw new InvalidDataException("线路正在验证或切换，请稍后再更改端口");
      var p=pref.Copy();p.Strategy=old with{Port=port};
      if(reload)await Apply(p);
      else SaveStrategy(p,"本机代理端口");
     }
    }
   }
  }catch(Exception e){
   error=Explain(e);
   if(op=="localPortSave"&&!quitting)Log(error);
  }
  if(!quitting){
   var status=JsonSerializer.Serialize(new{request,error,configured=pref.Strategy?.Port??0,
    port=live is {Dead:false}?live.Port:(int?)null});
   await view.CoreWebView2.ExecuteScriptAsync("window.localPortReply?.("+status+")");
  }
 }
}
