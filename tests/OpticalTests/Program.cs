using DiscUtils.Iso9660;
using StrmAssistant.Common.Optical;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

int passed = 0;
void Check(bool good, string name) { if (!good) throw new Exception("Failed: " + name); Console.WriteLine("PASS: " + name); passed++; }
static void U16(byte[] b, int p, ushort n) => BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(p), n);
static void U32(byte[] b, int p, uint n) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(p), n);
static void Text(byte[] b, int p, string s) => Encoding.ASCII.GetBytes(s).CopyTo(b, p);
static byte[] DvdIfo(byte seconds, uint last,bool ptt=false)
{
    var b = new byte[ptt?6144:4096]; Text(b, 0, "DVDVIDEO-VTS"); U32(b, 0xcc, 1);
    var table = 2048; U16(b, table, 1); U32(b, table + 12, 16);
    var p = table + 16; b[p + 2] = 2; b[p + 3] = 2; b[p + 6] = seconds; b[p + 7] = 0xc0;
    U16(b, p + 230, 236); U16(b, p + 232, 238); b[p + 236] = 1; b[p + 237] = 2;
    int c = p + 238; b[c + 6] = 0x03; b[c + 7] = 0xc0; U32(b, c + 8, 0); U32(b, c + 20, 0);
    c += 24; b[c + 6] = 0x03; b[c + 7] = 0xc0; U32(b, c + 8, 1); U32(b, c + 20, last);
    b[0x203] = 1; b[0x204] = 4; Text(b, 0x206, "en"); U16(b, p + 12, 0x8000);
    if(ptt){U32(b,0xc8,2);U16(b,4096,1);U32(b,4100,19);U32(b,4104,12);U16(b,4108,1);U16(b,4110,1);U16(b,4112,1);U16(b,4114,2);}
    return b;
}
static byte[] Vmgi()
{
    var b=new byte[4096];Text(b,0,"DVDVIDEO-VMG");U32(b,0xc4,1);U16(b,2048,2);U32(b,2052,31);
    b[2062]=1;b[2063]=1;b[2074]=2;b[2075]=1;return b;
}
static byte[] Mpls(string clip, int duration, bool bad = false)
{
    var b = new byte[180]; Text(b, 0, "MPLS0200"); U32(b, 8, 40); U32(b, 12, 120);
    U32(b, 40, 70); U16(b, 46, 1); U16(b, 50, 60);
    int p = 52; Text(b, p, clip); Text(b, p + 5, "M2TS"); b[p + 10] = 1; U32(b, p + 12, 90000); U32(b,p + 16, (uint)(90000 + duration * 45000));
    // STN: one primary audio stream, packet ID 0x1102, language English.
    U16(b, p+32, 26); b[p+37]=1; int a=p+48; b[a++]=3; b[a++]=1; U16(b,a,0x1102); a+=2; b[a++]=5;b[a++]=0x81;b[a++]=0x31;Text(b,a,"eng");
    U32(b,120,30);U16(b,124,2); b[127]=1;U32(b,130,90000);b[141]=1;U32(b,144,225000);
    if (bad) U32(b, 8, uint.MaxValue);
    return b;
}
static Stream Iso(Action<CDBuilder> add)
{
    var builder = new CDBuilder { UseJoliet = true, VolumeIdentifier = "OPTICAL_TEST" }; add(builder); return builder.Build();
}
using (var disc = Iso(b => {
    b.AddFile(@"VIDEO_TS\VTS_01_0.IFO", DvdIfo(0x04, 1)); b.AddFile(@"VIDEO_TS\VTS_01_1.VOB", new byte[4096]);
    b.AddFile(@"VIDEO_TS\VTS_02_0.IFO", DvdIfo(0x06, 2)); b.AddFile(@"VIDEO_TS\VTS_02_1.VOB", Enumerable.Repeat((byte)17,2048).ToArray());
    b.AddFile(@"VIDEO_TS\VTS_02_2.VOB", Enumerable.Repeat((byte)34,4096).ToArray());
}))
using (var catalog = OpticalCatalog.Open(disc))
{
    var title = catalog.MainTitle(); Check(title.Kind == "dvdiso" && title.Name.StartsWith("VTS_02") && title.DurationTicks == TimeSpan.FromSeconds(6).Ticks, "DVD longest authored PGC, ISO9660 fallback");
    Check(title.Chapters.SequenceEqual(new[]{0L,TimeSpan.FromSeconds(3).Ticks}) && title.Languages[0x80] == "en", "DVD chapters and explicit audio packet language");
    using var media = catalog.OpenTitle(title); Check(media.Length == 6144, "DVD cell slices span separate VOB files");
    media.Position = 2047; var first = media.ReadByte(); var second = media.ReadByte(); Check(first == 17 && second == 34 && media.Seek(-1, SeekOrigin.End) == 6143 && media.ReadByte() == 34, "DVD virtual title seeks across VOB seam");
    await using var endpoint = new OpticalProbeServer(media, "vob", CancellationToken.None);
    using var c = new HttpClient(); using var req = new HttpRequestMessage(HttpMethod.Get, endpoint.Url); req.Headers.Range = new RangeHeaderValue(2047, 2050);
    using var resp = await c.SendAsync(req); Check(resp.StatusCode == HttpStatusCode.PartialContent && (await resp.Content.ReadAsByteArrayAsync()).SequenceEqual(new byte[]{17,34,34,34}), "Loopback exact partial range");
    using var head = await c.SendAsync(new HttpRequestMessage(HttpMethod.Head,endpoint.Url)); Check(head.Content.Headers.ContentLength == 6144, "Loopback HEAD length");
    using var denied = await c.GetAsync(new Uri(new Uri(endpoint.Url), "/wrong")); Check(denied.StatusCode == HttpStatusCode.NotFound, "Loopback rejects unknown path");
    using var rangeImage = new HttpRangeImageStream(new Uri(endpoint.Url), CancellationToken.None); rangeImage.Position = 2048; Check(rangeImage.ReadByte() == 34 && rangeImage.Length == 6144, "HTTP ISO reader verifies and reads 206 range");
}
// ffprobe can seek using another HTTP connection before releasing an open-ended read.
// A stalled reader must not block another range; shared seekable source must remain correct.
var largeBytes = new byte[32 * 1024 * 1024];
for (int i = 0; i < largeBytes.Length; i += 4096) largeBytes[i] = (byte)(i / 4096 % 251);
using (var media = new MemoryStream(largeBytes, writable: false))
await using (var endpoint = new OpticalProbeServer(media, "m2ts", CancellationToken.None))
{
    var url = new Uri(endpoint.Url);
    using var stall = new TcpClient { ReceiveBufferSize = 4096 };
    await stall.ConnectAsync(url.Host, url.Port);
    var stream = stall.GetStream();
    await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {url.PathAndQuery} HTTP/1.1\r\nHost: {url.Authority}\r\nRange: bytes=0-\r\n\r\n"));
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    var header = new byte[1024];
    Check(await stream.ReadAsync(header, deadline.Token) > 0, "large open-ended probe begins streaming");
    using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
    async Task<bool> ReadAtAsync(int offset)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint.Url);
        req.Headers.Range = new RangeHeaderValue(offset, offset + 4095);
        using var resp = await client.SendAsync(req, deadline.Token);
        var bytes = await resp.Content.ReadAsByteArrayAsync(deadline.Token);
        return resp.StatusCode == HttpStatusCode.PartialContent && bytes.SequenceEqual(largeBytes.Skip(offset).Take(4096));
    }
    var seeks = await Task.WhenAll(ReadAtAsync(16 * 1024 * 1024), ReadAtAsync(24 * 1024 * 1024));
    Check(seeks.All(x=>x), "a stalled open-ended read cannot block independent concurrent ffprobe seeks");
    Check(endpoint.SourceError == null, "client abandonment is not a source read failure");
}
using (var disc=Iso(b=>{
    b.AddFile(@"VIDEO_TS\VIDEO_TS.IFO",Vmgi());b.AddFile(@"VIDEO_TS\VTS_01_0.IFO",DvdIfo(0x04,1,true));b.AddFile(@"VIDEO_TS\VTS_01_1.VOB",new byte[4096]);
    b.AddFile(@"VIDEO_TS\VTS_02_0.IFO",DvdIfo(0x06,1,true));b.AddFile(@"VIDEO_TS\VTS_02_1.VOB",new byte[4096]);
}))
using(var catalog=OpticalCatalog.Open(disc))
{
    var titles=catalog.Titles();Check(titles.Count==2 && titles.Select(t=>t.DvdTitleNumber).SequenceEqual(new int?[]{1,2}) && OpticalCatalog.SelectMain(titles).Id=="dvd:title:2","DVD authored title numbers remain independent of title-set streams");
}
using (var disc = Iso(b => {
    b.AddFile(@"BDMV\PLAYLIST\00000.mpls", Mpls("00000",5)); b.AddFile(@"BDMV\PLAYLIST\00001.mpls", Mpls("00001",12)); b.AddFile(@"BDMV\PLAYLIST\00002.mpls", Mpls("00000",100,true));
    b.AddFile(@"BDMV\STREAM\00000.m2ts",new byte[2048]); b.AddFile(@"BDMV\STREAM\00001.m2ts",new byte[4096]);
}))
using (var catalog = OpticalCatalog.Open(disc))
{
    var titles=catalog.Titles(); Check(titles.Count==2 && titles.All(t=>t.BluRayPlaylistNumber.HasValue),"Blu-ray preserves both valid playlist identifiers");
    var title = catalog.MainTitle(); Check(title.Kind == "blurayiso" && title.Name == "00001.mpls" && title.DurationTicks == TimeSpan.FromSeconds(12).Ticks, "Blu-ray longest authored playlist; malformed playlist excluded");
    Check(title.Chapters.SequenceEqual(new[]{0L,TimeSpan.FromSeconds(3).Ticks}) && title.Languages[0x1102] == "eng", "Blu-ray chapter timeline and PID-keyed language");
    using var media = catalog.OpenTitle(title); Check(media.Length == 4096,"Blu-ray representative clip length");
}
using (var disc = Iso(b=>b.AddFile("NOT_A_DISC.TXT",new byte[1])))
{
    try { using var c = OpticalCatalog.Open(disc); throw new Exception("Non-disc accepted"); } catch (InvalidDataException) { Check(true,"Non-disc ISO rejected"); }
}
var refusing = new TcpListener(IPAddress.Loopback,0); refusing.Start();
try
{
    var serve = Task.Run(async () => {
        using var peer = await refusing.AcceptTcpClientAsync(); using var network = peer.GetStream();
        var bytes = new byte[4096]; _ = await network.ReadAsync(bytes);
        await network.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1000000000\r\nConnection: close\r\n\r\n"));
    });
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    try { using var noRange = new HttpRangeImageStream(new Uri($"http://127.0.0.1:{((IPEndPoint)refusing.LocalEndpoint).Port}/disc.iso"),cancellation.Token); throw new Exception("Ignored Range accepted"); }
    catch (IsoRangeException) { Check(true,"HTTP 200 instead of 206 rejected without downloading body"); }
    await serve;
}
finally { refusing.Stop(); }
Console.WriteLine($"{passed} optical checks passed.");
