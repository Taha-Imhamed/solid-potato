using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>GIFs with ffmpeg's two-pass palettegen/paletteuse, plus a size estimate from a short sample.</summary>
internal sealed class GifMaker
{
    private readonly FfmpegTool _ff;
    private int _busy;

    public GifMaker(FfmpegTool ff) => _ff = ff;

    public bool Busy => _busy == 1;
    public double Progress { get; private set; }
    public string Stage { get; private set; } = "";
    public event Action? Changed;

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Scale(int width) => width <= 0 ? "scale=iw:-1:flags=lanczos" : $"scale=w='min({width},iw)':h=-2:flags=lanczos";

    private static List<string> Input(string input, double start, double length) =>
        new() { "-ss", F(Math.Max(0, start)), "-t", F(Math.Max(0.1, length)), "-i", input };

    /// <summary>Makes <paramref name="output"/> from a clip. Throws with a message on failure.</summary>
    public async Task ConvertAsync(string input, double start, double end, int fps, int width, string output, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) throw new InvalidOperationException("A GIF is already being made.");
        string palette = Path.Combine(Path.GetTempPath(), $"mkd-palette-{Guid.NewGuid():N}.png");
        try
        {
            double length = end - start;
            if (length <= 0.1) throw new InvalidOperationException("The trimmed clip is empty.");
            string filters = $"fps={fps},{Scale(width)}";
            Report("Analysing colours", 0);
            var pass1 = Input(input, start, length);
            pass1.AddRange(new[] { "-vf", filters + ",palettegen=stats_mode=diff", "-frames:v", "1", "-update", "1", "-y", palette });
            var (c1, _, e1) = await Run(pass1, length, 0, 0.35, ct);
            if (c1 != 0 || !File.Exists(palette)) throw new InvalidOperationException("Palette pass failed: " + FirstLine(e1));

            Report("Encoding GIF", 0.35);
            var pass2 = Input(input, start, length);
            pass2.AddRange(new[] { "-i", palette, "-lavfi", $"{filters}[x];[x][1:v]paletteuse=dither=sierra2_4a:diff_mode=rectangle", "-loop", "0", "-y", output });
            var (c2, _, e2) = await Run(pass2, length, 0.35, 0.65, ct);
            if (c2 != 0 || !File.Exists(output)) throw new InvalidOperationException("GIF pass failed: " + FirstLine(e2));
            Report("Done", 1);
        }
        catch
        {
            try { File.Delete(output); } catch { }
            throw;
        }
        finally
        {
            try { File.Delete(palette); } catch { }
            Interlocked.Exchange(ref _busy, 0);
            Changed?.Invoke();
        }
    }

    private Task<(int, string, string)> Run(List<string> args, double length, double from, double span, CancellationToken ct)
    {
        var all = new List<string> { "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1" };
        all.AddRange(args);
        return _ff.RunAsync(all, TimeSpan.FromMinutes(10), ct, onStdout: line =>
        {
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], out long us) && length > 0)
            {
                Report(Stage, from + span * Math.Clamp(us / 1e6 / length, 0, 1));
            }
        });
    }

    private DateTime _lastReport;

    private void Report(string stage, double progress)
    {
        Stage = stage;
        Progress = progress;
        if (progress is 0 or 1 || DateTime.UtcNow - _lastReport > TimeSpan.FromMilliseconds(250))
        {
            _lastReport = DateTime.UtcNow;
            try { Changed?.Invoke(); } catch { }
        }
    }

    /// <summary>Estimated GIF size: encodes up to 2 s from the middle of the range and scales by length.</summary>
    public async Task<long> EstimateAsync(string input, double start, double end, int fps, int width, CancellationToken ct)
    {
        double length = end - start;
        if (length <= 0.1) return 0;
        double sample = Math.Min(2, length);
        double from = start + (length - sample) / 2;
        string temp = Path.Combine(Path.GetTempPath(), $"mkd-gifest-{Guid.NewGuid():N}.gif");
        try
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "error" };
            args.AddRange(Input(input, from, sample));
            args.AddRange(new[]
            {
                "-filter_complex", $"fps={fps},{Scale(width)},split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=sierra2_4a:diff_mode=rectangle",
                "-loop", "0", "-y", temp
            });
            var (code, _, _) = await _ff.RunAsync(args, TimeSpan.FromSeconds(60), ct);
            if (code != 0 || !File.Exists(temp)) return 0;
            return (long)(new FileInfo(temp).Length * (length / sample));
        }
        finally
        {
            try { File.Delete(temp); } catch { }
        }
    }

    private static string FirstLine(string s) => s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "unknown error";
}

/// <summary>One file in the recordings folder.</summary>
internal sealed class LibraryItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "video";
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Thumb { get; set; } = "";
    public bool Probed { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string Path { get; set; } = "";
}

/// <summary>
/// The recordings library: files in the output folder with ffprobe duration and an ffmpeg thumbnail
/// (cached by path, size and date). Thumbnails live in IconsDirectory\capture\thumbs (served to the page).
/// </summary>
internal sealed class RecordingLibrary
{
    private static readonly string[] Extensions = { ".mp4", ".mkv", ".mov", ".webm", ".gif" };
    private readonly FfmpegTool _ff;
    private readonly string _thumbDir;
    private readonly string _cachePath;
    private readonly object _lock = new();
    private Dictionary<string, LibraryItem> _cache = new();
    private List<LibraryItem> _items = new();
    private int _filling;

