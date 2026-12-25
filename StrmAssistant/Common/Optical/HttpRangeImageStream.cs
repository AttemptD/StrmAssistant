using System;
using System.IO;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;

namespace StrmAssistant.Common.Optical
{
    // ISO data is read by bounded, verified byte ranges. A server that ignores Range is not downloaded.
    internal sealed class IsoRangeException : IOException
    { internal IsoRangeException(string message) : base(message) { } }

    internal sealed class HttpRangeImageStream : Stream
    {
        private const int BlockSize = 256 * 1024;
        private const long MaximumBytes = 128L * 1024 * 1024;
        private readonly HttpClient _client;
        private readonly Uri _uri;
        private readonly CancellationToken _token;
        private readonly Dictionary<long, (byte[] Bytes, int Length)> _cache = new Dictionary<long, (byte[], int)>();
        private readonly LinkedList<long> _recent = new LinkedList<long>();
        private byte[] _block;
        private long _blockStart = -1;
        private int _blockLength;
        private long _length = -1, _position, _received;
        private string _etag;
        private DateTimeOffset? _lastModified;

        public HttpRangeImageStream(Uri uri, CancellationToken token)
        {
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) throw new NotSupportedException("Only HTTP(S) ISO URLs are supported.");
            // Userinfo should not be forwarded automatically across redirects.
            if (!string.IsNullOrEmpty(uri.UserInfo)) throw new NotSupportedException("ISO URL with embedded credentials is unsupported.");
            _uri = uri; _token = token;
            _client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5, AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromSeconds(20) };
            try { Fetch(0); } catch { _client.Dispose(); throw; }
        }
        private void Fetch(long start)
        {
            _token.ThrowIfCancellationRequested();
            if (_cache.TryGetValue(start, out var cached))
            {
                _recent.Remove(start); _recent.AddLast(start);
                _blockStart = start; _block = cached.Bytes; _blockLength = cached.Length; return;
            }
            var end = _length > 0 ? Math.Min(_length - 1, checked(start + BlockSize - 1)) : checked(start + BlockSize - 1);
            if (end < start || _received + end - start + 1 > MaximumBytes) throw new IsoRangeException("ISO range read budget exceeded (128 MiB).");
            using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
            request.Headers.Range = new RangeHeaderValue(start, end);
            if (_etag != null) request.Headers.TryAddWithoutValidation("If-Range", _etag);
            else if (_lastModified.HasValue) request.Headers.IfRange = new RangeConditionHeaderValue(_lastModified.Value);
            using var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead, _token);
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent || range?.From != start || !range.To.HasValue || !range.Length.HasValue ||
                range.Length.Value <= 0 || range.To.Value != Math.Min(end, range.Length.Value - 1) || range.To.Value < start ||
                (_length >= 0 && range.Length.Value != _length) || response.Content.Headers.ContentEncoding.Count != 0)
                throw new IsoRangeException("ISO server did not return a consistent HTTP 206 byte range.");
            var tag = response.Headers.ETag?.IsWeak == false ? response.Headers.ETag.ToString() : null;
            var modified = response.Content.Headers.LastModified;
            if ((_etag != null && _etag != tag) || (_lastModified.HasValue && _lastModified != modified)) throw new IsoRangeException("ISO changed during range probing.");
            _etag ??= tag; _lastModified ??= modified;
            _length = range.Length.Value;
            _blockLength = checked((int)(range.To.Value - start + 1));
            _block = new byte[_blockLength];
            using var input = response.Content.ReadAsStream(_token);
            int offset = 0;
            while (offset < _blockLength)
            {
                int n = input.ReadAsync(_block, offset, _blockLength - offset, _token).GetAwaiter().GetResult();
                if (n == 0) throw new IsoRangeException("Incomplete ISO byte range.");
                offset += n; _received += n;
            }
            _blockStart = start;
            _cache.Add(start, (_block, _blockLength)); _recent.AddLast(start);
            if (_recent.Count > 16) { _cache.Remove(_recent.First.Value); _recent.RemoveFirst(); }
        }
        // Hash a strong validator only; opaque HTTP metadata must not be exposed or logged.
        internal string SourceValidator
        {
            get
            {
                var value = _etag != null ? "etag:" + _etag : _lastModified.HasValue ? "modified:" + _lastModified.Value.ToUniversalTime().Ticks : null;
                if (value == null) return null;
                using var sha = System.Security.Cryptography.SHA256.Create();
                return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value)));
            }
        }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set { if (value < 0) throw new ArgumentOutOfRangeException(nameof(value)); _position = value; } }
        public override int Read(byte[] buffer, int offset, int count)
        {
            _token.ThrowIfCancellationRequested();
            if (count == 0 || _position >= Length) return 0;
            var from = _position / BlockSize * BlockSize;
            if (from != _blockStart) Fetch(from);
            var within = (int)(_position - _blockStart);
            var n = Math.Min(count, _blockLength - within);
            Buffer.BlockCopy(_block, within, buffer, offset, n); _position += n; return n;
        }
        public override long Seek(long offset, SeekOrigin origin) { Position = checked(offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length)); return Position; }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _client.Dispose(); base.Dispose(disposing); }
    }
}
