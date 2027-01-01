using System.IO;
using System.Windows.Media.Imaging;

namespace HeyueGal.Toolbox.Services;

internal static class BackgroundImageLoader
{
    // A single static preview, bounded before materializing the pixels or sending to WebView.
    internal static string Load(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length is <= 0 or > 32 * 1024 * 1024)
                throw new InvalidDataException("请选择不超过 32 MB 的非空图片。");
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            int w = frame.PixelWidth, h = frame.PixelHeight;
            if (w <= 0 || h <= 0 || (long)w * h > 32000000 || Math.Max(w,h) > 16384)
                throw new InvalidDataException("图片分辨率过大，请先缩小到 3200 万像素以内，最长边不超过 16384。");
            input.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = input;
            if (w >= h) image.DecodePixelWidth = Math.Min(w, 2560);
            else image.DecodePixelHeight = Math.Min(h, 2560);
            image.EndInit();
            var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var data = new MemoryStream();
            encoder.Save(data);
            if (data.Length > 8 * 1024 * 1024) throw new InvalidDataException("预览图过大，请缩小图片后重试。");
            return "data:image/jpeg;base64," + Convert.ToBase64String(data.GetBuffer(), 0, (int)data.Length);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidDataException("无法读取图片，请换一张有效的 PNG 或 JPG 图片。", ex);
        }
    }
}
