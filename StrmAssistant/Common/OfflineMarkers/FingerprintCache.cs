using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace StrmAssistant.Common.OfflineMarkers
{
    // Only computed spectral bits, never source paths, URLs or decoded sound.
    // Remote targets without an authenticated content validator are not cached.
    internal sealed class FingerprintCache
    {
        private const int Version=2,MaxFrames=480*Fingerprint.FramesPerSecond;
        private const long MaxBytes=256L*1024*1024;
        private readonly string _dir;
        public FingerprintCache(string directory){_dir=directory;}
        public static string Key(string itemStamp,string targetStamp,int headSeconds,int tailSeconds)
            =>System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Version}|{itemStamp}|{targetStamp}|{headSeconds}|{tailSeconds}")));
        private string FilePath(long id)=>Path.Combine(_dir,id.ToString(System.Globalization.CultureInfo.InvariantCulture)+".fp");
        public bool TryRead(long id,string key,out Fingerprint.Frame[] head,out Fingerprint.Frame[] tail)
        {
            head=null;tail=null;
            try
            {
                var file=FilePath(id);
                if(!File.Exists(file))return false;
                var info=new FileInfo(file);
                if(info.Length<36||info.Length>2*MaxFrames*9+256)return false;
                var bytes=File.ReadAllBytes(file);
                if(bytes.Length<36||bytes.Length>2*MaxFrames*9+256)return false;
                var size=bytes.Length-32;
                if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes.AsSpan(0,size)),bytes.AsSpan(size)))return false;
                using var f=new MemoryStream(bytes,0,size,false);
                using var r=new BinaryReader(f,Encoding.UTF8);
                if(r.ReadInt32()!=Version || r.ReadString()!=key)return false;
                head=ReadFrames(r);tail=ReadFrames(r);
                if(f.Position!=f.Length){head=null;tail=null;return false;}
                return true;
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
            {head=null;tail=null;return false;}
        }
        private static Fingerprint.Frame[] ReadFrames(BinaryReader r)
        {
            int count=r.ReadInt32();
            if(count<0 || count>MaxFrames)throw new IOException("Invalid fingerprint count.");
            var f=new Fingerprint.Frame[count];
            for(int i=0;i<count;i++)f[i]=new Fingerprint.Frame(r.ReadUInt64(),r.ReadBoolean());
            return f;
        }
        public void Write(long id,string key,Fingerprint.Frame[] head,Fingerprint.Frame[] tail)
        {
            if(head.Length>MaxFrames||tail.Length>MaxFrames)return;
            string file=FilePath(id),tmp=file+".tmp";
            try
            {
                Directory.CreateDirectory(_dir);
                using(var buffer=new MemoryStream())
                {
                    using(var w=new BinaryWriter(buffer,Encoding.UTF8,true))
                    {w.Write(Version);w.Write(key);WriteFrames(w,head);WriteFrames(w,tail);w.Flush();}
                    byte[] content=buffer.ToArray();
                    using var f=File.Create(tmp);
                    f.Write(content,0,content.Length);
                    var checksum=SHA256.HashData(content);
                    f.Write(checksum,0,checksum.Length);f.Flush(true);
                }
                File.Move(tmp,file,true);
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException){try{File.Delete(tmp);}catch{}}
        }
        private static void WriteFrames(BinaryWriter w,Fingerprint.Frame[] frames)
        {
            w.Write(frames.Length);
            foreach(var f in frames){w.Write(f.Bits);w.Write(f.Valid);}
        }
        public void Trim()
        {
            try
            {
                if(!Directory.Exists(_dir))return;
                var files=new DirectoryInfo(_dir).EnumerateFiles("*.fp").OrderBy(f=>f.LastWriteTimeUtc).ToList();
                long bytes=files.Sum(f=>f.Length);
                foreach(var f in files){if(bytes<=MaxBytes)break;long size=f.Length;f.Delete();bytes-=size;}
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException){}
        }
    }
}
