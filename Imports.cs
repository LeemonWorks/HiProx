partial class Shell {
 sealed record ImportPlan(string Token,int Gen,Source[] Basis,List<Source> Next,DateTime Until,string EditedId);
 ImportPlan pendingImport;
 static string Pack(IEnumerable<Map> rows)=>JsonSerializer.Serialize(new{proxies=rows});
 static async Task<Source> Normalize(Source src,List<string> errors){
  var rows=ImportCodec.Parse(src.Body,errors);
  await Engine.CheckImport(rows,errors);
  if(rows.Count==0)throw new InvalidDataException(errors.FirstOrDefault()??"没有可导入的节点");
  return src with{Body=Pack(rows)};
 }
 static List<Map> LocalRows(Source s){
  var rows=Store.Parse(s.Body)["proxies"] as List<object>;
  return rows.Cast<Dictionary<object,object>>().Select(row=>row.ToDictionary(x=>x.Key.ToString(),x=>x.Value)).ToList();
 }
 static string NewLabel()=> "本地节点 "+DateTime.Now.ToString("MMdd-HHmmss-fff");
 async Task ImportAction(JsonElement m){
  string op=m.GetProperty("op").GetString();
  int request=m.GetProperty("request").GetInt32();
  void Reply(object data){
   if(!quitting)view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="intake",request,data}));
  }
  try{
   if(m.GetProperty("generation").GetInt32()!=generation)throw new InvalidDataException("配置已变化，请重新预览");
   var p=pref.Copy();
   if(op=="commitImport"){
    var plan=pendingImport;
    if(plan==null||plan.Gen!=generation||plan.Token!=m.GetProperty("token").GetString()||DateTime.UtcNow>plan.Until||!plan.Basis.SequenceEqual(pref.Sources))
     throw new InvalidDataException("预览已过期，请重新识别");
    p.Sources=plan.Next;
    await Apply(p,editedId:plan.EditedId);
    pendingImport=null;Log("已保存节点");Reply(new{done=true});return;
   }
   pendingImport=null;
   string id=m.TryGetProperty("id",out var el)?el.GetString():"";
   Line target=null;
   int source=-1,offset=-1;
   if(!string.IsNullOrEmpty(id)){
    target=live?.Lines.FirstOrDefault(x=>x.Id==id)??throw new InvalidDataException("节点已变化，请重新打开");
    source=target.SourceIndex;
    offset=live.Lines.Where(x=>x.SourceIndex==source).TakeWhile(x=>x!=target).Count();
    if(op=="nodeShare"||op=="nodeCopy"||op=="nodeEdit"){
     var text=Pack(new[]{new Map(target.Def){["name"]=target.Name}});
     if(op=="nodeCopy"){SubscriptionShare.Copy(text);Reply(new{copied=true});return;}
     string qr="";
     if(op=="nodeShare"){
      try{qr=Convert.ToBase64String(SubscriptionShare.Qr(text));}catch(InvalidDataException){}
     }
     Reply(new{text,qr});return;
    }
    if(p.Sources[source].Url!="")throw new InvalidDataException("远程节点请先复制为本地节点");
    if(op=="nodeDelete"){
     var local=LocalRows(p.Sources[source]);
     if(local.Count<=1)throw new InvalidDataException("请移除此来源");
     local.RemoveAt(offset);
     p.Sources[source]=p.Sources[source] with{Body=Pack(local),Updated=DateTime.UtcNow};
     await Apply(p);Log("已移除本地节点");Reply(new{done=true});return;
    }
   }
   var errors=new List<string>();
   var inputs=new List<Source>();
   string remark=m.TryGetProperty("remark",out var remarkEl)?remarkEl.GetString().Trim():"";
   if(remark.Length>40)throw new InvalidDataException("备注最多 40 个字符");
   if(op=="vergePreview")inputs.AddRange(Store.Local());
   else{
    var chunks=m.GetProperty("items").EnumerateArray().ToArray();
    if(chunks.Length is <1 or >32)throw new InvalidDataException("每次可导入 1 至 32 份内容");
    if(chunks.Sum(x=>x.GetProperty("text").GetString().Length)>8000000)throw new InvalidDataException("输入超过 8 MB");
    int bytes=0;
    for(int i=0;i<chunks.Length;i++){
     string raw=chunks[i].GetProperty("text").GetString().Trim();
     string name=Path.GetFileName(chunks[i].GetProperty("name").GetString()??"");
     if(chunks[i].TryGetProperty("remote",out var remote)&&remote.GetBoolean()){
      if(source>=0)throw new InvalidDataException("编辑节点时请粘贴单个节点");
      try{
       if(p.Sources.Concat(inputs).Any(x=>x.Url==raw))throw new InvalidDataException("此订阅已经添加");
       var downloaded=await Store.Fetch(raw,"订阅 "+DateTime.Now.ToString("MMdd-HHmmss")+"-"+(i+1));
       bytes+=Encoding.UTF8.GetByteCount(downloaded.Body);
       if(bytes>8000000){errors.Add("订阅合计超过 8 MB，剩余内容请分批导入");break;}
       inputs.Add(downloaded);
      }catch(Exception e){errors.Add($"订阅 {i+1} · "+Explain(e));}
     }else inputs.Add(new(name==""?NewLabel():name,"",raw,DateTime.UtcNow));
    }
   }
   var changed=new List<int>();
   foreach(var item in inputs){
    if(quitting)return;
    var issues=new List<string>();
    Source s;
    try{s=await Task.Run(()=>Normalize(item,issues));}
    catch(InvalidDataException e){if(issues.Count==0)issues.Add(e.Message);errors.AddRange(issues.Select(x=>item.Name+" · "+x));continue;}
    errors.AddRange(issues.Select(x=>item.Name+" · "+x));
    if(source>=0){
     var replacement=LocalRows(s);
     if(replacement.Count!=1||inputs.Count!=1||issues.Count>0)throw new InvalidDataException("编辑时仅允许一个有效节点");
     var local=LocalRows(p.Sources[source]);local[offset]=replacement.Single();
     p.Sources[source]=p.Sources[source] with{Body=Pack(local),Updated=DateTime.UtcNow};changed.Add(source);
    }else{
     int previous=op=="vergePreview"?p.Sources.FindIndex(x=>x.Url!=""&&x.Url==s.Url):-1;
     if(previous>=0){var old=p.Sources[previous];p.Sources[previous]=old with{Body=s.Body,Updated=s.Updated};changed.Add(previous);}
     else{
      var label=s.Name;int n=1;
      while(p.Sources.Any(x=>x.Name==label))label=s.Name+" ("+(++n)+")";
      changed.Add(p.Sources.Count);p.Sources.Add(s with{Name=label,Remark=remark});
     }
    }
   }
   if(changed.Count==0){Reply(new{errors,rows=Array.Empty<object>()});return;}
   var all=await Task.Run(()=>Line.Build(p));
   bool Selected(Line x)=>changed.Contains(x.SourceIndex)&&(source<0||x.Id==id);
   var seen=all.Where(x=>!Selected(x)).Select(x=>x.Signature).ToHashSet();
   var rows=all.Where(Selected).Select(x=>new{name=x.Name,type=x.Type,region=x.Region,duplicate=!seen.Add(x.Signature),filtered=x.Filtered,origin=x.Source}).ToList();
   if(rows.Count==0)throw new InvalidDataException("未找到有效节点");
   string token=Guid.NewGuid().ToString("N");
   pendingImport=new(token,generation,pref.Sources.ToArray(),p.Sources,DateTime.UtcNow.AddMinutes(10),id);
   Reply(new{token,rows,errors,replace=changed.Count(x=>x<pref.Sources.Count),sources=changed.Count});
  }catch(Exception ex){Reply(new{error=Explain(ex)});}
 }
}
