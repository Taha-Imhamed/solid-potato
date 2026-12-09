using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using MultiKeyDashboard.Modules.Launcher;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// Cover art for the library, cached in IconsDirectory\games and served as https://icons.local/games/&lt;file&gt;.
/// Steam: CDN box art (600x900), local library cache, then the CDN / local header. Xbox: the package's splash
/// screen and logo. Epic and manual games: the exe icon on a styled placeholder. Downloads run in the
/// background, three at a time.
/// </summary>
internal sealed class CoverArt : IDisposable
{
    private const string UrlPrefix = "https://" + IconService.HostName + "/games/";
    private static readonly TimeSpan RetryFailedAfter = TimeSpan.FromDays(3);

    private readonly string _dir;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(3);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new();
    private readonly CancellationTokenSource _cts = new();

    /// <summary>Raised on a background thread when a game's art is ready.</summary>
    public event Action<GameEntry>? Updated;

    public CoverArt(string iconsRoot)
    {
        _dir = Path.Combine(iconsRoot, "games");
        Directory.CreateDirectory(_dir);
        _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) MultiKeyDashboard/1.0");
    }

    /// <summary>Fills in art that is already cached; returns true when something still needs fetching.</summary>
    public bool ApplyCached(GameEntry game)
    {
        switch (game.Platform)
        {
            case "steam":
            {
                string appId = game.Id[6..];
                if (Use(game, $"steam-{appId}-p.jpg", "portrait")) return false;
                if (Use(game, $"steam-{appId}-h.jpg", "landscape")) return false;
                return !RecentlyFailed($"steam-{appId}");
            }
            case "xbox":
            {
                // Package files are local: copy them now (cheap).
                string hash = ShellImage.Hash(game.Id);
                if (game.CoverFile != null && File.Exists(game.CoverFile))
                {
                    CopyInto(game.CoverFile, $"xbox-{hash}-s{Path.GetExtension(game.CoverFile)}", out string file);
                    Use(game, file, "landscape");
                }
                else
                {
                    game.CoverFile = null;
                }
                if (game.IconFile != null && File.Exists(game.IconFile))
                {
                    CopyInto(game.IconFile, $"xbox-{hash}-l{Path.GetExtension(game.IconFile)}", out string file);
                    game.IconUrl = UrlPrefix + Uri.EscapeDataString(file);
                    game.IconFile = Path.Combine(_dir, file);
                    if (game.CoverUrl == null) game.CoverKind = "icon";
                    return false;
                }
                game.IconFile = null;
                return game.ExePath != null && !UseIcon(game);
            }
            default:
                return game.ExePath != null && !UseIcon(game);
        }
    }

    /// <summary>Fetches the missing art in the background.</summary>
    public void Fetch(GameEntry game)
    {
        if (!_inFlight.TryAdd(game.Id, 0)) return;
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                bool changed = game.Platform == "steam" ? await FetchSteamAsync(game).ConfigureAwait(false) : await RenderIconAsync(game).ConfigureAwait(false);
                if (changed) Updated?.Invoke(game);
            }
            catch
            {
                // Leave the placeholder.
            }
            finally
            {
                _gate.Release();
                _inFlight.TryRemove(game.Id, out _);
            }
        });
    }

    private async Task<bool> FetchSteamAsync(GameEntry game)
    {
        string appId = game.Id[6..];
        string portrait = $"steam-{appId}-p.jpg";
        string header = $"steam-{appId}-h.jpg";

        if (await DownloadAsync($"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900.jpg", portrait).ConfigureAwait(false)
            || CopyFromSteamCache(appId, "library_600x900", portrait))
        {
            return Use(game, portrait, "portrait");
        }
        if (await DownloadAsync($"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg", header).ConfigureAwait(false)
            || CopyFromSteamCache(appId, "header", header))
        {
            return Use(game, header, "landscape");
        }

        try { File.WriteAllText(Path.Combine(_dir, $"steam-{appId}.none"), DateTime.UtcNow.ToString("o")); } catch { }
        return false;
    }

    /// <summary>Steam's own cache: appcache\librarycache\&lt;appid&gt;\...\library_600x900.jpg (new) or &lt;appid&gt;_library_600x900.jpg (old).</summary>
    private bool CopyFromSteamCache(string appId, string stem, string targetFile)
    {
        try
        {
            string? steam = GameLibrary.FindSteamPath();
            if (steam == null) return false;
            string cache = Path.Combine(steam, "appcache", "librarycache");
            string? found = null;
            string folder = Path.Combine(cache, appId);
            if (Directory.Exists(folder))
            {
                found = Directory.EnumerateFiles(folder, stem + "*.jpg", SearchOption.AllDirectories)
                    .OrderBy(f => f.Contains("_2x", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault();
            }
            if (found == null)
            {
                string old = Path.Combine(cache, $"{appId}_{stem}.jpg");
                if (File.Exists(old)) found = old;
            }
            if (found == null) return false;
            File.Copy(found, Path.Combine(_dir, targetFile), overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> DownloadAsync(string url, string file)
    {
        try
        {
            using var response = await _http.GetAsync(url, _cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            byte[] data = await response.Content.ReadAsByteArrayAsync(_cts.Token).ConfigureAwait(false);
            if (data.Length < 1024 || data[0] != 0xFF || data[1] != 0xD8) return false; // must be a real JPEG
            string path = Path.Combine(_dir, file);
            await File.WriteAllBytesAsync(path + ".tmp", data, _cts.Token).ConfigureAwait(false);
            File.Move(path + ".tmp", path, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Renders the exe's large icon (256 px) into the served folder.</summary>
    private async Task<bool> RenderIconAsync(GameEntry game)
    {
        if (game.ExePath == null) return false;
        string file = $"icon-{ShellImage.Hash(game.ExePath)}.png";
        string path = Path.Combine(_dir, file);
        if (!File.Exists(path))
        {
            string exe = game.ExePath;
            var image = await StaWorker.Shared.Run(() => ShellImage.Get(exe, 256)).ConfigureAwait(false);
            if (image == null) return false;
            ShellImage.SavePng(image, path);
        }
        return UseIcon(game);
    }

    private bool UseIcon(GameEntry game)
    {
        if (game.ExePath == null) return false;
        string file = $"icon-{ShellImage.Hash(game.ExePath)}.png";
        string path = Path.Combine(_dir, file);
        if (!File.Exists(path)) return false;
        game.IconUrl = UrlPrefix + Uri.EscapeDataString(file);
        game.IconFile = path;
        if (game.CoverUrl == null) game.CoverKind = "icon";
        return true;
    }

    private bool Use(GameEntry game, string file, string kind)
    {
        string path = Path.Combine(_dir, file);
        if (!File.Exists(path)) return false;
        game.CoverUrl = UrlPrefix + Uri.EscapeDataString(file);
        game.CoverFile = path;
        game.CoverKind = kind;
        return true;
    }

    private bool RecentlyFailed(string stem)
    {
        try
        {
            string marker = Path.Combine(_dir, stem + ".none");
            return File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < RetryFailedAfter;
        }
        catch
        {
            return false;
        }
    }

    private void CopyInto(string source, string file, out string name)
    {
        name = file;
        try
        {
            string path = Path.Combine(_dir, file);
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < File.GetLastWriteTimeUtc(source)) File.Copy(source, path, overwrite: true);
        }
        catch
        {
            // Keep any older copy.
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _http.Dispose();
    }
}
