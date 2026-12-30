using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private static void VerifyAttachmentTarget(AttachmentOperationContext owner, TaskAttachmentDto attachment)
    {
        owner.Verify();
        if (attachment.TaskId != owner.TaskId ||
            attachment.WorkspaceId > 0 && attachment.WorkspaceId != owner.WorkspaceId)
            throw new OperationCanceledException("The attachment does not belong to this task.");
    }

    private async Task RemoveOwnedAttachmentAsync(TaskAttachmentDto attachment)
    {
        AttachmentOperationContext? owner = null;
        var id = attachment.Id;
        var path = attachment.StoragePath;
        var name = attachment.FileName;
        try
        {
            owner = CaptureAttachmentOwner();
            if (id > 0)
            {
                VerifyAttachmentTarget(owner, attachment);
                if (owner.CloudSession is not null)
                {
                    await owner.CloudSession.DeleteOwnedAttachmentAsync(owner.WorkspaceId, owner.TaskId, id,
                        CancellationToken.None, owner.Account!);
                }
                else
                {
                    var result = await Task.Run(() =>
                    {
                        owner.Verify();
                        return owner.LocalTasks!.DeleteAttachment(id);
                    });
                    if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? "Attachment could not be removed.");
                    // Metadata must acknowledge deletion before a file owned by this app can be removed.
                    if (IsOwnedAttachmentCopy(owner.TaskFolder, path)) TryDeleteFile(path);
                }
            }

            owner.Publish(() =>
            {
                RemoveAttachmentDisplayItem(attachment);
                AttachmentStatus = id > 0 ? $"Removed {name}." : $"Removed pending attachment {name}.";
                OnPropertyChanged(nameof(HasTaskAttachments));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (owner?.IsCurrent() == true) AttachmentStatus = $"Could not remove {name}. {exception.Message}";
        }
    }

    private static bool IsOwnedAttachmentCopy(string taskFolder, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        var folder = Path.GetFullPath(Path.Combine(taskFolder, "Attachments"));
        var fullPath = Path.GetFullPath(path);
        var fileName = Path.GetFileName(fullPath);
        return string.Equals(Path.GetDirectoryName(fullPath), folder, StringComparison.OrdinalIgnoreCase) &&
            fileName.Length > 33 && fileName[32] == '_' && Guid.TryParseExact(fileName[..32], "N", out _) &&
            !HasReparseAncestor(folder) &&
            (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) == 0;
    }

    private static bool HasReparseAncestor(string directory)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    private async Task DownloadOwnedAttachmentAsync(TaskAttachmentDto attachment, Action<string> open)
    {
        AttachmentOperationContext? owner = null;
        var id = attachment.Id;
        var name = attachment.FileName;
        string? tempPath = null;
        var opened = false;
        try
        {
            owner = CaptureAttachmentOwner();
            VerifyAttachmentTarget(owner, attachment);
            if (owner.CloudSession is null || id <= 0)
                throw new InvalidOperationException("Cloud attachment download is not available.");

            var folder = Path.Combine(Path.GetTempPath(), PackageDefaults.DataFolder, "Attachments");
            Directory.CreateDirectory(folder);
            tempPath = Path.Combine(folder, $"{Guid.NewGuid():N}_{SanitizeFileName(name)}");
            await using (var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await owner.CloudSession.DownloadOwnedAttachmentAsync(owner.WorkspaceId, owner.TaskId, id,
                    destination, CancellationToken.None, owner.Account!);
            }

            owner.Publish(() =>
            {
                open(tempPath);
                opened = true;
                AttachmentStatus = $"Downloaded {name}.";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (owner?.IsCurrent() == true) AttachmentStatus = $"Could not download {name}. {exception.Message}";
        }
        finally
        {
            if (!opened && tempPath is not null) TryDeleteFile(tempPath);
        }
    }
}
