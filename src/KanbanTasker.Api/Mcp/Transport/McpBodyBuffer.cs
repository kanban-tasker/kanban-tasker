using System.Buffers;

namespace KanbanTasker.Api.Mcp.Transport;

internal static class McpBodyBuffer
{
    public static async Task<bool> CopyAsync(
        Stream source,
        Stream destination,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            while (true)
            {
                var count = await source.ReadAsync(buffer.AsMemory(0, 4096), cancellationToken);
                if (count == 0)
                {
                    return true;
                }

                if (destination.Length + count > maximumBytes)
                {
                    return false;
                }

                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
