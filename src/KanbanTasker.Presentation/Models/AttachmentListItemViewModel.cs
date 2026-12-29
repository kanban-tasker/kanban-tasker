using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Models;

public sealed class AttachmentListItemViewModel : Observable
{
    private TaskAttachmentDto? _attachment;
    private AttachmentUploadItemViewModel? _upload;

    private AttachmentListItemViewModel(TaskAttachmentDto? attachment, AttachmentUploadItemViewModel? upload)
    {
        _attachment = attachment;
        _upload = upload;
    }

    public static AttachmentListItemViewModel FromAttachment(TaskAttachmentDto attachment) => new(attachment, null);

    public static AttachmentListItemViewModel FromUpload(AttachmentUploadItemViewModel upload) => new(null, upload);

    public TaskAttachmentDto? Attachment
    {
        get => _attachment;
        private set => SetProperty(ref _attachment, value);
    }

    public AttachmentUploadItemViewModel? Upload
    {
        get => _upload;
        private set => SetProperty(ref _upload, value);
    }

    public bool IsUpload => Upload != null;

    public bool IsAttachment => Attachment != null;

    public string FileName => Attachment?.FileName ?? Upload?.FileName ?? string.Empty;

    public long SizeBytes => Attachment?.SizeBytes ?? Upload?.SizeBytes ?? 0;

    public DateTimeOffset CreatedAt => Attachment?.CreatedAt ?? DateTimeOffset.MinValue;

    public bool IsCloudAttachment => Attachment?.IsCloudAttachment == true;

    public string StatusText => Upload?.StatusText ?? string.Empty;

    public string FailureText => Upload?.FailureText ?? string.Empty;

    public bool HasFailureText => Upload?.HasFailureText == true;

    public int ProgressPercent => Upload?.ProgressPercent ?? 0;

    public bool IsProgressIndeterminate => Upload?.Status == "verifying";

    public bool CanCancel => Upload?.CanCancel == true;

    public bool CanRetry => Upload?.CanRetry == true;

    public void ConvertToAttachment(TaskAttachmentDto attachment)
    {
        if (Upload != null)
        {
            Upload.PropertyChanged -= Upload_PropertyChanged;
        }

        Upload = null;
        Attachment = attachment;
        RaiseAllDisplayProperties();
    }

    public void AttachUploadNotifications()
    {
        if (Upload != null)
        {
            Upload.PropertyChanged += Upload_PropertyChanged;
        }
    }

    public void DetachUploadNotifications()
    {
        if (Upload != null)
        {
            Upload.PropertyChanged -= Upload_PropertyChanged;
        }
    }

    private void Upload_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AttachmentUploadItemViewModel.Status):
            case nameof(AttachmentUploadItemViewModel.StatusText):
            case nameof(AttachmentUploadItemViewModel.ProgressPercent):
            case nameof(AttachmentUploadItemViewModel.ErrorMessage):
            case nameof(AttachmentUploadItemViewModel.IsBusy):
            case nameof(AttachmentUploadItemViewModel.CanCancel):
            case nameof(AttachmentUploadItemViewModel.CanRetry):
                RaiseAllDisplayProperties();
                break;
        }
    }

    private void RaiseAllDisplayProperties()
    {
        OnPropertyChanged(nameof(Attachment));
        OnPropertyChanged(nameof(Upload));
        OnPropertyChanged(nameof(IsUpload));
        OnPropertyChanged(nameof(IsAttachment));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(SizeBytes));
        OnPropertyChanged(nameof(CreatedAt));
        OnPropertyChanged(nameof(IsCloudAttachment));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FailureText));
        OnPropertyChanged(nameof(HasFailureText));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetry));
    }
}
