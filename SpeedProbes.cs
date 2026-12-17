// The viewport can jump while a scan is running. Promote only nodes still in the queue.
sealed class SpeedProbeQueue<T>(Func<T,string> id) {
 readonly LinkedList<T> fifo=new();
 readonly Dictionary<string,LinkedListNode<T>> byId=new(StringComparer.Ordinal);
 int promoted;
 internal int Count=>fifo.Count;
 internal void Add(T item){
  var node=new LinkedListNode<T>(item);
  byId.Add(id(item),node);
  fifo.AddLast(node);
 }
 internal T Take(IReadOnlyList<string> visible){
  var next=fifo.First;
  if(promoted<3){
   foreach(var key in visible){
    if(!byId.TryGetValue(key,out var match))continue;
    next=match;
    break;
   }
  }
  promoted=next==fifo.First?0:promoted+1;
  fifo.Remove(next);
  byId.Remove(id(next.Value));
  return next.Value;
 }
}

partial class Engine {
 internal sealed class ProbeBudget(int start=2){
  readonly int initial=start;
  int size=start,samples,slow;
  internal int Limit(int max)=>Math.Min(size,max);
  internal void Reset(){
   size=initial;
   samples=slow=0;
  }
  internal void Observe(bool healthy,int max){
   if(!healthy)slow++;
   int limit=Limit(max);
   if(++samples<Math.Max(4,limit))return;
   if(slow*3>=samples)size=Math.Max(1,limit/2);
   else if(slow==0)size=Math.Min(max,limit+1);
   samples=slow=0;
  }
 }

 internal const int SpeedViewportLimit=96;
 string[] speedViewport=Array.Empty<string>();
 HashSet<string> speedViewportIds=new(StringComparer.Ordinal);
 DateTime speedViewportUntil;
 int ordinaryProbeTurns;
 IReadOnlyList<string> SpeedViewport=>Now<speedViewportUntil?speedViewport:Array.Empty<string>();
 internal void SetSpeedViewport(IEnumerable<string> ids){
  speedViewport=ids.Take(SpeedViewportLimit).Distinct(StringComparer.Ordinal).ToArray();
  speedViewportIds=new(speedViewport,StringComparer.Ordinal);
  speedViewportUntil=Now.AddSeconds(15);
 }
 bool ShowBenchHistory(Line line)=>line==Routes.FirstOrDefault()?.Active||line==queueActive||
  Now<speedViewportUntil&&speedViewportIds.Contains(line.Id);

 internal bool HealthySpeedCandidate(Line line)=>!line.Excluded&&!line.IsNotice&&
  !string.IsNullOrEmpty(line.Signature)&&line.ProbeEpoch==networkEpoch&&line.Available(Now);

 internal Line[] SpeedCandidates(IEnumerable<Line> lines,Line main=null)=>lines
  .Where(line=>line.Signature!=main?.Signature&&HealthySpeedCandidate(line))
  .OrderByDescending(line=>line.Merit).ThenBy(line=>line.Q.LastMs)
  .DistinctBy(line=>line.Signature,StringComparer.Ordinal).Take(3).ToArray();
}
