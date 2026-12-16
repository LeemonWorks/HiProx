partial class Shell {
 void OpenAboutLink(string key){
  if(smoke||!IsVisible||!IsActive)return;
  var url=key switch{
   "project"=>AppUpdate.Repo,
   "issue"=>AppUpdate.Repo+"/issues",
   "db"=>"https://db-ip.com/db/download/ip-to-country-lite",
   _=>throw new InvalidDataException("未知项目链接")
  };
  SubscriptionShare.Copy(url);
  Log("已复制链接");
 }
 void ReadNotice(string key){
  var assembly=typeof(Shell).Assembly;
  var names=assembly.GetManifestResourceNames()
   .Where(x=>x.StartsWith("notice.",StringComparison.Ordinal)||x is "jsQR.LICENSE" or "Velopack.LICENSE" or "QRCoder.LICENSE")
   .OrderBy(x=>x,StringComparer.Ordinal).ToArray();
  if(!names.Contains(key))throw new InvalidDataException("找不到此许可文件");
  using var input=new StreamReader(assembly.GetManifestResourceStream(key));
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="notice",key,names,text=input.ReadToEnd()}));
 }
}
