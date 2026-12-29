namespace KanbanTasker.Application.Workspaces;

/// <summary>Stops ZIP generation before a temporary package can exceed the approved limit.</summary>
public sealed class ExportPackageWriteStream(Stream inner, long maximumBytes) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set { RequireLength(value); inner.Position = value; } }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin)
    {
        var position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(inner.Position + offset),
            SeekOrigin.End => checked(inner.Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        RequireLength(position);
        return inner.Seek(offset, origin);
    }

    public override void SetLength(long value)
    {
        RequireLength(value);
        inner.SetLength(value);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        RequireLength(checked(inner.Position + count));
        inner.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        RequireLength(checked(inner.Position + buffer.Length));
        inner.Write(buffer);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        RequireLength(checked(inner.Position + buffer.Length));
        return inner.WriteAsync(buffer, cancellationToken);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void RequireLength(long length)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (length > maximumBytes) throw new WorkspaceExportSizeLimitException();
    }
}
