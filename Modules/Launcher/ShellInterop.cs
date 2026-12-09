using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MultiKeyDashboard.Modules.Launcher;

/// <summary>
/// One background STA thread for shell COM work (Shell.Application, WScript.Shell, shell item images).
/// Shell objects behave best in an STA, and doing it here keeps the UI thread free.
/// </summary>
internal sealed class StaWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public static StaWorker Shared { get; } = new("MKD shell worker");

    private StaWorker(string name)
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void Loop()
    {
        try
        {
            foreach (var work in _queue.GetConsumingEnumerable())
            {
                try { work(); } catch { /* Each job reports its own errors. */ }
            }
        }
        catch
        {
            // Queue disposed.
        }
    }

    public Task<T> Run<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                try { tcs.SetResult(func()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
        }
        catch (Exception ex)
        {
            tcs.SetException(ex);
        }
        return tcs.Task;
    }

    public void Dispose() => _queue.CompleteAdding();
}

/// <summary>Real icons for anything the shell knows: exe, lnk, folders, documents and shell:AppsFolder\AUMID.</summary>
internal static class ShellImage
{
    private const int SIIGBF_BIGGERSIZEOK = 0x1;
    private const int SIIGBF_ICONONLY = 0x4;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DIBSECTION
    {
        public BITMAP dsBm;
        public BITMAPINFOHEADER dsBmih;
        public uint dsBitfield0;
        public uint dsBitfield1;
        public uint dsBitfield2;
        public IntPtr dshSection;
        public uint dsOffset;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out DIBSECTION lpvObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private static readonly Guid ImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    /// <summary>
    /// The shell's icon for a path or parsing name, as a frozen BitmapSource. Call from an STA thread
    /// (use <see cref="StaWorker.Shared"/>). Returns null when the shell has no image for it.
    /// </summary>
    public static BitmapSource? Get(string parsingName, int size)
    {
        if (string.IsNullOrWhiteSpace(parsingName)) return null;
        IShellItemImageFactory? factory = null;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            int hr = SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ImageFactoryGuid, out factory);
            if (hr != 0 || factory == null) return null;
            hr = factory.GetImage(new NativeSize { Cx = size, Cy = size }, SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY, out hbitmap);
            if (hr != 0 || hbitmap == IntPtr.Zero) return null;
            return FromHBitmap(hbitmap);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }

    private static BitmapSource? FromHBitmap(IntPtr hbitmap)
    {
        if (GetObject(hbitmap, Marshal.SizeOf<DIBSECTION>(), out var dib) == 0) return null;
        var bm = dib.dsBm;
        if (bm.bmBits == IntPtr.Zero || bm.bmBitsPixel != 32 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
        {
            var fallback = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hbitmap, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            fallback.Freeze();
            return fallback;
        }

        int width = bm.bmWidth;
        int height = bm.bmHeight;
        int stride = bm.bmWidthBytes;
        var pixels = new byte[stride * height];
        Marshal.Copy(bm.bmBits, pixels, 0, pixels.Length);

        // DIB sections are bottom-up unless the header height is negative.
        if (dib.dsBmih.biHeight > 0)
        {
            var row = new byte[stride];
            for (int top = 0, bottom = height - 1; top < bottom; top++, bottom--)
            {
                Buffer.BlockCopy(pixels, top * stride, row, 0, stride);
                Buffer.BlockCopy(pixels, bottom * stride, pixels, top * stride, stride);
                Buffer.BlockCopy(row, 0, pixels, bottom * stride, stride);
            }
        }

        // Some icons come without an alpha channel: treat them as opaque.
        bool anyAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0) { anyAlpha = true; break; }
        }
        if (!anyAlpha)
        {
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        }

        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        source.Freeze();
        return source;
    }

    public static void SavePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        string temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            encoder.Save(stream);
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Loads an image file (png/jpg) as a small frozen bitmap, or null.</summary>
    public static BitmapSource? LoadFile(string path, int decodeWidth)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = decodeWidth;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public static string Hash(string value) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(value.ToLowerInvariant())))[..16].ToLowerInvariant();
}

/// <summary>
/// Shell icons saved as PNG files under IconsDirectory\&lt;folder&gt; so the page can show them,
/// plus an in-memory ImageSource cache for the WPF search popup.
/// </summary>
internal sealed class ShellIconCache
{
    private readonly string _dir;
    private readonly string _urlPrefix;
    private readonly ConcurrentDictionary<string, BitmapSource?> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<BitmapSource?>> _pending = new(StringComparer.OrdinalIgnoreCase);

    public ShellIconCache(string iconsRoot, string folder)
    {
        _dir = Path.Combine(iconsRoot, folder);
        Directory.CreateDirectory(_dir);
        _urlPrefix = "https://" + IconService.HostName + "/" + folder + "/";
    }

    /// <summary>URL of the cached PNG for a shell item if it already exists, else null.</summary>
    public string? TryGetUrl(string source)
    {
        string file = ShellImage.Hash(source) + ".png";
        return File.Exists(Path.Combine(_dir, file)) ? _urlPrefix + file : null;
    }

    /// <summary>Makes sure the PNG for a shell item exists. Returns its URL or null.</summary>
    public async Task<string?> EnsureUrlAsync(string source)
    {
        string? url = TryGetUrl(source);
        if (url != null) return url;
        var image = await GetImageAsync(source).ConfigureAwait(false);
        if (image == null) return null;
        try
        {
            string file = ShellImage.Hash(source) + ".png";
            ShellImage.SavePng(image, Path.Combine(_dir, file));
            return _urlPrefix + file;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Cached image for the popup, if already loaded.</summary>
    public BitmapSource? Peek(string source) => _images.TryGetValue(source, out var image) ? image : null;

    public bool Has(string source) => _images.ContainsKey(source);

    /// <summary>Loads (once) the shell image for a source: a PNG/JPG file is read directly, anything else via the shell.</summary>
    public Task<BitmapSource?> GetImageAsync(string source)
    {
        if (_images.TryGetValue(source, out var cached)) return Task.FromResult(cached);
        return _pending.GetOrAdd(source, key => StaWorker.Shared.Run(() =>
        {
            BitmapSource? image;
            string ext = Path.GetExtension(key).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".ico" or ".gif" or ".bmp") image = ShellImage.LoadFile(key, 64);
            else
            {
                string file = Path.Combine(_dir, ShellImage.Hash(key) + ".png");
                image = File.Exists(file) ? ShellImage.LoadFile(file, 64) : ShellImage.Get(key, 64);
            }
            _images[key] = image;
            _pending.TryRemove(key, out _);
            return image;
        }));
    }
}
