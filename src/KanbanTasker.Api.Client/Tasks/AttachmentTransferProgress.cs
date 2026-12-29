namespace KanbanTasker.Api.Client;

public sealed record AttachmentTransferProgress(
    string Phase,
    long BytesTransferred,
    long TotalBytes,
    int Percent)
{
    public const string Preparing = "preparing";
    public const string Uploading = "uploading";
    public const string Verifying = "verifying";
    public const string Complete = "complete";

    public static AttachmentTransferProgress ForUpload(long bytesTransferred, long totalBytes)
    {
        var percent = totalBytes <= 0
            ? 0
            : Math.Min(99, (int)Math.Round(bytesTransferred * 100d / totalBytes));
        return new AttachmentTransferProgress(Uploading, bytesTransferred, totalBytes, percent);
    }

    public static AttachmentTransferProgress ForPhase(string phase, long totalBytes, int percent) =>
        new(phase, totalBytes <= 0 ? 0 : totalBytes, totalBytes, Math.Max(0, Math.Min(100, percent)));
}
