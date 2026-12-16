static class AuthorSupport {
 // Set this only to the verified creator's public profile when preparing a release.
 internal static readonly string Url=Profile("LeemonWorks");
 internal static string Profile(string slug)=>slug!=null&&Regex.IsMatch(slug,@"\A[A-Za-z0-9_-]+\z")
  ?"https://afdian.com/a/"+slug:"";
}
partial class Shell {
 void SupportAuthor(string op){
  if(smoke||!IsVisible||!IsActive)return;
  var url=AuthorSupport.Url;
  if(url.Length==0)throw new InvalidDataException("作者主页尚未开通。");
  if(op=="supportCopy"){
   SubscriptionShare.Copy(url);
   Log("已复制爱发电主页链接");
   return;
  }
  try{using var browser=Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
  catch(Exception e)when(e is System.ComponentModel.Win32Exception or InvalidOperationException){
   throw new InvalidDataException("无法打开默认浏览器，请复制链接后访问。");
  }
 }
}
