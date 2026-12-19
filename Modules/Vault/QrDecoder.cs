using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>
/// Reads a QR code from an image file with ZXing.Net, loaded by reflection so the app still builds and runs without the
/// package (QR import then reports that it is unavailable). Add &lt;PackageReference Include="ZXing.Net" Version="0.16.11" /&gt;
/// to enable it.
/// </summary>
internal static class QrDecoder
{
    private static readonly Lazy<Assembly?> ZXing = new(() =>
    {
        try { return Assembly.Load("zxing"); }
        catch { return null; }
    });

    public static bool Available => ZXing.Value != null;

    public static string? Decode(string imagePath, out string? error)
    {
        error = null;
        var asm = ZXing.Value;
        if (asm == null)
        {
            error = "QR import needs the ZXing.Net library, which this build doesn't include. Paste the otpauth:// link or the secret instead.";
            return null;
        }
        try
        {
            BitmapSource frame;
            using (var fs = File.OpenRead(imagePath))
            {
                frame = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            }
            // Large photos: scale down, ZXing doesn't need more than ~1600 px.
            int longest = Math.Max(frame.PixelWidth, frame.PixelHeight);
            if (longest > 1600)
            {
                double s = 1600.0 / longest;
                frame = new TransformedBitmap(frame, new ScaleTransform(s, s));
            }
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            byte[] pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);

            Type sourceType = asm.GetType("ZXing.RGBLuminanceSource", true)!;
            Type formatType = sourceType.GetNestedType("BitmapFormat")!;
            object bgra32 = Enum.Parse(formatType, "BGRA32");
            object luminance = Activator.CreateInstance(sourceType, pixels, w, h, bgra32)!;

            Type readerType = asm.GetType("ZXing.BarcodeReaderGeneric", true)!;
            object reader = Activator.CreateInstance(readerType)!;
            readerType.GetProperty("AutoRotate")?.SetValue(reader, true);
            object? options = readerType.GetProperty("Options")?.GetValue(reader);
            options?.GetType().GetProperty("TryHarder")?.SetValue(options, true);
            Type luminanceBase = asm.GetType("ZXing.LuminanceSource", true)!;
            var decode = readerType.GetMethod("Decode", new[] { luminanceBase })!;
            object? result = decode.Invoke(reader, new[] { luminance });
            string? text = result?.GetType().GetProperty("Text")?.GetValue(result) as string;
            if (string.IsNullOrEmpty(text)) error = "No QR code was found in that image.";
            return text;
        }
        catch (Exception ex)
        {
            error = "Could not read that image: " + (ex.InnerException?.Message ?? ex.Message);
            return null;
        }
    }
}
