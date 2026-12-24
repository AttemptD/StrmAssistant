using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace StrmAssistant.Common.Optical
{
    // Ephemeral loopback-only HTTP range endpoint, readable solely through a random per-probe URL.
    // It exposes the chosen title to Emby's own ffprobe without mounting a disc or writing a huge temporary file.
    internal sealed class OpticalProbeServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop;
        private readonly Task _loop;
        private readonly Stream _data;
        private readonly string _path;
        public string Url { get; }
        public Exception SourceError { get; private set; }
        public OpticalProbeServer(Stream data, string extension, CancellationToken token)
        {
            _data = data; _path = "/" + Guid.NewGuid().ToString("N") + "/main." + extension;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start(4);
            Url = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + _path;
            _loop = Task.Run(RunAsync);
        }
        private async Task RunAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                    using var connection = client.GetStream();
                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    requestTimeout.CancelAfter(TimeSpan.FromSeconds(90));
                    await ServeAsync(connection, requestTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { if (_stop.IsCancellationRequested) return; }
                catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException) { if (_stop.IsCancellationRequested) return; }
            }
        }
        private static async Task WriteAsync(Stream stream, string value, CancellationToken token)
        { var bytes = Encoding.ASCII.GetBytes(value); await stream.WriteAsync(bytes, 0, bytes.Length, token).ConfigureAwait(false); }
        private async Task ServeAsync(Stream connection, CancellationToken token)
        {
            var header = new MemoryStream(); var single = new byte[1]; int terminator = 0;
            while (header.Length < 16 * 1024)
            {
                if (await connection.ReadAsync(single, 0, 1, token).ConfigureAwait(false) == 0) return;
                header.WriteByte(single[0]);
                terminator = terminator == 0 ? (single[0] == 13 ? 1 : 0) : terminator == 1 ? (single[0] == 10 ? 2 : 0) : terminator == 2 ? (single[0] == 13 ? 3 : 0) : (single[0] == 10 ? 4 : 0);
                if (terminator == 4) break;
            }
            if (terminator != 4) return;
            var lines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var request = lines[0].Split(' ');
            if (request.Length != 3 || (request[0] != "GET" && request[0] != "HEAD") || request[1] != _path)
            { await WriteAsync(connection, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token); return; }
            long start = 0, end = _data.Length - 1; bool partial = false;
            foreach (var line in lines)
            {
                if (!line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) continue;
                var value = line.Substring(6).Trim();
                if (partial || !value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || value.Contains(",")) { start = -1; break; }
                var parts = value.Substring(6).Split('-');
                if (parts.Length != 2) { start = -1; break; }
                if (parts[0].Length == 0)
                {
                    if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0) { start = -1; break; }
                    start = Math.Max(0, _data.Length - suffix);
                }
                else
                {
                    if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out start)) { start = -1; break; }
                    if (parts[1].Length > 0 && !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out end)) { start = -1; break; }
                    end = Math.Min(end, _data.Length - 1);
                }
                partial = true;
            }
            if (start < 0 || start > end || start >= _data.Length)
            { await WriteAsync(connection, $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{_data.Length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token); return; }
            var count = end - start + 1;
            var contentRange = partial ? $"Content-Range: bytes {start}-{end}/{_data.Length}\r\n" : string.Empty;
            var type = _path.EndsWith(".m2ts") ? "video/mp2t" : "video/mpeg";
            await WriteAsync(connection, $"HTTP/1.1 {(partial ? "206 Partial Content" : "200 OK")}\r\nContent-Length: {count}\r\n{contentRange}Content-Type: {type}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n", token).ConfigureAwait(false);
            if (request[0] == "HEAD") return;
            _data.Position = start;
            var buffer = new byte[64 * 1024];
            while (count > 0)
            {
                token.ThrowIfCancellationRequested();
                int n;
                try { n = _data.Read(buffer, 0, (int)Math.Min(buffer.Length, count)); }
                catch (Exception e) { SourceError = e; return; }
                if (n <= 0) { SourceError = new EndOfStreamException("Optical title ended early."); return; }
                await connection.WriteAsync(buffer, 0, n, token).ConfigureAwait(false); count -= n;
            }
        }
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel(); _listener.Stop();
            try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
            _stop.Dispose();
        }
    }
}
