using KanbanTasker.Presentation;
using System;
using System.Threading.Tasks;
using Windows.Storage;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KanbanTasker.WinUI.Converters
{
    public class FilePathToImageSourceConverter : IValueConverter
    {
        //public object Convert(object value, Type targetType, object parameter, string language)
        //{
        //    var imagePath = value as string;
        //    if (string.IsNullOrWhiteSpace(imagePath))
        //        return null;

        //    BitmapImage bitmapImage = new BitmapImage();

        //    StorageFile.GetFileFromPathAsync(imagePath).AsTask().ContinueWith(async t =>
        //    {
        //        var file = t.Result;
        //        using (IRandomAccessStream stream = await file.OpenReadAsync())
        //        {
        //            await bitmapImage.SetSourceAsync(stream);
        //        }
        //    }, TaskScheduler.FromCurrentSynchronizationContext()).Wait(); // Ensure continuation runs on UI thread

        //    return bitmapImage;
        //}

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            var imagePath = value as string;
            if (string.IsNullOrWhiteSpace(imagePath))
                return null;

            var bitmapImage = new BitmapImage();

            // Initiate the asynchronous loading process without blocking
            _ = UiTask.ObserveAsync(LoadImageAsync(bitmapImage, imagePath));

            return bitmapImage;
        }

        private async Task LoadImageAsync(BitmapImage bitmapImage, string imagePath)
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(imagePath);
            using var stream = await storageFile.OpenReadAsync();
            await bitmapImage.SetSourceAsync(stream);
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }
}