    public RecordingLibrary(FfmpegTool ff, string iconsDir, string dataDir)
    {
        _ff = ff;
        _thumbDir = System.IO.Path.Combine(iconsDir, "capture", "thumbs");
        _cachePath = System.IO.Path.Combine(dataDir, "capture", "library.json");
        try
        {
            if (File.Exists(_cachePath)) _cache = JsonSerializer.Deserialize<Dictionary<string, LibraryItem>>(File.ReadAllText(_cachePath)) ?? new();
        }
        catch
        {
            _cache = new();
        }
    }

    public List<LibraryItem> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public LibraryItem? Find(string id)
    {
        lock (_lock) return _items.FirstOrDefault(i => i.Id == id);
    }

    private static string Key(FileInfo f) => $"{f.FullName.ToLowerInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}";

    private static string IdOf(string key) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    /// <summary>Lists the folder (newest first, up to 300 files) using cached metadata.</summary>
    public List<LibraryItem> Scan(string folder)
    {
        var list = new List<LibraryItem>();
        try
        {
            if (Directory.Exists(folder))
            {
                foreach (var f in new DirectoryInfo(folder).EnumerateFiles()
                             .Where(f => Extensions.Contains(f.Extension.ToLowerInvariant()))
                             .OrderByDescending(f => f.LastWriteTimeUtc).Take(300))
                {
                    string key = Key(f);
                    LibraryItem item;
                    lock (_lock)
                    {
                        if (!_cache.TryGetValue(key, out var cached)) cached = new LibraryItem { Id = IdOf(key) };
                        item = cached;
                    }
                    item.Name = f.Name;
                    item.Path = f.FullName;
                    item.Size = f.Length;
                    item.Modified = f.LastWriteTime;
                    item.Kind = f.Extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ? "gif" : "video";
                    list.Add(item);
                }
            }
        }
        catch
        {
            // Folder unreadable: empty list.
        }
        lock (_lock) _items = list;
        return list;
    }

    /// <summary>Probes and thumbnails items that have no cached metadata. <paramref name="updated"/> runs after each.</summary>
    public async Task FillAsync(Action updated, CancellationToken ct)
    {
        if (!_ff.Ready || Interlocked.Exchange(ref _filling, 1) == 1) return;
        try
        {
            Directory.CreateDirectory(_thumbDir);
            foreach (var item in Items.Where(i => !i.Probed))
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(item.Path)) continue;
                var (duration, w, h, _, _) = await _ff.ProbeAsync(item.Path, ct);
                item.Duration = duration;
                item.Width = w;
                item.Height = h;
                string thumb = System.IO.Path.Combine(_thumbDir, item.Id + ".jpg");
                double at = item.Kind == "gif" ? 0 : Math.Min(1, duration * 0.3);
                var (code, _, _) = await _ff.RunAsync(new[]
                {
                    "-hide_banner", "-loglevel", "error", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-i", item.Path,
                    "-frames:v", "1", "-vf", "scale=320:-2", "-q:v", "5", "-y", thumb
                }, TimeSpan.FromSeconds(30), ct);
                item.Thumb = code == 0 && File.Exists(thumb) ? $"https://icons.local/capture/thumbs/{item.Id}.jpg" : "";
                item.Probed = true;
                lock (_lock) _cache[Key(new FileInfo(item.Path))] = item;
                updated();
            }
            SaveCache();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Best effort; try again next time the library opens.
        }
        finally
        {
            Interlocked.Exchange(ref _filling, 0);
        }
    }

    private void SaveCache()
    {
        try
        {
            Dictionary<string, LibraryItem> keep;
            lock (_lock)
            {
                // Forget files that are gone, and their thumbnails.
                var live = _items.Select(i => i.Id).ToHashSet();
                keep = _cache.Where(kv => live.Contains(kv.Value.Id)).ToDictionary(kv => kv.Key, kv => kv.Value);
                foreach (var gone in _cache.Values.Where(v => !live.Contains(v.Id)))
                {
                    try { File.Delete(System.IO.Path.Combine(_thumbDir, gone.Id + ".jpg")); } catch { }
                }
                _cache = keep;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_cachePath)!);
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(keep));
        }
        catch
        {
            // Cache is optional.
        }
    }

    /// <summary>Renames a file in place (same extension). Returns an error or null.</summary>
    public static string? Rename(LibraryItem item, string newName)
    {
        newName = (newName ?? "").Trim();
        string ext = System.IO.Path.GetExtension(item.Path);
        if (newName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) newName = newName[..^ext.Length].TrimEnd();
        if (newName.Length == 0 || newName.Length > 150) return "Enter a name (up to 150 characters).";
        if (newName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || newName.Trim('.').Length == 0) return "The name contains characters Windows does not allow.";
        string target = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(item.Path)!, newName + ext);
        if (string.Equals(target, item.Path, StringComparison.OrdinalIgnoreCase)) return null;
        if (File.Exists(target)) return "A file with that name already exists.";
        try
        {
            File.Move(item.Path, target);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Sends a file to the Recycle Bin. Returns an error or null.</summary>
    public static string? Recycle(string path)
    {
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
