static class SubscriptionNames {
 internal static (string Name,string Title) Resolve(Uri origin,string profile,string disposition,string file,string header,string metadata,
  Uri final=null,string previous=""){
  foreach(var candidate in new[]{CleanTitle(profile,origin,final),FileTitle(disposition,origin,final),FileTitle(file,origin,final),
   CleanTitle(header,origin,final),CleanTitle(metadata,origin,final),CleanTitle(previous,origin,final)})
   if(candidate!="")return (candidate,candidate);
  return (origin.IdnHost,"");
 }

 static string FileTitle(string value,Uri origin,Uri final){
  if(string.IsNullOrEmpty(value)||value.Length>512)return "";
  value=value.Trim().Trim('"');
  if(value.IndexOfAny(new[]{'/','\\'})>=0)return "";
  var extension=Path.GetExtension(value);
  if(extension.ToLowerInvariant() is ".yaml" or ".yml" or ".json" or ".txt" or ".conf" or ".ini")value=value[..^extension.Length];
  if(value.Equals("config",StringComparison.OrdinalIgnoreCase)||value.Equals("subscribe",StringComparison.OrdinalIgnoreCase)||
     value.Equals("subscription",StringComparison.OrdinalIgnoreCase))return "";
  return CleanTitle(value,origin,final);
 }

 static string CleanTitle(string value,Uri origin,Uri final){
  if(string.IsNullOrWhiteSpace(value)||value.Length>512)return "";
  value=Uri.UnescapeDataString(value.Trim());
  if(value.StartsWith("base64:",StringComparison.OrdinalIgnoreCase)){
   if(!ImportCodec.TryBase64(value[7..],out value))return "";
  }else if(value.EndsWith('=')&&ImportCodec.TryBase64(value,out var decoded))value=decoded;
  value=value.Trim();
  if(value.Length is <1 or >64||value.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format||
     c is '/' or '\\' or '?' or '&' or '=' or ':' or '@' or '#' or '%' or '<' or '>'))return "";
  if(Regex.IsMatch(value,@"\A(?:[A-Fa-f0-9]{12,}|[A-Za-z0-9_-]{24,})\z"))return "";
  if(EchoesToken(origin,value)||final!=origin&&EchoesToken(final,value))return "";
  return value;
 }

 static bool EchoesToken(Uri url,string title){
  if(url==null)return false;
  // Never use the URL path as a fallback; also reject echoed path or query tokens in metadata.
  var path=url.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
  var query=url.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries)
   .Select(x=>x[(x.IndexOf('=')+1)..]);
  return path.Concat(query).Select(Uri.UnescapeDataString)
   .Any(x=>x.Length>=4&&title.Contains(x,StringComparison.OrdinalIgnoreCase));
 }

 internal static string Unique(string name,IEnumerable<Source> existing){
  var names=existing.Select(s=>s.Name).ToHashSet(StringComparer.Ordinal);
  string label=name;
  for(int n=2;names.Contains(label);n++)label=$"{name} ({n})";
  return label;
 }
}
