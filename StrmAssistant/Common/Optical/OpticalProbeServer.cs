using System;
using System.Globalization;
using System.Collections.Generic;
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
        private readonly long _length;
        private readonly SemaphoreSlim _readGate = new SemaphoreSlim(1, 1);
        private Exception _sourceError;
        private long _requestCount, _bytesSent;
        public string Url { get; }
        public Exception SourceError => Volatile.Read(ref _sourceError);
        public long RequestCount => Interlocked.Read(ref _requestCount);
        public long BytesSent => Interlocked.Read(ref _bytesSent);
        public OpticalProbeServer(Stream data, string extension, CancellationToken token)
        {
            _data = data; _length = data.Length; _path = "/" + Guid.NewGuid().ToString("N") + "/main." + extension;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start(8);
            Url = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + _path;
            _loop = Task.Run(RunAsync);
        }
        private async Task RunAsync()
        {
            // ffprobe may open a second HTTP connection to seek before closing the first.
            // Never wait for a blocked socket write before accepting another range request.
            using var slots = new SemaphoreSlim(8, 8);
            var active = new List<Task>();
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    await slots.WaitAsync(_stop.Token).ConfigureAwait(false);
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
                    catch { slots.Release(); throw; }
                    active.RemoveAll(t => t.IsCompletedSuccessfully);
                    active.Add(Task.Run(async () =>
                    {
                        try
                        {
                            using (client)
                            using (var connection = client.GetStream())
                            using (var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                            {
                                requestTimeout.CancelAfter(TimeSpan.FromSeconds(90));
                                await ServeAsync(connection, requestTimeout.Token).ConfigureAwait(false);
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException) { }
                        finally { slots.Release(); }
                    }));
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception e) when (_stop.IsCancellationRequested && (e is SocketException || e is ObjectDisposedException)) { }
            finally { await Task.WhenAll(active).ConfigureAwait(false); }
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
            Interlocked.Increment(ref _requestCount);
            long start = 0, end = _length - 1; bool partial = false;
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
                    start = Math.Max(0, _length - suffix);
                }
                else
                {
                    if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out start)) { start = -1; break; }
                    if (parts[1].Length > 0 && !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out end)) { start = -1; break; }
                    end = Math.Min(end, _length - 1);
                }
                partial = true;
            }
            if (start < 0 || start > end || start >= _length)
            { await WriteAsync(connection, $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{_length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token); return; }
            var count = end - start + 1;
            var contentRange = partial ? $"Content-Range: bytes {start}-{end}/{_length}\r\n" : string.Empty;
            var type = _path.EndsWith(".m2ts") ? "video/mp2t" : "video/mpeg";
            await WriteAsync(connection, $"HTTP/1.1 {(partial ? "206 Partial Content" : "200 OK")}\r\nContent-Length: {count}\r\n{contentRange}Content-Type: {type}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n", token).ConfigureAwait(false);
            if (request[0] == "HEAD") return;
            var position = start;
            var buffer = new byte[64 * 1024];
            while (count > 0)
            {
                token.ThrowIfCancellationRequested();
                int n;
                // DiscUtils and the source stream have mutable seek positions. Lock only the
                // seek/read, never the socket write, so independent clients cannot corrupt data.
                await _readGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (SourceError != null) return;
                    _data.Position = position;
                    n = _data.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
                    if (n <= 0) throw new EndOfStreamException("Optical title ended early.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { Interlocked.CompareExchange(ref _sourceError, e, null); return; }
                finally { _readGate.Release(); }
                await connection.WriteAsync(buffer, 0, n, token).ConfigureAwait(false);
                Interlocked.Add(ref _bytesSent, n);
                position += n; count -= n;
            }
        }
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel(); _listener.Stop();
            try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
            _readGate.Dispose(); _stop.Dispose();
        }
    }
}
