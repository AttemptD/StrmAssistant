using DiscUtils;
using DiscUtils.Iso9660;
using DiscUtils.Udf;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace StrmAssistant.Common.Optical
{
    internal sealed class OpticalPart
    {
        public string Path;
        public long Offset;
        public long Length;
    }

    internal sealed class OpticalTitle
    {
        public string Kind;
        public string Name;
        public long DurationTicks;
        public List<long> Chapters = new List<long>();
        public List<OpticalPart> Parts = new List<OpticalPart>();
        public int PlayItemCount;
        public int? DvdTitleNumber;
        public int? DvdTitleSet;
        public int? BluRayPlaylistNumber;
        public string NavigationStatus = "parsed";
        public string Id => DvdTitleNumber.HasValue ? "dvd:title:" + DvdTitleNumber.Value : BluRayPlaylistNumber.HasValue ? "bluray:playlist:" + BluRayPlaylistNumber.Value.ToString("D5") : Kind + ":navigation:" + Name;
        public Dictionary<int, string> Languages = new Dictionary<int, string>();
        private readonly HashSet<int> _conflictingLanguages = new HashSet<int>();
        public void AddLanguage(int id, string language)
        {
            if (string.IsNullOrWhiteSpace(language) || !Regex.IsMatch(language, "^[a-zA-Z]{2,3}$") || _conflictingLanguages.Contains(id)) return;
            language = language.ToLowerInvariant();
            if (Languages.TryGetValue(id, out var old) && old != language) { Languages.Remove(id); _conflictingLanguages.Add(id); }
            else Languages[id] = language;
        }
    }

    internal sealed class OpticalCatalog : IDisposable
    {
        private readonly DiscFileSystem _fs;
        private const int MaxNavigationBytes = 2 * 1024 * 1024;
        private const int MaxEntries = 4096;
        private OpticalCatalog(DiscFileSystem fs) { _fs = fs; }

        public static OpticalCatalog Open(Stream stream)
        {
            DiscFileSystem fs = null;
            try
            {
                fs = new UdfReader(stream);
                if (fs.DirectoryExists("VIDEO_TS") || fs.DirectoryExists("BDMV")) return new OpticalCatalog(fs);
                fs.Dispose(); fs = null;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is NotSupportedException || e is ArgumentException)
            { fs?.Dispose(); }
            stream.Position = 0;
            fs = new CDReader(stream, true);
            if (fs.DirectoryExists("VIDEO_TS") || fs.DirectoryExists("BDMV")) return new OpticalCatalog(fs);
            fs.Dispose();
            throw new InvalidDataException("No DVD-Video or Blu-ray directory in image.");
        }

        public List<OpticalTitle> Titles() => (_fs.DirectoryExists("BDMV") ? BluRayTitles() : DvdTitles()).ToList();
        public OpticalTitle MainTitle() => SelectMain(Titles());
        public static OpticalTitle SelectMain(IEnumerable<OpticalTitle> titles) => titles.Where(t => t.DurationTicks > 0 && t.Parts.Count > 0)
                .OrderByDescending(t => t.DurationTicks).ThenBy(t => t.Name, StringComparer.Ordinal).FirstOrDefault()
                ?? throw new InvalidDataException("No valid optical title found.");

        private byte[] Navigation(string path)
        {
            var length = _fs.GetFileLength(path);
            if (length <= 0 || length > MaxNavigationBytes) throw new InvalidDataException("Invalid optical navigation size.");
            var data = new byte[(int)length];
            using var stream = _fs.OpenFile(path, FileMode.Open, FileAccess.Read);
            var offset = 0;
            while (offset < data.Length)
            {
                var n = stream.Read(data, offset, data.Length - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
            return data;
        }

        private IEnumerable<OpticalTitle> BluRayTitles()
        {
            if (!_fs.DirectoryExists(@"BDMV\PLAYLIST") || !_fs.DirectoryExists(@"BDMV\STREAM")) yield break;
            var clips = _fs.GetFileSystemEntries(@"BDMV\STREAM").Where(p => Leaf(p).EndsWith(".m2ts", StringComparison.OrdinalIgnoreCase))
                .Take(MaxEntries).ToDictionary(p => Leaf(p).Substring(0, Leaf(p).Length - 5), StringComparer.OrdinalIgnoreCase);
            foreach (var path in _fs.GetFileSystemEntries(@"BDMV\PLAYLIST").Where(p => Leaf(p).EndsWith(".mpls", StringComparison.OrdinalIgnoreCase)).Take(MaxEntries))
            {
                OpticalTitle title = null;
                try
                {
                    var b = Navigation(path);
                    if (!Matches(b, 0, "MPLS")) continue;
                    var list = Position(U32(b, 8), b.Length);
                    var listLength = checked((int)U32(b, list));
                    if (listLength < 6 || listLength > b.Length - list - 4) continue;
                    var limit = list + 4 + listLength;
                    var count = U16(b, list + 6);
                    if (count == 0 || count > MaxEntries) continue;
                    var pos = list + 10;
                    var starts = new long[count]; var ins = new long[count]; var outs = new long[count];
                    long total = 0, longest = 0; string representative = null; int representativeItem = 0, representativeLength = 0;
                    for (var i = 0; i < count; i++)
                    {
                        var length = U16(b, pos); pos += 2;
                        if (length < 20 || pos + length > limit) throw new InvalidDataException("Bad play item.");
                        var clip = Encoding.ASCII.GetString(b, pos, 5);
                        if (!clips.TryGetValue(clip, out var media)) throw new InvalidDataException("Missing Blu-ray clip.");
                        var start = U32(b, pos + 12); var end = U32(b, pos + 16);
                        if (end <= start) throw new InvalidDataException("Invalid play item duration.");
                        starts[i] = total; ins[i] = start; outs[i] = end;
                        total = checked(total + end - start);
                        if (end - start > longest) { longest = end - start; representative = media; representativeItem = pos; representativeLength = length; }
                        pos += length;
                    }
                    // Probe the longest actual segment (TS timestamps may reset at seamless branches).
                    // Runtime and chapter positions are from the authored playlist, not a clip estimate.
                    title = new OpticalTitle { Kind = "blurayiso", Name = Leaf(path), DurationTicks = ClockTicks(total, 45000), PlayItemCount = count, BluRayPlaylistNumber = int.TryParse(Leaf(path).Substring(0, Leaf(path).Length - 5), out var playlist) ? playlist : (int?)null };
                    title.Parts.Add(new OpticalPart { Path = representative, Length = _fs.GetFileLength(representative) });
                    ReadBluRayLanguages(b, representativeItem, representativeLength, title);
                    var marks = U32(b, 12);
                    if (marks != 0)
                    {
                        var m = Position(marks, b.Length); var n = U16(b, m + 4); m += 6;
                        if (n > MaxEntries || m + n * 14 > b.Length) throw new InvalidDataException("Bad playlist marks.");
                        for (var i = 0; i < n; i++, m += 14)
                        {
                            var reference = U16(b, m + 2); var time = U32(b, m + 4);
                            if (b[m + 1] == 1 && reference < count && time >= ins[reference] && time < outs[reference])
                                title.Chapters.Add(ClockTicks(starts[reference] + time - ins[reference], 45000));
                        }
                    }
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException || e is OverflowException || e is IndexOutOfRangeException) { title = null; }
                if (title != null) yield return title;
            }
        }

        private sealed class DvdPgc
        {
            public OpticalTitle Full;
            public int[] Programs;
            public List<OpticalPart>[] Cells;
            public long[] CellStarts;
            public int CellForProgram(int program) => program >= 1 && program <= Programs.Length ? Programs[program - 1] : program == Programs.Length + 1 ? Cells.Length : throw new InvalidDataException("Invalid DVD program reference.");
        }
        private sealed class DvdReference
        {
            public int Number, Set, TitleInSet;
            public List<(int Pgc, int Program)> Chapters = new List<(int, int)>();
        }

        private List<DvdReference> ReadDvdGlobalTitles(string[] files)
        {
            var result = new List<DvdReference>();
            var vmgi = files.FirstOrDefault(p => string.Equals(Leaf(p), "VIDEO_TS.IFO", StringComparison.OrdinalIgnoreCase));
            if (vmgi == null) return result;
            try
            {
                var b = Navigation(vmgi); if (!Matches(b, 0, "DVDVIDEO-VMG")) return result;
                var table = Position((long)U32(b, 0xc4) * 2048, b.Length); var count = U16(b, table);
                if (count > 99 || table + 8 + count * 12 > b.Length) return result;
                for (var i = 0; i < count; i++)
                {
                    var o = table + 8 + i * 12;
                    if (b[o + 6] > 0 && b[o + 7] > 0) result.Add(new DvdReference { Number = i + 1, Set = b[o + 6], TitleInSet = b[o + 7] });
                }
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException || e is IndexOutOfRangeException) { }
            return result;
        }
        private static void ReadDvdReferences(byte[] b, DvdReference reference)
        {
            var table = Position((long)U32(b, 0xc8) * 2048, b.Length); var count = U16(b, table);
            if (count > 99 || reference.TitleInSet > count || table + 8 + 4 * count > b.Length) throw new InvalidDataException("Invalid DVD title table.");
            var end = Position(table + (long)U32(b, table+4), b.Length) + 1;
            var start = Position(table + (long)U32(b, table + 8 + (reference.TitleInSet - 1) * 4), b.Length);
            if (reference.TitleInSet != count) end = Position(table + (long)U32(b, table + 8 + reference.TitleInSet * 4), b.Length);
            if (end <= start || (end - start) % 4 != 0 || (end - start) / 4 > MaxEntries) throw new InvalidDataException("Invalid DVD chapter references.");
            for (var p = start; p < end; p += 4) reference.Chapters.Add((U16(b, p),U16(b,p+2)));
        }

        private IEnumerable<OpticalTitle> DvdTitles()
        {
            var files = _fs.GetFileSystemEntries("VIDEO_TS").Take(MaxEntries).ToArray();
            var refs = ReadDvdGlobalTitles(files);
            var all = new List<OpticalTitle>();
            foreach (var path in files.Where(p => Regex.IsMatch(Leaf(p), @"^VTS_\d{2}_0\.IFO$", RegexOptions.IgnoreCase)))
            {
                var pgcs = new Dictionary<int,DvdPgc>();
                var set = int.Parse(Leaf(path).Substring(4,2));
                var setRefs = refs.Where(r=>r.Set==set).ToList();
                try
                {
                    var prefix = Leaf(path).Substring(0,7);
                    var vobs = files.Where(p => Regex.IsMatch(Leaf(p), "^"+prefix+@"[1-9]\.VOB$", RegexOptions.IgnoreCase))
                        .OrderBy(p => p,StringComparer.OrdinalIgnoreCase).Select(p=>new OpticalPart {Path=p,Length=_fs.GetFileLength(p)}).ToArray();
                    if (vobs.Length==0) continue;
                    var b = Navigation(path); if (!Matches(b,0,"DVDVIDEO-VTS")) continue;
                    foreach (var r in setRefs) { try { ReadDvdReferences(b,r); } catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException || e is IndexOutOfRangeException) {r.Chapters.Clear();} }
                    var table = Position((long)U32(b,0xcc)*2048,b.Length); var count=U16(b,table);
                    if (count==0 || count>MaxEntries || table+8+count*8>b.Length) continue;
                    for (var k=0;k<count;k++)
                    {
                        try
                        {
                            var pgc=Position(table+(long)U32(b,table+8+k*8+4),b.Length); var duration=DvdTime(b,pgc+4);
                            var programs=b[pgc+2];var cells=b[pgc+3]; if(duration<=0 || cells==0 || programs==0) continue;
                            var map=pgc+U16(b,pgc+230);var cellTable=pgc+U16(b,pgc+232); if(map+programs>b.Length || cellTable+cells*24>b.Length) continue;
                            var title=new OpticalTitle {Kind="dvdiso",Name=Leaf(path)+":"+(k+1),DvdTitleSet=set,DurationTicks=duration,PlayItemCount=cells};
                            var data=new DvdPgc {Full=title,Programs=new int[programs],Cells=new List<OpticalPart>[cells],CellStarts=new long[cells+1]};
                            long elapsed=0;
                            for(var i=0;i<cells;i++)
                            {
                                var c=cellTable+i*24; data.CellStarts[i]=elapsed;data.Cells[i]=new List<OpticalPart>();
                                if(((b[c]>>4)&3)==1 && (b[c]>>6)!=1) continue;
                                var first=U32(b,c+8);var last=U32(b,c+20);if(last<first)throw new InvalidDataException("Invalid DVD cell range.");
                                AppendSlice(data.Cells[i],vobs,(long)first*2048,((long)last-first+1)*2048);
                                title.Parts.AddRange(data.Cells[i]);elapsed+=DvdTime(b,c+4);
                            }
                            data.CellStarts[cells]=elapsed;
                            for(var i=0;i<programs;i++) {var cell=b[map+i]-1;if(cell<0||cell>=cells||(i>0&&cell<=data.Programs[i-1])) throw new InvalidDataException("Bad DVD program map."); data.Programs[i]=cell;title.Chapters.Add(data.CellStarts[cell]);}
                            ReadDvdLanguages(b,pgc,title);pgcs.Add(k+1,data);
                        }
                        catch(Exception e) when(e is IOException||e is InvalidDataException||e is ArgumentException||e is OverflowException||e is IndexOutOfRangeException) { }
                    }
                    if (setRefs.Count==0 && refs.Count==0) all.AddRange(pgcs.Values.Select(p=>p.Full));
                    foreach(var r in setRefs)
                    {
                        var title = new OpticalTitle {Kind="dvdiso",Name="DVD title "+r.Number,DvdTitleNumber=r.Number,DvdTitleSet=set};
                        try
                        {
                            if(r.Chapters.Count==0) throw new InvalidDataException("DVD title navigation unavailable.");
                            int i=0;
                            while(i<r.Chapters.Count)
                            {
                                var first=r.Chapters[i]; int j=i+1;while(j<r.Chapters.Count&&r.Chapters[j].Pgc==first.Pgc&&r.Chapters[j].Program>=r.Chapters[j-1].Program)j++;
                                if(!pgcs.TryGetValue(first.Pgc,out var pgc))throw new InvalidDataException("DVD title references missing PGC.");
                                var lastProgram=r.Chapters[j-1].Program;
                                // A distinct title beginning later in the same PGC establishes that title's boundary.
                                int endProgram=setRefs.Where(x=>x.Number!=r.Number&&x.Chapters.Count>0)
                                    .Select(x=>x.Chapters[0]).Where(x=>x.Pgc==first.Pgc&&x.Program>lastProgram).Select(x=>x.Program)
                                    .DefaultIfEmpty(pgc.Programs.Length+1).Min();
                                var startCell=pgc.CellForProgram(first.Program);var endCell=pgc.CellForProgram(endProgram);
                                if(startCell>=endCell)throw new InvalidDataException("Empty DVD title range.");
                                for(var f=i;f<j;f++)title.Chapters.Add(title.DurationTicks+pgc.CellStarts[pgc.CellForProgram(r.Chapters[f].Program)]-pgc.CellStarts[startCell]);
                                for(var c=startCell;c<endCell;c++)title.Parts.AddRange(pgc.Cells[c]);
                                foreach(var lang in pgc.Full.Languages)title.AddLanguage(lang.Key,lang.Value);
                                title.DurationTicks+=startCell==0&&endCell==pgc.Cells.Length?pgc.Full.DurationTicks:pgc.CellStarts[endCell]-pgc.CellStarts[startCell];
                                title.PlayItemCount+=endCell-startCell;i=j;
                            }
                            if(title.DurationTicks<=0||title.Parts.Count==0)throw new InvalidDataException("Empty DVD title.");
                        }
                        catch(Exception e) when(e is IOException||e is InvalidDataException||e is ArgumentException||e is OverflowException||e is IndexOutOfRangeException)
                        {title.NavigationStatus="unsupported_navigation";title.Parts.Clear();title.Chapters.Clear();title.DurationTicks=0;}
                        all.Add(title);
                    }
                }
                catch(Exception e) when(e is IOException||e is InvalidDataException||e is ArgumentException||e is OverflowException||e is IndexOutOfRangeException) { }
            }
            // Preserve authored title identity even if its title set cannot be read; never invent media streams.
            foreach(var r in refs.Where(r=>!all.Any(t=>t.DvdTitleNumber==r.Number)))all.Add(new OpticalTitle{Kind="dvdiso",Name="DVD title "+r.Number,DvdTitleNumber=r.Number,DvdTitleSet=r.Set,NavigationStatus="unsupported_navigation"});
            return all;
        }

        private static void ReadBluRayLanguages(byte[] b, int item, int length, OpticalTitle title)
        {
            // MPLS primary stream-number table: match real MPEG-TS packet IDs, never infer language by track order.
            try
            {
                var end = item + length; var pos = item + 32;
                if (pos + 2 > end) return;
                if ((b[item + 10] & 0x10) != 0) { var angles = b[pos]; if (angles < 1) return; pos += 2 + (angles - 1) * 10; }
                if (pos + 16 > end) return;
                var len = U16(b, pos); pos += 2; if (pos + len > end || len < 14) return; end = pos + len;
                var count = b[pos + 2] + b[pos + 3] + b[pos + 4] + b[pos + 8];
                pos += 14;
                for (var i = 0; i < count; i++)
                {
                    if (pos >= end) return; var entry = b[pos++]; if (entry < 1 || pos + entry > end) return;
                    var pid = b[pos] == 1 && entry >= 3 ? U16(b, pos + 1) : -1; pos += entry;
                    if (pos >= end) return; var attr = b[pos++]; if (attr < 1 || pos + attr > end) return;
                    var coding = b[pos]; var langOffset = -1;
                    if (coding == 0x90 || coding == 0x91) langOffset = 1;
                    else if (coding == 0x92 || coding == 0x03 || coding == 0x04 || (coding >= 0x80 && coding <= 0x86) || coding == 0xa1 || coding == 0xa2) langOffset = 2;
                    if (pid >= 0 && langOffset >= 0 && langOffset + 3 <= attr) title.AddLanguage(pid, Encoding.ASCII.GetString(b, pos + langOffset, 3));
                    pos += attr;
                }
            }
            catch (IndexOutOfRangeException) { }
        }

        private static void ReadDvdLanguages(byte[] b, int pgc, OpticalTitle title)
        {
            if (b.Length < 0x316) return;
            var audioCount = Math.Min((int)b[0x203], 8);
            for (var i = 0; i < audioCount; i++)
            {
                var control = U16(b, pgc + 12 + i * 2); var a = 0x204 + i * 8;
                if ((control & 0x8000) == 0 || ((b[a] >> 2) & 3) != 1) continue;
                var format = b[a] >> 5; var stream = (control >> 8) & 7;
                var id = format == 0 ? 0x80 : format == 2 || format == 3 ? 0xc0 : format == 4 ? 0xa0 : format == 6 ? 0x88 : -1;
                if (id >= 0) { var language = Encoding.ASCII.GetString(b, a + 2, 2); title.AddLanguage(id + stream, language); if (id == 0xc0) title.AddLanguage(0x1c0 + stream, language); }
            }
            var subs = Math.Min((int)b[0x255], 32);
            for (var i = 0; i < subs; i++)
            {
                var control = U32(b, pgc + 28 + i * 4); var a = 0x256 + i * 6;
                if ((control & 0x80000000) == 0 || (b[a] & 3) != 1 || a + 4 > b.Length) continue;
                // Display modes can use distinct packets. Only add mapped PIDs; conflicts are removed.
                var language = Encoding.ASCII.GetString(b, a + 2, 2);
                for (var shift = 24; shift >= 0; shift -= 8) title.AddLanguage(0x20 + (int)((control >> shift) & 31), language);
            }
        }

        private static void AppendSlice(List<OpticalPart> parts, IEnumerable<OpticalPart> vobs, long offset, long length)
        {
            foreach (var file in vobs)
            {
                if (offset >= file.Length) { offset -= file.Length; continue; }
                var n = Math.Min(length, file.Length - offset);
                if (n > 0) parts.Add(new OpticalPart { Path = file.Path, Offset = offset, Length = n });
                length -= n; offset = 0;
                if (length == 0) return;
            }
            throw new InvalidDataException("DVD cell exceeds title VOB data.");
        }

        public Stream OpenTitle(OpticalTitle title) => new OpticalTitleStream(_fs, title.Parts);
        public void Dispose() => _fs.Dispose();
        private static string Leaf(string path) => Regex.Replace(path.Substring(path.LastIndexOf('\\') + 1), @";\d+$", string.Empty);
        private static bool Matches(byte[] b, int o, string text) => o >= 0 && o + text.Length <= b.Length && Encoding.ASCII.GetString(b, o, text.Length) == text;
        private static int U16(byte[] b, int o) => (b[o] << 8) | b[o + 1];
        private static uint U32(byte[] b, int o) => ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
        private static int Position(long value, int limit) => value >= 0 && value < limit ? (int)value : throw new InvalidDataException("Invalid optical offset.");
        private static long ClockTicks(long value, int rate) => checked(value * TimeSpan.TicksPerSecond / rate);
        private static int Bcd(byte value) { var high = value >> 4; var low = value & 15; if (high > 9 || low > 9) throw new InvalidDataException("Invalid DVD time."); return high * 10 + low; }
        private static long DvdTime(byte[] b, int o)
        {
            long ticks = TimeSpan.FromSeconds(Bcd(b[o]) * 3600 + Bcd(b[o + 1]) * 60 + Bcd(b[o + 2])).Ticks;
            var rate = b[o + 3] >> 6; var frames = Bcd((byte)(b[o + 3] & 63));
            return ticks + (rate == 1 ? ClockTicks(frames, 25) : rate == 3 ? ClockTicks(frames * 1001L, 30000) : 0);
        }
    }
}
