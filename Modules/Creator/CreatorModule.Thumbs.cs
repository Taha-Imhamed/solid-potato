using System.IO;
using System.Text.Json;
using MultiKeyDashboard.Modules.Capture;

namespace MultiKeyDashboard.Modules.Creator;

// Thumbnail maker, host side: frames from clips, imported images, the installed fonts, saving the finished
// picture and keeping projects (JSON) in DataDirectory\creator\projects. The canvas editor is in the page.
public sealed partial class CreatorModule
{
    private const long MaxImageBytes = 25L * 1024 * 1024;
    private const long MaxThumbBytes = 2L * 1024 * 1024;
    private const int MaxProjectChars = 48 * 1024 * 1024;

    private string ProjectDir => Path.Combine(_dataDir, "projects");

    /// <summary>One frame of a clip as a JPEG data URL (at most 1920 pixels wide).</summary>
    private void GrabFrame(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        string purpose = ModuleContext.GetString(p, "purpose");
        double time = Math.Max(0, ModuleContext.GetDouble(p, "time"));
        if (!File.Exists(path) || !HasExt(path, VideoExt)) { _ctx.Toast("Open a video first.", "error"); return; }
        if (!_ff.Ready) { _ctx.Toast("ffmpeg is not installed yet.", "error"); return; }
        _ = Task.Run(async () =>
        {
            string dir = Path.Combine(_workRoot, "frame-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "frame.jpg");
                var (code, _, err) = await _ff.RunAsync(new[]
                {
                    "-hide_banner", "-loglevel", "error", "-ss", F(time), "-i", path, "-frames:v", "1",
                    "-vf", "scale='min(1920,iw)':-2", "-q:v", "2", "-y", file
                }, TimeSpan.FromSeconds(60), _cts.Token);
                if (code != 0 || !File.Exists(file)) throw new InvalidOperationException(LastLine(err));
                byte[] bytes = await File.ReadAllBytesAsync(file, _cts.Token);
                _ctx.Post("creator.image", new
                {
                    purpose,
                    name = $"{Path.GetFileNameWithoutExtension(path)} at {CreatorText.Clock(time, time >= 3600)}",
                    dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(bytes)
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not grab the frame: " + ex.Message, "error");
                _ctx.Post("creator.image", new { purpose, error = ex.Message });
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });
    }

    /// <summary>An image file as a data URL, for the canvas.</summary>
    private void ImportImage(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        string purpose = ModuleContext.GetString(p, "purpose");
        _ = Task.Run(() =>
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || !HasExt(path, ImageExt)) throw new InvalidOperationException("Choose a PNG, JPG, WebP, BMP or GIF image.");
                if (file.Length > MaxImageBytes) throw new InvalidOperationException("That image is larger than 25 MB.");
                string mime = file.Extension.ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    ".bmp" => "image/bmp",
                    ".gif" => "image/gif",
                    _ => "image/jpeg"
                };
                _ctx.Post("creator.image", new { purpose, name = file.Name, dataUrl = $"data:{mime};base64," + Convert.ToBase64String(File.ReadAllBytes(path)) });
            }
            catch (Exception ex)
            {
                _ctx.Toast(ex.Message, "error");
                _ctx.Post("creator.image", new { purpose, error = ex.Message });
            }
        });
    }

    private void PostFonts()
    {
        _ = Task.Run(() =>
        {
            List<string> names;
            try
            {
                names = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Where(n => n.Length > 0 && !n.Contains('#'))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Take(600).ToList();
            }
            catch
            {
                names = new List<string> { "Arial", "Arial Black", "Impact", "Segoe UI", "Verdana" };
            }
            _ctx.Post("creator.fonts", new { names });
        });
    }

    /// <summary>Saves the finished thumbnail (PNG or JPEG bytes from the page) into the captures folder.</summary>
    private void ExportThumbnail(JsonElement p)
    {
        string data = ModuleContext.GetString(p, "data");
        string format = ModuleContext.GetString(p, "format") == "jpg" ? "jpg" : "png";
        string name = CreatorText.SafeName(ModuleContext.GetString(p, "name"));
        string folder = _folder;
        _ = Task.Run(() =>
        {
            try
            {
                if (data.Length == 0 || data.Length > MaxThumbBytes * 2) throw new InvalidOperationException("The picture is larger than 2 MB.");
                byte[] bytes = Convert.FromBase64String(data);
                bool png = bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
                bool jpg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
                if (format == "png" ? !png : !jpg) throw new InvalidOperationException("The picture data is not a valid image.");
                if (bytes.Length > MaxThumbBytes) throw new InvalidOperationException("The picture is larger than 2 MB (YouTube's limit).");
                Directory.CreateDirectory(folder);
                string file = ReplayBuffer.UniquePath(folder, $"Thumbnail {(name.Length > 0 ? name + " " : "")}{DateTime.Now:yyyy-MM-dd HH-mm-ss}", "." + format);
                File.WriteAllBytes(file, bytes);
                _ctx.Post("creator.thumbSaved", new { path = file, name = Path.GetFileName(file), size = bytes.Length });
                _ctx.Toast($"Saved {Path.GetFileName(file)}.", "success");
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not save the thumbnail: " + ex.Message, "error");
            }
        });
    }

    // ---------- Projects ----------

    private string? ProjectPath(string name)
    {
        string safe = CreatorText.SafeName(name, 80);
        return safe.Length == 0 ? null : Path.Combine(ProjectDir, safe + ".json");
    }

    private void PostProjects()
    {
        _ = Task.Run(() =>
        {
            try
            {
                var list = Directory.Exists(ProjectDir)
                    ? new DirectoryInfo(ProjectDir).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(200)
                        .Select(f => new { name = Path.GetFileNameWithoutExtension(f.Name), modified = f.LastWriteTime, size = f.Length }).ToList()
                    : new();
                _ctx.Post("creator.projects", new { items = list });
            }
            catch
            {
                _ctx.Post("creator.projects", new { items = Array.Empty<object>() });
            }
        });
    }

    private void SaveProject(JsonElement p)
    {
        string name = ModuleContext.GetString(p, "name");
        string json = ModuleContext.GetString(p, "json");
        string? file = ProjectPath(name);
        if (file == null) { _ctx.Toast("Give the project a name.", "error"); return; }
        if (json.Length == 0 || json.Length > MaxProjectChars) { _ctx.Toast("The project is too large to save (use smaller images).", "error"); return; }
        _ = Task.Run(() =>
        {
            try
            {
                using (JsonDocument.Parse(json)) { }
                Directory.CreateDirectory(ProjectDir);
                string temp = file + ".part";
                File.WriteAllText(temp, json, Utf8NoBom);
                File.Move(temp, file, overwrite: true);
                _ctx.Post("creator.projectSaved", new { name = Path.GetFileNameWithoutExtension(file) });
                _ctx.Toast($"Project \"{Path.GetFileNameWithoutExtension(file)}\" saved.", "success");
                PostProjects();
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not save the project: " + ex.Message, "error");
            }
        });
    }

    private void LoadProject(string name)
    {
        string? file = ProjectPath(name);
        _ = Task.Run(() =>
        {
            try
            {
                if (file == null || !File.Exists(file)) throw new InvalidOperationException("That project is no longer there.");
                if (new FileInfo(file).Length > MaxProjectChars * 2L) throw new InvalidOperationException("That project file is too large.");
                _ctx.Post("creator.project", new { name = Path.GetFileNameWithoutExtension(file), json = File.ReadAllText(file) });
            }
            catch (Exception ex)
            {
                _ctx.Toast(ex.Message, "error");
            }
        });
    }

    private void DeleteProject(string name)
    {
        string? file = ProjectPath(name);
        try { if (file != null) File.Delete(file); } catch (Exception ex) { _ctx.Toast(ex.Message, "error"); }
        PostProjects();
    }
}
