using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Entities;

namespace StrmAssistant.Common.Optical
{
    // Public, path-free API/cache schema. An authored title is not a simultaneous video stream.
    public sealed class OpticalDiscInfo
    {
        public int SchemaVersion { get; set; } = 1;
        public string DiscType { get; set; }
        public long ImageSize { get; set; }
        public string MainTitleId { get; set; }
        public DateTimeOffset ScannedAtUtc { get; set; }
        public List<OpticalTitleInfo> Titles { get; set; }
    }
    public sealed class OpticalTitleInfo
    {
        public string TitleId { get; set; }
        public string Name { get; set; }
        public int? DvdTitleNumber { get; set; }
        public int? DvdTitleSet { get; set; }
        public int? BluRayPlaylistNumber { get; set; }
        public long? RunTimeTicks { get; set; }
        public int SegmentCount { get; set; }
        public long[] ChapterStartTicks { get; set; }
        public string ProbeStatus { get; set; }
        public int ProbeAttempts { get; set; }
        public DateTimeOffset? LastProbeUtc { get; set; }
        public List<OpticalTrackInfo> MediaStreams { get; set; }
        internal static OpticalTitleInfo From(OpticalTitle title) => new OpticalTitleInfo
        {
            TitleId=title.Id, Name=title.Name, DvdTitleNumber=title.DvdTitleNumber,DvdTitleSet=title.DvdTitleSet,
            BluRayPlaylistNumber=title.BluRayPlaylistNumber,RunTimeTicks=title.DurationTicks>0?title.DurationTicks:(long?)null,
            SegmentCount=title.PlayItemCount,ChapterStartTicks=title.Chapters.Where(t=>t>=0&&t<title.DurationTicks).Distinct().OrderBy(t=>t).ToArray(),
            ProbeStatus=title.NavigationStatus=="parsed"?"pending":title.NavigationStatus
        };
        internal void SetStreams(IEnumerable<MediaStream> streams)
        {
            MediaStreams=streams.Where(s=>!s.IsExternal).Select(s=>new OpticalTrackInfo
            {
                Index=s.Index,Type=s.Type.ToString(),Codec=s.Codec,Language=s.Language,Width=s.Width,Height=s.Height,
                Channels=s.Channels,ChannelLayout=s.ChannelLayout,BitRate=s.BitRate,BitDepth=s.BitDepth,Profile=s.Profile,
                SampleRate=s.SampleRate,IsDefault=s.IsDefault,IsForced=s.IsForced
            }).ToList();
            ProbeStatus="complete";
        }
    }
    public sealed class OpticalTrackInfo
    {
        public int Index { get; set; }
        public string Type { get; set; }
        public string Codec { get; set; }
        public string Language { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public int? Channels { get; set; }
        public string ChannelLayout { get; set; }
        public int? BitRate { get; set; }
        public int? BitDepth { get; set; }
        public string Profile { get; set; }
        public int? SampleRate { get; set; }
        public bool IsDefault { get; set; }
        public bool IsForced { get; set; }
    }
}
