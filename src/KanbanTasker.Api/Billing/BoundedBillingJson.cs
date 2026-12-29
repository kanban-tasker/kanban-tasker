using System.Text.Json;

namespace KanbanTasker.Api.Billing;

internal static class BoundedBillingJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { MaxDepth = 32 };

    public static byte[] Serialize<T>(T value, int maximumBytes)
    {
        if (value is null) throw new JsonException("A cached Billing value is required.");
        using var stream = new BoundedStream(maximumBytes);
        JsonSerializer.Serialize(stream, value, Options);
        return stream.ToArray();
    }

    public static T Deserialize<T>(byte[] value, int maximumBytes)
    {
        if (value.Length == 0 || value.Length > maximumBytes) throw new JsonException("The cached Billing value exceeds its bound.");
        return JsonSerializer.Deserialize<T>(value, Options) ?? throw new JsonException("A cached Billing value is required.");
    }

    private sealed class BoundedStream(int maximumBytes) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            Check(1);
            base.WriteByte(value);
        }

        private void Check(int length)
        {
            if (Position + length > maximumBytes) throw new JsonException("The cached Billing value exceeds its bound.");
        }
    }
}
