namespace ZR.AiMcp
{
    /// <summary>限制从不可信 MCP 响应读取的字节数。</summary>
    internal sealed class McpBoundedStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _limit;
        private long _read;

        public McpBoundedStream(Stream inner, long limit)
        {
            _inner = inner;
            _limit = limit;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, (int)Math.Min(count, Math.Max(0, _limit - _read) + 1));
            Count(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var length = (int)Math.Min(buffer.Length, Math.Max(0, _limit - _read) + 1);
            var read = await _inner.ReadAsync(buffer[..length], cancellationToken).ConfigureAwait(false);
            Count(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Count(int read)
        {
            _read += read;
            if (_read > _limit)
                throw new McpException("MCP 响应超过大小限制", "MCP 服务返回内容过大。", "response_too_large");
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
