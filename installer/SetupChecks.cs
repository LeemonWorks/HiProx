using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static partial class Setup {
 static int Verify(){
  try{
   foreach(var os in new[]{"6.1","6.2","6.3","10.0.10240","10.0.14393","10.0.19045","10.0.22631"})
    if(UseLegacy(Version.Parse(os))!=(os.StartsWith("6.")||os=="10.0.10240"))throw new Exception("routing "+os);
   if(SupportedWeb(null)||SupportedWeb("0.0.0.0")||SupportedWeb("108.0")||!SupportedWeb("109.0.1.2")||!SupportedWeb("140.0"))throw new Exception("runtime detection");
   WebInstaller();
   File.WriteAllText("runtime.txt","WebView2 detected: "+WebReady());
   var temp=CreatePrivateTemp("HiProx-verify-");
   try{
    var dir=Path.Combine(temp,"安装 测试","HiProx");
    if(Validate(dir,null)!=""||Validate(Path.GetPathRoot(dir),null)==""||
       Validate(@"\\host\share",null)==""||Validate(@"C:HiProx",null)==""||
       Validate(Path.Combine(Local,"HiProx","data"),null)=="")
     throw new InvalidDataException("path checks");
    Probe(dir);

    var marker=Path.Combine(temp,"nonempty");
    try{
     using(File.Open(marker,FileMode.CreateNew)){}
     if(Validate(temp,null)=="")throw new InvalidDataException("nonempty directory accepted");
    }finally{File.Delete(marker);}

    foreach(var upgrade in new[]{false,true}){
     var file=Path.Combine(temp,upgrade?"check.zip":"check.exe");
     try{
      Extract(file,upgrade);
      if(upgrade){
       var testDir=Path.Combine(temp,"兼容版 升级");
       ReplaceLegacy(testDir,file,false);
       ReplaceLegacy(testDir,file,true);
       if(!File.Exists(AppFile(testDir))||File.Exists(Path.Combine(testDir,"current","HiProxWizard.exe")))throw new Exception("legacy staging");
       CleanKnown(Path.Combine(testDir,"current"));
       Directory.Delete(testDir);
       using var zip=ZipFile.OpenRead(file);
       if(zip.GetEntry("lib/app/HiProx.exe")==null||zip.GetEntry("lib/app/sq.version")==null)
        throw new InvalidDataException("package contents");
      }
     }finally{File.Delete(file);}

     var window=new SetupWindow(@"D:\Programs\HiProx",upgrade,p=>"",(_,_,_,_,_,_,_)=>Task.CompletedTask);
     var content=(FrameworkElement)window.Content;
     content.Measure(new Size(580,double.PositiveInfinity));
     var size=new Size(580,Math.Ceiling(content.DesiredSize.Height));
     content.Arrange(new Rect(size));
     content.UpdateLayout();
     var bitmap=new RenderTargetBitmap(580,(int)size.Height,96,96,PixelFormats.Pbgra32);
     bitmap.Render(content);
     var encoder=new PngBitmapEncoder();
     encoder.Frames.Add(BitmapFrame.Create(bitmap));
     using var image=File.Create(upgrade?"upgrade.png":"install.png");
     encoder.Save(image);
    }
   }finally{Directory.Delete(temp);}
   return 0;
  }catch(Exception error){
   File.WriteAllText("verify-error.txt",error.ToString());
   return 1;
  }
 }
}
