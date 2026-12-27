using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace StickerSearch;

internal static class ClipboardService
{
    public static void Copy(string path, bool fileOnly = false, bool includeGifPreview = true)
    {
        Clipboard.SetDataObject(CreateData(path, fileOnly, includeGifPreview), copy: true);
    }

    internal static DataObject CreateData(string path, bool fileOnly, bool includeGifPreview = true)
    {
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, new[] { Path.GetFullPath(path) }, false);
        if (fileOnly || path.EndsWith(".wxgf", StringComparison.OrdinalIgnoreCase)) return data;

        var bytes = File.ReadAllBytes(path);
        if (path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            data.SetData("image/webp", new MemoryStream(bytes), false);
            return data;
        }
        var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None,
            BitmapCacheOption.OnLoad);

        // 优先提供原文件和完整动画，仅读取静态图片的应用可取首帧。
        if (decoder is GifBitmapDecoder)
        {
            data.SetData("GIF", new MemoryStream(bytes), false);
            data.SetData("image/gif", new MemoryStream(bytes), false);
            if (!includeGifPreview && decoder.Frames.Count > 1) return data;
        }

        var frame = decoder.Frames[0];
        if (decoder is not PngBitmapDecoder)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output = new MemoryStream();
            encoder.Save(output);
            bytes = output.ToArray();
        }

        data.SetData("PNG", new MemoryStream(bytes), false);
        data.SetData("image/png", new MemoryStream(bytes), false);
        data.SetImage(frame);
        return data;
    }
}
