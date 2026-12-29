using System;
using System.Threading;
using KanbanTasker.Shared.Base;

namespace KanbanTasker.Presentation.Models;

public sealed class AttachmentUploadItemViewModel : Observable
{
    private string _status = "queued";
    private int _progressPercent;
    private string _errorMessage = string.Empty;
    private int? _attachmentId;
    private bool _isBusy;

    public AttachmentUploadItemViewModel(int taskId, int workspaceId, string clientUploadId, string fileName, string sourcePath, long sizeBytes, string contentType)
    {
        TaskId = taskId;
        WorkspaceId = workspaceId;
        ClientUploadId = clientUploadId;
        FileName = fileName;
        SourcePath = sourcePath;
        SizeBytes = sizeBytes;
        ContentType = contentType;
    }

    public int TaskId { get; }

    public int WorkspaceId { get; }

    public string ClientUploadId { get; }

    public string FileName { get; }

    public string SourcePath { get; }

    public long SizeBytes { get; }

    public string ContentType { get; }

    public CancellationTokenSource? Cancellation { get; set; }

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(CanRetry));
            }
        }
    }

    public int ProgressPercent
    {
        get => _progressPercent;
        set
        {
            var normalized = Math.Max(0, Math.Min(100, value));
            if (SetProperty(ref _progressPercent, normalized))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(FailureText));
                OnPropertyChanged(nameof(HasFailureText));
            }
        }
    }

    public int? AttachmentId
    {
        get => _attachmentId;
        set => SetProperty(ref _attachmentId, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(CanRetry));
            }
        }
    }

    public bool CanCancel => Status == "queued" || (Status is "uploading" or "verifying" && IsBusy);

    public bool CanRetry => Status is "failed" or "canceled";

    public bool HasFailureText => Status is "failed" or "unknown" && !string.IsNullOrWhiteSpace(ErrorMessage);

    public string FailureText => HasFailureText ? ErrorMessage : string.Empty;

    public string StatusText => Status switch
    {
        "queued" => "Queued",
        "uploading" => $"Uploading {ProgressPercent}%",
        "saving" => "Saving",
        "verifying" => "Verifying",
        "complete" => "Complete",
        "canceled" => "Canceled",
        "failed" => "Failed",
        "unknown" => "Check saved attachments",
        _ => Status
    };
}
