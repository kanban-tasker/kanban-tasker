using System.Security.Cryptography;
using KanbanTasker.Application.Feedback;
using SkiaSharp;

namespace KanbanTasker.Api.Feedback;

public sealed class SkiaFeedbackImageProcessor : IFeedbackImageProcessor
{
    private const int MaxDimension = 12_000;
    private const long MaxPixels = 40_000_000;

    public async Task<ProcessedFeedbackImage> ProcessAsync(
        Stream input,
        long maxEncodedBytes,
        CancellationToken cancellationToken = default)
    {
        await using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length <= 0 || buffer.Length > maxEncodedBytes)
        {
            throw Invalid("Screenshot bytes are empty or exceed the configured limit.");
        }

        var bytes = buffer.ToArray();
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw Invalid("Screenshot data is corrupt or unsupported.");
        var contentType = GetContentType(codec.EncodedFormat);
        if (codec.FrameInfo.Length > 1)
        {
            throw Invalid("Animated screenshots are not supported.");
        }

        var encodedWidth = codec.Info.Width;
        var encodedHeight = codec.Info.Height;
        ValidateDimensions(encodedWidth, encodedHeight);
        using var decoded = SKBitmap.Decode(codec) ?? throw Invalid("Screenshot data could not be decoded.");
        using var oriented = ApplyOrientation(decoded, codec.EncodedOrigin);
        ValidateDimensions(oriented.Width, oriented.Height);
        using var image = SKImage.FromBitmap(oriented);
        using var encoded = image.Encode(GetEncodedFormat(contentType), contentType == "image/png" ? 100 : 90)
            ?? throw Invalid("Screenshot could not be sanitized.");
        var sanitized = encoded.ToArray();
        if (sanitized.LongLength > maxEncodedBytes)
        {
            throw Invalid("Sanitized screenshot exceeds the configured limit.");
        }

        return new ProcessedFeedbackImage(
            sanitized,
            contentType,
            oriented.Width,
            oriented.Height,
            Convert.ToHexString(SHA256.HashData(sanitized)).ToLowerInvariant());
    }

    private static SKBitmap ApplyOrientation(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft)
        {
            return source.Copy();
        }

        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var target = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(target);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Translate(target.Width, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight:
                canvas.Translate(target.Width, target.Height); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Translate(0, target.Height); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop:
                canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(target.Width, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(target.Width, target.Height); canvas.RotateDegrees(-90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, target.Height); canvas.RotateDegrees(-90); break;
        }
        canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        canvas.Flush();
        return target;
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || (long)width * height > MaxPixels)
        {
            throw Invalid("Screenshot dimensions exceed the safe decoding limit.");
        }
    }

    private static string GetContentType(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Png => "image/png",
        SKEncodedImageFormat.Jpeg => "image/jpeg",
        SKEncodedImageFormat.Webp => "image/webp",
        _ => throw Invalid("Only PNG, JPG, and WebP screenshots are supported.")
    };

    private static SKEncodedImageFormat GetEncodedFormat(string contentType) => contentType switch
    {
        "image/png" => SKEncodedImageFormat.Png,
        "image/jpeg" => SKEncodedImageFormat.Jpeg,
        "image/webp" => SKEncodedImageFormat.Webp,
        _ => throw Invalid("Unsupported screenshot format.")
    };

    private static FeedbackSubmissionException Invalid(string message) =>
        new("invalid_feedback_image", message);
}
