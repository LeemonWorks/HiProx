partial class Engine {
 // 只运行离线配置检查。内核报错可能包含密码，不向界面或日志转发原文。
 internal static async Task CheckImport(List<Map> rows,List<string> issues){
  if(rows.Count==0)return;
  Directory.CreateDirectory(Store.Root);
  PrepareFiles();
  using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
  for(int pass=0;pass<24&&rows.Count>0;pass++){
   var payload=JsonSerializer.Serialize(new{proxies=rows.Select((row,i)=>new Map(row){["name"]="L"+(i+1)})});
   using var proc=new Process{StartInfo=new ProcessStartInfo(CoreFile){
    ArgumentList={"-d",Store.Root,"-t","-f","-"},WorkingDirectory=Store.Root,UseShellExecute=false,CreateNoWindow=true,
    RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),RedirectStandardOutput=true,RedirectStandardError=true}};
   timeout.Token.ThrowIfCancellationRequested();
   proc.Start();
   try{
    Job.Bind(proc);
    var output=proc.StandardOutput.ReadToEndAsync(timeout.Token);
    var err=proc.StandardError.ReadToEndAsync(timeout.Token);
    await proc.StandardInput.WriteAsync(payload.AsMemory(),timeout.Token);proc.StandardInput.Close();
    await proc.WaitForExitAsync(timeout.Token);
    string result=await output+await err;
    if(proc.ExitCode==0)return;
    var match=Regex.Match(result,@"proxy (\d+):");
    if(!match.Success||!int.TryParse(match.Groups[1].Value,out var index)||index>=rows.Count)
      throw new InvalidDataException("内核无法校验此配置，请检查协议参数");
    issues.Add("节点 "+(index+1)+" · 内核不支持该配置，请检查协议、加密方式和密钥");
    rows.RemoveAt(index);
   }finally{if(!proc.HasExited)proc.Kill();}
  }
  if(rows.Count>0)throw new InvalidDataException("内核拒绝的配置过多，请分批检查节点");
 }
}
