using System;

namespace StrmAssistant.Common.OfflineMarkers
{
    // One episode = 1 work unit, including skipped/failed episodes. The 70/20/10
    // weights are phase estimates, not a promised wall-clock ETA.
    internal sealed class OfflineMarkerProgress
    {
        public const double WindowWeight=.35, ProbeWeight=.70, CompareWeight=.20, FinishWeight=.10;
        private double _units,_last;
        public int Total { get; set; }
        public void Advance(double units) => _units+=Math.Max(0,units);
        public double Percent(double partial=0,bool completed=false)
        {
            if(completed)return _last=100;
            if(Total<=0)return _last;
            var value=Math.Max(0,Math.Min(99.999,100*(_units+Math.Max(0,partial))/Total));
            return _last=Math.Max(_last,value);
        }
    }
}
