using System.IO;
using System.Windows.Media.Imaging;

namespace DoorsHandler.Desktop.Doors;

/// <summary>Converts figures that DOORS saved as BMP into PNG, which is much smaller and opens everywhere.</summary>
internal static class FigureConverter
{
    /// <summary>Writes a PNG next to <paramref name="bmpPath"/>, deletes the BMP and returns the PNG's path.</summary>
    public static string ToPng(string bmpPath)
    {
        var pngPath = Path.ChangeExtension(bmpPath, ".png");
        using (var input = File.OpenRead(bmpPath))
        {
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(decoder.Frames[0]));
            using var output = File.Create(pngPath);
            encoder.Save(output);
        }

        File.Delete(bmpPath);
        return pngPath;
    }
}
