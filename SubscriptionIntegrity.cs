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

 // A rename follows the connection signature. It is transferable only when that signature carries a
 // single label on each side and neither label is shared, so a remark, favorite or node exclusion
 // never lands on a different configuration. Applying the whole map at once keeps swapped names right.
 internal static Dictionary<string,string> Renames(IReadOnlyList<Line> before,IReadOnlyList<Line> after){
  var oldLabels=before.ToLookup(Label);
  var newLabels=after.ToLookup(Label);
  var targets=after.ToLookup(x=>x.Signature);
  var moves=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var group in before.GroupBy(x=>x.Signature)){
   var from=group.Select(Label).ToList();
   var to=targets[group.Key].Select(Label).ToList();
   // Match unchanged labels first; only a node whose label moved away can be renamed.
   var settled=from.Intersect(to,StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
   from.RemoveAll(settled.Contains);
   to.RemoveAll(settled.Contains);
   if(from.Count!=1||to.Count!=1||from[0]==to[0])continue;
   if(oldLabels[from[0]].Count()>1||newLabels[to[0]].Count()>1)continue;
   moves[from[0]]=to[0];
  }
  return moves;
 }

 internal static void InheritLabels(Pref p,IEnumerable<Line> previous,IEnumerable<Line> next){
  var before=previous.ToList();
  var after=next.ToList();
  var moves=Renames(before,after);
  var oldLabels=before.ToLookup(Label);
  var newLabels=after.ToLookup(Label);
  bool Reused(string key)=>!moves.ContainsKey(key)&&Replaced(key,oldLabels,newLabels);
  foreach(var labels in new[]{p.Favorites,p.Exclude}){
   labels.RemoveAll(Reused);
   for(int i=0;i<labels.Count;i++)labels[i]=moves.GetValueOrDefault(labels[i],labels[i]);
  }
  // Clear stale destinations before moving labels, so swaps keep both remarks.
  foreach(var key in p.NodeRemarks.Keys.Where(Reused).ToArray())p.NodeRemarks.Remove(key);
  var moved=p.NodeRemarks.Where(x=>moves.ContainsKey(x.Key)).ToArray();
  foreach(var pair in moved)p.NodeRemarks.Remove(pair.Key);
  foreach(var pair in moved)p.NodeRemarks[moves[pair.Key]]=pair.Value;
 }

 static bool Replaced(string label,ILookup<string,Line> before,ILookup<string,Line> after){
  var old=before[label];
  var next=after[label];
  return old.Any()&&next.Any()&&!old.Select(x=>x.Signature).Intersect(next.Select(x=>x.Signature)).Any();
 }

 // A local edit changes one line in place; keep its labels only when no other line answers to either name.
 internal static void InheritLabel(Pref p,Line before,Line after,IReadOnlyList<Line> siblings){
  string previous=Label(before),current=Label(after);
  if(previous==current||siblings.Any(x=>x!=after&&(Label(x)==previous||Label(x)==current)))return;
  if(p.Favorites.Remove(previous)&&!p.Favorites.Contains(current))p.Favorites.Add(current);
  if(p.Exclude.Remove(previous)&&!p.Exclude.Contains(current))p.Exclude.Add(current);
  if(p.NodeRemarks is { } remarks&&remarks.Remove(previous,out var alias)&&!remarks.ContainsKey(current))remarks[current]=alias;
 }

 static string Label(Line l)=>"节点/"+l.Source+"/"+l.Name;
}
