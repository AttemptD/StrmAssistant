using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StrmAssistant.Common.OfflineMarkers
{
    internal static class AudioWindowReader
    {
        public static async Task<Fingerprint.Frame[]> ReadAsync(IFfmpegConfiguration config,string source,double start,int seconds,CancellationToken token, Action<int> decodedSeconds = null)
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(120));
            var ct=limit.Token;
            var procInfo=new ProcessStartInfo(config.EncoderPath){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
            var remote=Uri.TryCreate(source,UriKind.Absolute,out var uri) && (uri.Scheme=="http" || uri.Scheme=="https");
            foreach(var arg in new[]{"-nostdin","-hide_banner","-v","error","-threads","1","-protocol_whitelist",remote?"http,https,tcp,tls,crypto":"file",
                "-rw_timeout","15000000","-ss",start.ToString("0.000",CultureInfo.InvariantCulture),"-i",source,
                "-t",seconds.ToString(CultureInfo.InvariantCulture),"-map","0:a:0","-vn","-sn","-dn","-ac","1","-ar",Fingerprint.SampleRate.ToString(CultureInfo.InvariantCulture),"-f","s16le","pipe:1"})
                procInfo.ArgumentList.Add(arg);
            foreach(var v in config.EnvironmentVariables ?? Array.Empty<EnvironmentVariableSetting>())
                if(!string.IsNullOrEmpty(v.VariableName))procInfo.Environment[v.VariableName]=v.Value;
            using var proc=Process.Start(procInfo) ?? throw new IOException("Unable to start audio extraction.");
            try
            {
                // Never forward decoder logs (they may include a signed STRM URL).
                var stderr=proc.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
                int max=seconds*Fingerprint.SampleRate*2+Fingerprint.SamplesPerFrame*2;
                using var memory=new MemoryStream(Math.Min(max,1024*1024));
                var buffer=new byte[32768];
                while(true)
                {
                    int n=await proc.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(),ct).ConfigureAwait(false);
                    if(n==0)break;
                    if(memory.Length+n>max)throw new IOException("Audio window exceeded expected size.");
                    memory.Write(buffer,0,n);
                    decodedSeconds?.Invoke((int)(memory.Length/(Fingerprint.SampleRate*2L)));
                }
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                if(proc.ExitCode!=0)throw new IOException("FFmpeg audio extraction failed.");
                return Fingerprint.FromPcm(memory.ToArray(),ct);
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested)
            {
                throw new TimeoutException("Audio window exceeded 120-second budget.");
            }
            finally
            {
                try { if(!proc.HasExited) {proc.Kill(true);await proc.WaitForExitAsync().ConfigureAwait(false);} }
                catch(InvalidOperationException) { }
                catch(System.ComponentModel.Win32Exception) { }
            }
        }
    }
}
