using System;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace StrmAssistant.Common.OfflineMarkers
{
    public sealed class OfflineMarkerStatus
    {
        public string State {get;set;}
        public DateTimeOffset StartedUtc {get;set;}
        public DateTimeOffset? FinishedUtc {get;set;}
        public bool Preview {get;set;}
        public int Total {get;set;}
        public int Processed {get;set;}
        public int Intros {get;set;}
        public int Credits {get;set;}
        public int Uncertain {get;set;}
        public int Skipped {get;set;}
        public int Failed {get;set;}
        public int Reused {get;set;}
        public double Percent {get;set;}
        public int Inspected {get;set;}
        public int Fingerprinted {get;set;}
        public string Phase {get;set;}
        public long? CurrentItemId {get;set;}
        public int StepCurrent {get;set;}
        public int StepTotal {get;set;}
        public int StepElapsedSeconds {get;set;}
        public DateTimeOffset? UpdatedUtc {get;set;}
    }
    internal static class OfflineMarkerStatusStore
    {
        private static OfflineMarkerStatus _status;
        private static string PathName=>Path.Combine(Plugin.Instance.ApplicationPaths.DataPath,"strmassistant-offline-markers-status.json");
        public static OfflineMarkerStatus Get()
        {
            var value=Volatile.Read(ref _status);
            if(value!=null)return value;
            try
            {
                value=JsonSerializer.Deserialize<OfflineMarkerStatus>(File.ReadAllText(PathName));
                if(value?.State=="running")value.State="interrupted";
            }
            catch(Exception e) when(e is IOException || e is UnauthorizedAccessException || e is JsonException){}
            return value;
        }
        public static void Set(OfflineMarkerStatus value,bool persist)
        {
            Volatile.Write(ref _status,value);
            if(!persist)return;
            try
            {
                var path=PathName;Directory.CreateDirectory(Path.GetDirectoryName(path));
                var tmp=path+".tmp";
                File.WriteAllText(tmp,JsonSerializer.Serialize(value));
                File.Move(tmp,path,true);
            }
            catch(Exception e) when(e is IOException || e is UnauthorizedAccessException)
            {Plugin.Instance.Logger.Warn("OfflineMarkers - status storage unavailable");}
        }
    }
}
