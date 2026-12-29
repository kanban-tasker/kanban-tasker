using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace KanbanTasker.WinUI.Views;

public sealed partial class FeedbackDialog : ContentDialog
{
    private const long DefaultMaximumImageBytes = 5_242_880;
    private const long DefaultMaximumTotalBytes = 15_728_640;
    private const int DefaultMaximumImages = 3;
    private readonly KanbanApiClient _apiClient;
    private readonly string _appVersion;
    private readonly ObservableCollection<FeedbackScreenshotDraft> _screenshots = [];
    private readonly CancellationTokenSource _dialogCancellation = new();
    private CancellationTokenSource? _submissionCancellation;
    private FeedbackScreenshotConfigDto _config = new()
    {
        Enabled = true,
        Available = false,
        MaxImages = DefaultMaximumImages,
        MaxImageSizeBytes = DefaultMaximumImageBytes,
        MaxTotalSizeBytes = DefaultMaximumTotalBytes,
        AcceptedContentTypes = ["image/png", "image/jpeg", "image/webp"]
    };
    private Guid _clientSubmissionId = Guid.NewGuid();
    private string? _submissionFingerprint;
    private long? _feedbackId;
    private bool _isSubmitting;
    private bool _closeRequested;

    public FeedbackDialog(
        KanbanApiClient apiClient,
        XamlRoot xamlRoot,
        string accountEmail,
        string appVersion,
        bool showCommerce = true)
    {
        _apiClient = apiClient;
        _appVersion = appVersion;
        InitializeComponent();
        XamlRoot = xamlRoot;
        CategoryBox.ItemsSource = new[]
        {
            new FeedbackCategoryOption("Bug", "bug"),
            new FeedbackCategoryOption("Feature request", "feature_request"),
            new FeedbackCategoryOption(showCommerce ? "Billing/account" : "Account", "billing_account"),
            new FeedbackCategoryOption("Question/help", "question_help"),
            new FeedbackCategoryOption("Other", "other")
        };
        ScreenshotItems.ItemsSource = _screenshots;
        EmailNote.Text = $"If contact is allowed, replies go to {accountEmail}.";
        PrimaryButtonClick += FeedbackDialog_PrimaryButtonClick;
        Closing += FeedbackDialog_Closing;
        Closed += FeedbackDialog_Closed;
        Loaded += FeedbackDialog_Loaded;
    }

    public bool WasSubmitted { get; private set; }

