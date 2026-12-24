using DiscUtils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StrmAssistant.Common.Optical
{
    // Maps virtual title positions to read-only slices of authored disc files.
    internal sealed class OpticalTitleStream : Stream
    {
        private readonly DiscFileSystem _fs;
        private readonly IReadOnlyList<OpticalPart> _parts;
        private readonly long[] _ends;
        private Stream _current;
        private int _currentPart = -1;
        private long _position;
        public OpticalTitleStream(DiscFileSystem fs, IReadOnlyList<OpticalPart> parts)
        {
            _fs = fs; _parts = parts; _ends = new long[parts.Count];
            long length = 0;
            for (var i = 0; i < parts.Count; i++) _ends[i] = length = checked(length + parts[i].Length);
        }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _ends.Last();
        public override long Position { get => _position; set { if (value < 0) throw new ArgumentOutOfRangeException(nameof(value)); _position = value; } }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0 || _position >= Length) return 0;
            var i = Array.BinarySearch(_ends, _position + 1); if (i < 0) i = ~i;
            var part = _parts[i]; var within = _position - (i == 0 ? 0 : _ends[i - 1]);
            if (_currentPart != i) { _current?.Dispose(); _current = _fs.OpenFile(part.Path, FileMode.Open, FileAccess.Read); _currentPart = i; }
            _current.Position = part.Offset + within;
            var n = _current.Read(buffer, offset, (int)Math.Min(count, part.Length - within));
            if (n <= 0) throw new EndOfStreamException("Optical extent ended unexpectedly.");
            _position += n; return n;
        }
        public override long Seek(long offset, SeekOrigin origin) { Position = checked(offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length)); return Position; }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _current?.Dispose(); base.Dispose(disposing); }
    }
}
