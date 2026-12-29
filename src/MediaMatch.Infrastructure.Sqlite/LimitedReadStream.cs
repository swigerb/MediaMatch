using MediaMatch.Infrastructure.Http;

namespace MediaMatch.Infrastructure.Sqlite;

/// <summary>
/// Stops reading once a stream, or optionally one line in it, is longer than allowed.
/// Does not own the inner stream.
/// </summary>
internal sealed class LimitedReadStream(
    Stream inner,
    string source,
    long maxBytes,
    long maxLineBytes = long.MaxValue) : Stream
{
    private long _bytesRead;
    private long _lineBytes;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _bytesRead;
        set => throw new NotSupportedException();
    }

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        Check(buffer[..read]);
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Check(buffer.Span[..read]);
        return read;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) =>
        throw new NotSupportedException();
    public override void SetLength(long value) =>
        throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    private void Check(ReadOnlySpan<byte> bytes)
    {
        _bytesRead += bytes.Length;
        if (_bytesRead > maxBytes)
            throw HttpResponseLimits.CreateException(source, maxBytes);

        // Read buffers are far smaller than a line may be, so only a line that spans reads can be too long.
        var lineEnd = bytes.LastIndexOf((byte)'\n');
        _lineBytes = lineEnd < 0
            ? _lineBytes + bytes.Length
            : bytes.Length - lineEnd - 1;
        if (_lineBytes > maxLineBytes)
            throw HttpResponseLimits.CreateException(source, maxLineBytes);
    }
}
