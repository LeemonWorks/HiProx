using QRCoder;
using System.Runtime.InteropServices;
static class SubscriptionShare {
 internal static string Address(Pref pref,int index){
  if(index<0||index>=pref.Sources.Count)throw new InvalidDataException("订阅已经变化，请重新选择");
  var url=pref.Sources[index].Url;
  if(string.IsNullOrWhiteSpace(url))throw new InvalidDataException("本地文件没有订阅链接");
  if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")||url.Any(char.IsControl))
   throw new InvalidDataException("仅支持查看和分享 HTTP 或 HTTPS 订阅链接");
  return url;
 }
 internal static byte[] Qr(string address){
  try{
   using var generator=new QRCodeGenerator();
   using var data=generator.CreateQrCode(address,QRCodeGenerator.ECCLevel.M,forceUtf8:true);
   using var qr=new PngByteQRCode(data);
   return qr.GetGraphic(8);
  }catch(QRCoder.Exceptions.DataTooLongException){throw new InvalidDataException("链接过长，无法生成二维码，请改用复制链接");}
 }
 internal static void Copy(string url){
  var data=new System.Windows.DataObject();
  data.SetText(url,System.Windows.TextDataFormat.UnicodeText);
  using var noHistory=new MemoryStream(new byte[4]);
  using var noCloud=new MemoryStream(new byte[4]);
  data.SetData("CanIncludeInClipboardHistory",noHistory,false);
  data.SetData("CanUploadToCloudClipboard",noCloud,false);
  try{System.Windows.Clipboard.SetDataObject(data,true);}
  catch(ExternalException){throw new InvalidDataException("剪贴板正忙，请重试或显示地址后手动复制");}
 }
}
partial class Shell {
 void Share(JsonElement m){
  if(smoke||!IsVisible||!IsActive)return;
  int index=m.GetProperty("index").GetInt32();
  var url=SubscriptionShare.Address(pref,index);
  var action=m.GetProperty("action").GetString();
  var token=m.GetProperty("token").GetInt32();
  string data="";
  switch(action){
   case "copy":SubscriptionShare.Copy(url);notice="订阅链接已复制，请仅分享给可信的人";return;
   case "show":data=url;break;
   case "qr":data=Convert.ToBase64String(SubscriptionShare.Qr(url));break;
   default:throw new InvalidDataException("无效的分享方式");
  }
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="share",generation,index,token,action,data}));
 }
}