    private async void FeedbackDialog_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _config = await _apiClient.GetFeedbackConfigAsync(_dialogCancellation.Token);
        }
        catch
        {
            _config.Available = false;
        }

        ApplyScreenshotAvailability();
        MessageBox.Focus(FocusState.Programmatic);
    }

    private void ApplyScreenshotAvailability()
    {
        var available = _config.Enabled && _config.Available;
        ScreenshotAvailabilityInfo.IsOpen = !available;
        ScreenshotDropZone.IsHitTestVisible = available;
        ScreenshotDropZone.Opacity = available ? 1 : 0.55;
        ChooseScreenshotsButton.IsEnabled = available;
        PasteScreenshotButton.IsEnabled = available;
        UpdateScreenshotGuidance();
    }

    private async void ChooseScreenshotsButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".webp");
        var files = await picker.PickMultipleFilesAsync();
        await AddFilesAsync(files);
    }

    private async void ScreenshotDropZone_Tapped(object sender, TappedRoutedEventArgs e) =>
        ChooseScreenshotsButton_Click(sender, e);

    private void ScreenshotDropZone_DragOver(object sender, DragEventArgs e)
    {
        if (_config.Available && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void ScreenshotDropZone_Drop(object sender, DragEventArgs e)
    {
        if (!_config.Available || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var items = await e.DataView.GetStorageItemsAsync();
        await AddFilesAsync(items.OfType<StorageFile>());
    }

    private async void PasteScreenshotButton_Click(object sender, RoutedEventArgs e) =>
        await PasteScreenshotAsync();

    private async void FeedbackDialog_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var controlDown = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (controlDown && e.Key == VirtualKey.V)
        {
            e.Handled = true;
            await PasteScreenshotAsync();
        }
    }

    private async Task PasteScreenshotAsync()
    {
        if (!_config.Available)
        {
            return;
        }

        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Bitmap))
            {
                ShowError("The clipboard does not contain an image.");
                return;
            }

            var source = await content.GetBitmapAsync();
            using var input = await source.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(input);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            output.Seek(0);
            var bytes = await ReadAllBytesAsync(output.AsStreamForRead());
            await AddScreenshotAsync($"pasted-screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png", "image/png", bytes);
        }
        catch
        {
            ShowError("Could not read the screenshot from the clipboard.");
        }
    }

    private async Task AddFilesAsync(IEnumerable<StorageFile> files)
    {
        foreach (var file in files)
        {
            try
            {
                await using var stream = await file.OpenStreamForReadAsync();
                if (stream.Length > MaximumImageBytes)
                {
                    ShowError($"{file.Name} is larger than {FormatBytes(MaximumImageBytes)}.");
                    continue;
                }

                var bytes = await ReadAllBytesAsync(stream);
                await AddScreenshotAsync(file.Name, ResolveContentType(file.Name), bytes);
            }
            catch
            {
                ShowError($"Could not read {file.Name}.");
            }
        }
    }

    private async Task AddScreenshotAsync(string fileName, string contentType, byte[] bytes)
    {
        if (!_config.AcceptedContentTypes.Contains(contentType, StringComparer.OrdinalIgnoreCase))
        {
            ShowError($"{fileName} is not a PNG, JPG, or WebP image.");
            return;
        }

        if (_screenshots.Count >= MaximumImages)
        {
            ShowError($"You can attach up to {MaximumImages} screenshots.");
            return;
        }

        if (bytes.LongLength > MaximumImageBytes)
        {
            ShowError($"{fileName} is larger than {FormatBytes(MaximumImageBytes)}.");
            return;
        }

        if (_screenshots.Sum(item => item.Bytes.LongLength) + bytes.LongLength > MaximumTotalBytes)
        {
            ShowError($"The selected screenshots exceed the {FormatBytes(MaximumTotalBytes)} total limit.");
            return;
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (_screenshots.Any(item => item.Sha256 == hash))
        {
            ShowError($"{fileName} is already attached.");
            return;
        }

        using var previewStream = new InMemoryRandomAccessStream();
        await previewStream.WriteAsync(bytes.AsBuffer());
        previewStream.Seek(0);
        var preview = new BitmapImage();
        await preview.SetSourceAsync(previewStream);
        _screenshots.Add(new FeedbackScreenshotDraft(Guid.NewGuid(), fileName, contentType, bytes, hash, preview));
        ReorderScreenshots();
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void RemoveScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FeedbackScreenshotDraft item })
        {
            _screenshots.Remove(item);
            ReorderScreenshots();
        }
    }

    private void ReorderScreenshots()
    {
        for (var index = 0; index < _screenshots.Count; index++)
        {
            _screenshots[index].DisplayOrder = index + 1;
        }

        ScreenshotItems.ItemsSource = null;
        ScreenshotItems.ItemsSource = _screenshots;
        UpdateScreenshotGuidance();
    }

    private void UpdateScreenshotGuidance() =>
        ScreenshotGuidanceText.Text = $"PNG, JPG, or WebP · up to {FormatBytes(MaximumImageBytes)} each · {_screenshots.Count} of {MaximumImages}";

    private async void FeedbackDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var message = MessageBox.Text?.Trim() ?? string.Empty;
        if (message.Length == 0)
        {
            ShowError("Add a short message before sending feedback.");
            return;
        }

        var deferral = args.GetDeferral();
        _isSubmitting = true;
        _closeRequested = false;
        _submissionCancellation?.Dispose();
        _submissionCancellation = CancellationTokenSource.CreateLinkedTokenSource(_dialogCancellation.Token);
        var cancellationToken = _submissionCancellation.Token;
        SetSubmittingState(true);
        try
        {
            var request = new CreateFeedbackSubmissionRequestDto
            {
                ClientSubmissionId = _clientSubmissionId,
                Category = CategoryBox.SelectedItem is FeedbackCategoryOption category ? category.Value : "other",
                Message = message,
                CanContact = CanContactBox.IsChecked == true,
                ClientKind = "winui",
                AppVersion = _appVersion,
                PageOrView = "settings",
                OsOrBrowser = Environment.OSVersion.VersionString,
                Screenshots = _screenshots.Select(item => new FeedbackScreenshotDescriptorDto
                {
                    ClientAttachmentId = item.ClientAttachmentId,
                    DisplayOrder = item.DisplayOrder,
                    FileName = item.FileName,
                    ContentType = item.ContentType,
                    SizeBytes = item.Bytes.LongLength,
                    Sha256 = item.Sha256
                }).ToArray()
            };
            var fingerprint = ComputeSubmissionFingerprint(request);
            if (_feedbackId != null && !string.Equals(_submissionFingerprint, fingerprint, StringComparison.Ordinal))
            {
                await TryCancelSubmissionAsync();
                _feedbackId = null;
                _clientSubmissionId = Guid.NewGuid();
                request.ClientSubmissionId = _clientSubmissionId;
                fingerprint = ComputeSubmissionFingerprint(request);
            }

            _submissionFingerprint = fingerprint;
            var submission = await _apiClient.CreateFeedbackSubmissionAsync(request, cancellationToken);
            _feedbackId = submission.FeedbackId;
            for (var index = 0; index < submission.Uploads.Count; index++)
            {
                var upload = submission.Uploads[index];
                var item = _screenshots.Single(candidate => candidate.ClientAttachmentId == upload.ClientAttachmentId);
                ProgressText.Text = $"Uploading screenshot {index + 1} of {submission.Uploads.Count}";
                UploadProgress.Value = 0;
                await using var stream = new MemoryStream(item.Bytes, writable: false);
                await _apiClient.UploadFeedbackScreenshotAsync(
                    upload,
                    stream,
                    item.ContentType,
                    progress => DispatcherQueue.TryEnqueueObserved(() => UploadProgress.Value = progress.Percent),
                    cancellationToken);
            }

            ProgressText.Text = "Verifying screenshots and sending feedback...";
            await _apiClient.CompleteFeedbackSubmissionAsync(submission.FeedbackId, cancellationToken);
            WasSubmitted = true;
            args.Cancel = false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await TryCancelSubmissionAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex is KanbanApiException ? ex.Message : "Could not send feedback. Check your connection and try again.");
        }
        finally
        {
            _isSubmitting = false;
            SetSubmittingState(false);
            deferral.Complete();
            _submissionCancellation?.Dispose();
            _submissionCancellation = null;
            if (_closeRequested)
            {
                Hide();
            }
        }
    }

    private void FeedbackDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (!_isSubmitting)
        {
            _dialogCancellation.Cancel();
            _ = TryCancelSubmissionAsync();
            return;
        }

        args.Cancel = true;
        _closeRequested = true;
        _submissionCancellation?.Cancel();
    }

    private void FeedbackDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _dialogCancellation.Cancel();
        _submissionCancellation?.Dispose();
        _submissionCancellation = null;
        ScreenshotItems.ItemsSource = null;
        _screenshots.Clear();
        _dialogCancellation.Dispose();
    }

    private async Task TryCancelSubmissionAsync()
    {
        if (_feedbackId is not long feedbackId || WasSubmitted)
        {
            return;
        }

        try
        {
            await _apiClient.CancelFeedbackSubmissionAsync(feedbackId, CancellationToken.None);
        }
        catch
        {
            // Cancellation is best effort; the backend expires abandoned submissions.
        }
    }

    private void SetSubmittingState(bool submitting)
    {
        IsPrimaryButtonEnabled = !submitting;
        PrimaryButtonText = submitting ? "Sending..." : "Send";
        CategoryBox.IsEnabled = !submitting;
        MessageBox.IsEnabled = !submitting;
        ChooseScreenshotsButton.IsEnabled = !submitting && _config.Available;
        PasteScreenshotButton.IsEnabled = !submitting && _config.Available;
        ProgressText.Visibility = submitting ? Visibility.Visible : Visibility.Collapsed;
        UploadProgress.Visibility = submitting ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private int MaximumImages => _config.MaxImages > 0 ? _config.MaxImages : DefaultMaximumImages;
    private long MaximumImageBytes => _config.MaxImageSizeBytes > 0 ? _config.MaxImageSizeBytes : DefaultMaximumImageBytes;
    private long MaximumTotalBytes => _config.MaxTotalSizeBytes > 0 ? _config.MaxTotalSizeBytes : DefaultMaximumTotalBytes;

    private static string ResolveContentType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
    {
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }

    private static string FormatBytes(long bytes) => $"{bytes / 1024d / 1024d:0.#} MB";

    private static string ComputeSubmissionFingerprint(CreateFeedbackSubmissionRequestDto request) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));

    private sealed record FeedbackCategoryOption(string Label, string Value);
}

public sealed class FeedbackScreenshotDraft(
    Guid clientAttachmentId,
    string fileName,
    string contentType,
    byte[] bytes,
    string sha256,
    BitmapImage preview)
{
    public Guid ClientAttachmentId { get; } = clientAttachmentId;
    public string FileName { get; } = fileName;
    public string ContentType { get; } = contentType;
    public byte[] Bytes { get; } = bytes;
    public string Sha256 { get; } = sha256;
    public BitmapImage Preview { get; } = preview;
    public int DisplayOrder { get; set; }
    public string OrderedName => $"{DisplayOrder}. {FileName}";
    public string SizeText => $"{Bytes.LongLength / 1024d:0.#} KB";
}
