partial class Engine {
 readonly Func<Line,double?> readFreshSpeed;
 internal int? QualityRank(Line line)=>QualityRank(line,Now,readFreshSpeed(line));

 int? QualityRank(Line line,DateTime now,double? speed){
  var window=TimeSpan.FromSeconds(Math.Max(90,Strategy.OrdinarySeconds*5));
  var recent=line.Q.Recent(now,window).ToArray();
  int successes=0,pairs=0,previous=0;
  double latency=0,jitter=0;
  foreach(int ms in recent){
   if(ms>0){
    successes++;
    latency+=ms;
    if(previous>0){pairs++;jitter+=Math.Abs((double)ms-previous);}
   }
   previous=ms;
  }

  // Prior days provide history independent of current probes and exit observations.
  long attempts=0,good=0;
  foreach(var day in line.Track.Days){
   if(day.Day>=now.Date||day.Day<now.Date.AddDays(-6))continue;
   attempts+=day.N;good+=day.Good;
  }
  if(recent.Length==0&&speed==null&&attempts==0)return null;

  double score=30d*successes/Math.Max(5,recent.Length);
  if(speed is >0)score+=25*speed.Value/(speed.Value+5);
  if(successes>0)score+=20*200/(200+latency/successes)*Math.Min(1,successes/3d);
  if(pairs>0)score+=15*100/(100+jitter/pairs)*Math.Min(1,pairs/3d);
  if(attempts>0)score+=10d*good/Math.Max(10L,attempts);
  return Math.Clamp((int)Math.Round(score),0,100);
 }

 double? ModeValue(Line line,DateTime now)=>Strategy.Mode switch{
  "performance"=>QualityRank(line,now,readFreshSpeed(line)),
  "speed"=>readFreshSpeed(line),
  "latency"=>line.Q.Ready(now)?-line.Q.RecentLatency:null,
  _=>null
 };

 double? OptimizationGain(Line active,Line candidate,DateTime now){
  if(!active.Q.Ready(now)||!candidate.Q.Ready(now))return null;
  double? baseline,challenger;
  double minimum;
  switch(Strategy.Mode){
   case "performance":
    var from=readFreshSpeed(active);
    var to=readFreshSpeed(candidate);
    bool comparable=from.HasValue&&to.HasValue;
    baseline=QualityRank(active,now,comparable?from:null);
    challenger=QualityRank(candidate,now,comparable?to:null);
   minimum=8;
   break;
   case "speed":
    return SpeedGain(readFreshSpeed(active),readFreshSpeed(candidate));
   case "latency":
    baseline=-active.Q.RecentLatency;
    challenger=-candidate.Q.RecentLatency;
    minimum=Math.Max(20,active.Q.RecentLatency*.20);
    break;
   default:return null;
  }
  var gain=challenger-baseline;
  return gain>=minimum?gain:null;
 }

 internal static double? SpeedGain(double? active,double? candidate){
  if(active is not >0||candidate is not >0)return null;
  double gain=candidate.Value-active.Value;
  return gain>=Math.Max(.1,active.Value*.25)?gain:null;
 }
}
