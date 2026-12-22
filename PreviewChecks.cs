partial class Shell{
 internal static void PreviewChecks(){
  var config=new Pref{Ui=new DesktopPrefs{Days=9},SiteHosts=new(){"example.org"},SitePins=new(){"example.org"},Rules=new(){new("PROCESS-NAME","example.exe","DIRECT")}};
  byte[] encrypted=VaultEncrypt(VaultSerialize(config),"fixture-password");
  var decoded=VaultReadConfig(VaultDecrypt(encrypted,"fixture-password"));
  if(decoded.Ui.Days!=9||decoded.SiteHosts.Single()!="example.org"||decoded.SitePins.Single()!="example.org"||!Engine.BuildRules(decoded).Contains("PROCESS-NAME,example.exe,DIRECT"))throw new Exception("backup roundtrip");
  encrypted[^1]^=1;
  try{VaultDecrypt(encrypted,"fixture-password");throw new Exception("modified ciphertext accepted");}catch(CryptographicException){}
  var row=MonitorParse(JsonSerializer.SerializeToElement(new{metadata=new{host="example.org",process="example.exe",network="tcp"},chains=new[]{"L1","MAIN"},download=456,upload=123}),"a",new(){{"L1","line"}});
  if(row.host!="example.org"||row.process!="example.exe"||row.line!="line"||row.down!=456||row.up!=123)throw new Exception("connection parse");
  var bin=new MonitorBucket().Add(50).Add(0).Add(250);
  if(bin.Ok!=2||bin.Total!=3||bin.Sum!=300||bin.Min!=50||bin.Max!=250)throw new Exception("statistics");
  try{SiteProbe.Validate("example.org/secret");throw new Exception("path accepted");}catch(InvalidDataException){}
 }
}
