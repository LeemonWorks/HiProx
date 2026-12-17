sealed record SubscriptionStats(int Before,int Accepted,int Rejected,int Duplicates,int Notices,
 int PreviousUnique,int CurrentUnique,int Added,int Removed,bool Protected);

static class SubscriptionIntegrity {
 internal static SubscriptionStats Compare(IReadOnlyList<Line> previous,IReadOnlyList<Line> next,int rejected,Pref settings=null){
  var old=previous.Where(x=>!x.IsNotice).Select(x=>x.Signature).ToHashSet();
  var usable=next.Where(x=>!x.IsNotice).ToList();
  var current=usable.Select(x=>x.Signature).ToHashSet();
  bool lostKey=settings!=null&&new[]{settings.Last,settings.ManualPrimary,settings.Backup,settings.Backup2}.Concat(settings.Selections.Values).Any(id=>old.Contains(id)&&!current.Contains(id));
  bool switchedProtocols=old.Count>0&&usable.Count>0&&!previous.Where(x=>!x.IsNotice).Select(x=>x.Type).Intersect(usable.Select(x=>x.Type)).Any();
  return new(previous.Count,next.Count,rejected,usable.Count-current.Count,next.Count-usable.Count,
   old.Count,current.Count,current.Except(old).Count(),old.Except(current).Count(),
   lostKey||switchedProtocols||old.Count>0&&(current.Count==0||current.Count<=old.Count/2));
 }

 internal static void InheritLabels(Pref p,IEnumerable<Line> previous,IEnumerable<Line> next){
  var oldGroups=previous.ToLookup(l=>l.Signature);
  var nextGroups=next.ToLookup(l=>l.Signature);
  var aliases=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var group in oldGroups){
   var from=group.ToList();
   var to=nextGroups[group.Key].ToList();
   // Match unchanged labels first. Only transfer a renamed node when the remaining match is unambiguous.
   var common=from.Select(Label).Intersect(to.Select(Label)).ToHashSet();
   from.RemoveAll(l=>common.Contains(Label(l)));
   to.RemoveAll(l=>common.Contains(Label(l)));
   if(from.Count==1&&to.Count==1)aliases.TryAdd(Label(from[0]),Label(to[0]));
  }
  for(int i=0;i<p.Favorites.Count;i++)p.Favorites[i]=aliases.GetValueOrDefault(p.Favorites[i],p.Favorites[i]);
  for(int i=0;i<p.Exclude.Count;i++)p.Exclude[i]=aliases.GetValueOrDefault(p.Exclude[i],p.Exclude[i]);
 }

 static string Label(Line l)=>"节点/"+l.Source+"/"+l.Name;
}
