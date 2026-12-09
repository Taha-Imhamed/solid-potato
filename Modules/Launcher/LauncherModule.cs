using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using MultiKeyDashboard.Modules.Games;

namespace MultiKeyDashboard.Modules.Launcher;

internal sealed class LauncherItem
{
    public string Id { get; set; } = "";
    /// <summary>app, website, folder or file.</summary>
    public string Type { get; set; } = "app";
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string Args { get; set; } = "";
    public string GroupId { get; set; } = "";
}

internal sealed class LauncherGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "folder";
}

internal sealed class RecentEntry
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string Args { get; set; } = "";
    public string IconSource { get; set; } = "";
    public string? IconUrl { get; set; }
    public string Glyph { get; set; } = "app-window";
    public int Count { get; set; }
    public DateTime LastUsed { get; set; }
}

internal sealed class LauncherSettings
{
    public List<LauncherItem> Items { get; set; } = new();
    public List<LauncherGroup> Groups { get; set; } = new();
    public List<RecentEntry> Recent { get; set; } = new();
    public string Hotkey { get; set; } = "Ctrl+Alt+Space";
    public bool HotkeyEnabled { get; set; } = true;
    public bool GroupsSeeded { get; set; }
}

/// <summary>
/// The Launcher: favourites (apps, websites, folders, files) in groups, recently used, and a quick-search
/// popup on a global hotkey that also finds Start Menu apps, Store apps and games.
/// </summary>
public sealed class LauncherModule : IAppModule
{
    private const int MaxRecent = 24;
    private static readonly TimeSpan CatalogMaxAge = TimeSpan.FromMinutes(10);

    private ModuleContext _ctx = null!;
    private LauncherSettings _settings = new();
    private GlobalHotkey? _hotkey;
    private string? _hotkeyError;
    private SearchPopup? _popup;
    private ShellIconCache _shellIcons = null!;
    private DispatcherTimer? _postTimer;
    private List<CatalogApp> _catalog = new();
    private List<SearchItem> _catalogItems = new();
    private DateTime _catalogBuilt = DateTime.MinValue;
    private bool _catalogBuilding;
    private bool _catalogIconsQueued;
    private readonly Dictionary<string, SearchItem> _lastResults = new(StringComparer.Ordinal);
    private readonly HashSet<string> _iconJobs = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public string Id => "launcher";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<LauncherSettings>();
        _shellIcons = new ShellIconCache(context.IconsDirectory, "launcher");

        if (!_settings.GroupsSeeded)
        {
            _settings.Groups = new List<LauncherGroup>
            {
                new() { Id = "work", Name = "Work", Icon = "briefcase" },
                new() { Id = "school", Name = "School", Icon = "graduation-cap" },
                new() { Id = "gaming", Name = "Gaming", Icon = "gamepad-2" },
                new() { Id = "streaming", Name = "Streaming", Icon = "video" }
            };
            _settings.GroupsSeeded = true;
            context.SaveSettings(_settings);
        }

        _postTimer = new DispatcherTimer(DispatcherPriority.Background, context.Dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
        _postTimer.Tick += (_, _) =>
        {
            _postTimer!.Stop();
            PostState();
        };

        try
        {
            _hotkey = new GlobalHotkey();
            _hotkey.Pressed += TogglePopup;
            ApplyHotkey();
        }
        catch (Exception ex)
        {
            _hotkeyError = "Hotkey unavailable: " + ex.Message;
        }

        context.Icons.FaviconReady += OnFaviconReady;
        GameCatalog.Changed += OnGamesChanged;

        context.RegisterAction("launcher.group", target =>
        {
            if (string.IsNullOrWhiteSpace(target)) return "No group selected.";
            _ctx.OnUi(() => LaunchGroup(target));
            return null;
        });
        context.RegisterAction("launcher.search", _ =>
        {
            _ctx.OnUi(() => ShowPopup(""));
            return null;
        });
        context.RegisterAction("launcher.open", target =>
        {
            if (string.IsNullOrWhiteSpace(target)) return "Nothing to open.";
            _ctx.OnUi(() => OpenRaw(target, "", target, "open"));
            return null;
        });

        // The Start Menu / Store app list is built in the background.
        _ = RefreshCatalogAsync();
    }

    public void OnPageReady() => PostState();

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostState();
                break;
            case "add":
            case "update":
                SaveItem(payload, type == "update");
                break;
            case "remove":
                _settings.Items.RemoveAll(i => i.Id == ModuleContext.GetString(payload, "id"));
                Save();
                break;
            case "reorder":
                Reorder(payload);
                break;
            case "open":
                OpenFavourite(ModuleContext.GetString(payload, "id"));
                break;
            case "browse":
                Browse(ModuleContext.GetString(payload, "kind"));
                break;
            case "apps":
                SendApps();
                break;
            case "addApp":
                AddCatalogApp(ModuleContext.GetString(payload, "key"), ModuleContext.GetString(payload, "groupId"));
                break;
            case "groupAdd":
                AddGroup(ModuleContext.GetString(payload, "name"));
                break;
            case "groupRename":
                RenameGroup(ModuleContext.GetString(payload, "id"), ModuleContext.GetString(payload, "name"));
                break;
            case "groupDelete":
                DeleteGroup(ModuleContext.GetString(payload, "id"));
                break;
            case "groupLaunch":
                LaunchGroup(ModuleContext.GetString(payload, "id"));
                break;
            case "query":
                Query(ModuleContext.GetString(payload, "q"), ModuleContext.GetInt(payload, "seq"));
                break;
            case "openResult":
                OpenResult(ModuleContext.GetString(payload, "key"));
                break;
            case "openRecent":
                OpenRecent(ModuleContext.GetString(payload, "key"));
                break;
            case "clearRecent":
                _settings.Recent.Clear();
                Save();
                break;
            case "setHotkey":
                SetHotkey(ModuleContext.GetString(payload, "combo"));
                break;
            case "setHotkeyEnabled":
                _settings.HotkeyEnabled = ModuleContext.GetBool(payload, "enabled");
                ApplyHotkey();
                Save();
                break;
            case "openPopup":
                ShowPopup(ModuleContext.GetString(payload, "query"));
                break;
            case "closePopup":
                _popup?.HidePopup();
                PostPopupState();
                break;
            case "popupState":
                PostPopupState();
                break;
        }
    }

    // ---------- State to the page ----------

    private void Save()
    {
        _ctx.SaveSettings(_settings);
        PostState();
    }

    private void SchedulePost()
    {
        if (_disposed || _postTimer == null) return;
        _postTimer.Stop();
        _postTimer.Start();
    }

    private void PostState()
    {
        if (_disposed) return;
        var items = _settings.Items.Select(i => new
        {
            i.Id,
            i.Type,
            i.Name,
            i.Target,
            i.Args,
            i.GroupId,
            IconUrl = ItemIconUrl(i),
            Glyph = ItemGlyph(i),
            Bind = BindFor(i)
        }).ToList();

        var recent = _settings.Recent
            .OrderByDescending(r => r.LastUsed)
            .Select(r => new
            {
                r.Key,
                r.Title,
                r.Kind,
                r.Target,
                IconUrl = r.IconUrl ?? (r.IconSource.Length > 0 ? _shellIcons.TryGetUrl(r.IconSource) : null),
                r.Glyph,
                r.Count,
                LastUsed = new DateTimeOffset(DateTime.SpecifyKind(r.LastUsed, DateTimeKind.Utc)).ToUnixTimeMilliseconds()
            }).ToList();

        _ctx.Post("launcher.state", new
        {
            items,
            groups = _settings.Groups,
            recent,
            hotkey = new
            {
                combo = _settings.Hotkey,
                enabled = _settings.HotkeyEnabled,
                registered = _hotkey?.Current != null,
                error = _hotkeyError
            },
            catalog = new { ready = _catalogBuilt != DateTime.MinValue, count = _catalog.Count, games = GameCatalog.Games.Count }
        });
    }

    private void PostPopupState() => _ctx.Post("launcher.popup", new { open = _popup?.IsOpen ?? false });

    private string? ItemIconUrl(LauncherItem item)
    {
        string target = Environment.ExpandEnvironmentVariables(item.Target);
        if (item.Type == "website") return _ctx.Icons.GetAutoIconUrl("open", NormalizeUrl(target));
        if (item.Type == "app" && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            string? url = _ctx.Icons.GetAutoIconUrl("launch", target);
            if (url != null) return url;
        }
        return ShellIconUrl(target);
    }

    /// <summary>The cached shell icon URL, or null while it is being made (a state post follows).</summary>
    private string? ShellIconUrl(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        string? url = _shellIcons.TryGetUrl(source);
        if (url != null) return url;
        if (_iconJobs.Add(source))
        {
            _ = _shellIcons.EnsureUrlAsync(source).ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion && t.Result != null) _ctx.OnUi(SchedulePost);
            }, TaskScheduler.Default);
        }
        return null;
    }

    private static string ItemGlyph(LauncherItem item) => item.Type switch
    {
        "website" => "globe",
        "folder" => "folder",
        "file" => "file",
        _ => "app-window"
    };

    /// <summary>The macro action a "Bind to key" button presets: built-in launch/open where they work, else launcher.open.</summary>
    private static object BindFor(LauncherItem item)
    {
        string target = item.Target.Trim();
        if (item.Type == "website") return new { type = "open", target = NormalizeUrl(target) };
        if (item.Type == "app" && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(item.Args))
        {
            return new { type = "launch", target };
        }
        if ((item.Type is "folder" or "file" || target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return new { type = "open", target };
        }
        return new { type = "launcher.open", target };
    }

    // ---------- Favourites ----------

    private void SaveItem(JsonElement payload, bool update)
    {
        string type = ModuleContext.GetString(payload, "type");
        string name = ModuleContext.GetString(payload, "name").Trim();
        string target = ModuleContext.GetString(payload, "target").Trim().Trim('"');
        string args = ModuleContext.GetString(payload, "args").Trim();
        string groupId = ModuleContext.GetString(payload, "groupId");

        if (type is not ("app" or "website" or "folder" or "file")) type = "app";
        if (target.Length == 0)
        {
            _ctx.Toast("Enter a path or URL.", "error");
            return;
        }
        if (type == "website") target = NormalizeUrl(target);
        if (name.Length == 0) name = SuggestName(type, target);
        if (_settings.Groups.All(g => g.Id != groupId)) groupId = "";

        if (type != "website" && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            string expanded = Environment.ExpandEnvironmentVariables(target);
            bool exists = type == "folder" ? Directory.Exists(expanded) : File.Exists(expanded) || Directory.Exists(expanded);
            if (!exists) _ctx.Toast($"Saved, but \"{target}\" was not found on this PC.", "error");
        }

        if (update)
        {
            var item = _settings.Items.FirstOrDefault(i => i.Id == ModuleContext.GetString(payload, "id"));
            if (item == null) return;
            item.Type = type;
            item.Name = name;
            item.Target = target;
            item.Args = args;
            item.GroupId = groupId;
            _ctx.Toast($"Updated {name}.", "success");
        }
        else
        {
            _settings.Items.Add(new LauncherItem { Id = NewId(), Type = type, Name = name, Target = target, Args = args, GroupId = groupId });
            _ctx.Toast($"Added {name}.", "success");
        }
        Save();
    }

    private void Reorder(JsonElement payload)
    {
        if (!payload.TryGetProperty("ids", out var idsElement) || idsElement.ValueKind != JsonValueKind.Array) return;
        var order = idsElement.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
        _settings.Items = _settings.Items
            .OrderBy(i =>
            {
                int index = order.IndexOf(i.Id);
                return index < 0 ? int.MaxValue : index;
            })
            .ToList();
        Save();
    }

    private void AddCatalogApp(string key, string groupId)
    {
        var app = _catalog.FirstOrDefault(a => a.Key == key);
        if (app == null)
        {
            _ctx.Toast("That app is no longer installed.", "error");
            return;
        }
        if (_settings.Groups.All(g => g.Id != groupId)) groupId = "";
        string target = app.ExePath ?? app.Target;
        if (_settings.Items.Any(i => i.Target.Equals(target, StringComparison.OrdinalIgnoreCase) && i.GroupId == groupId))
        {
            _ctx.Toast($"{app.Name} is already in your favourites.", "info");
            return;
        }
        _settings.Items.Add(new LauncherItem
        {
            Id = NewId(),
            Type = target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? "file" : "app",
            Name = app.Name,
            Target = target,
            GroupId = groupId
        });
        _ctx.Toast($"Added {app.Name}.", "success");
        Save();
    }

    private void OpenFavourite(string id)
    {
        var item = _settings.Items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        OpenItem(item);
    }

    private void OpenItem(LauncherItem item)
    {
        string target = item.Type == "website" ? NormalizeUrl(item.Target) : item.Target;
        OpenRaw(target, item.Args, item.Name, "favourite", "fav:" + item.Id, IconSourceFor(item), ItemIconUrl(item), ItemGlyph(item));
    }

    private string IconSourceFor(LauncherItem item)
    {
        if (item.Type != "website") return Environment.ExpandEnvironmentVariables(item.Target);
        string? url = _ctx.Icons.GetAutoIconUrl("open", NormalizeUrl(item.Target), fetchIfMissing: false);
        return LocalIconPath(url) ?? "";
    }

    /// <summary>Maps https://icons.local/x/y.png to the file on disk (not SVG: WPF cannot draw it).</summary>
    private string? LocalIconPath(string? url)
    {
        const string prefix = "https://" + IconService.HostName + "/";
        if (url == null || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string relative = Uri.UnescapeDataString(url[prefix.Length..]).Replace('/', Path.DirectorySeparatorChar);
        if (relative.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return null;
        string path = Path.Combine(_ctx.IconsDirectory, relative);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Opens anything as the normal user and records it in Recently used.</summary>
    private void OpenRaw(string target, string args, string title, string kind, string? key = null,
        string? iconSource = null, string? iconUrl = null, string glyph = "app-window")
    {
        string expanded = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        string? error = !string.IsNullOrWhiteSpace(args) && expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? UserLauncher.Start(expanded, args)
            : UserLauncher.Open(expanded);

        if (error != null)
        {
            _ctx.Toast($"Could not open {title}: {error}", "error");
            return;
        }
        if (kind == "web") return;
        RecordUse(key ?? "raw:" + expanded.ToLowerInvariant(), title, kind, expanded, args, iconSource ?? "", iconUrl, glyph);
    }

    private void RecordUse(string key, string title, string kind, string target, string args, string iconSource, string? iconUrl, string glyph)
    {
        var entry = _settings.Recent.FirstOrDefault(r => r.Key == key)
                    ?? _settings.Recent.FirstOrDefault(r => r.Target.Equals(target, StringComparison.OrdinalIgnoreCase) && r.Args == args);
        if (entry == null)
        {
            entry = new RecentEntry();
            _settings.Recent.Add(entry);
        }
        entry.Key = key;
        entry.Title = title;
        entry.Kind = kind;
        entry.Target = target;
        entry.Args = args;
        entry.IconSource = iconSource;
        entry.IconUrl = iconUrl;
        entry.Glyph = glyph;
        entry.Count++;
        entry.LastUsed = DateTime.UtcNow;

        _settings.Recent = _settings.Recent.OrderByDescending(r => r.LastUsed).Take(MaxRecent).ToList();
        Save();
    }

    private void OpenRecent(string key)
    {
        var entry = _settings.Recent.FirstOrDefault(r => r.Key == key);
        if (entry == null) return;
        if (entry.Kind == "group" && entry.Key.StartsWith("group:", StringComparison.Ordinal))
        {
            LaunchGroup(entry.Key[6..]);
            return;
        }
        OpenRaw(entry.Target, entry.Args, entry.Title, entry.Kind, entry.Key, entry.IconSource, entry.IconUrl, entry.Glyph);
    }

    // ---------- Groups ----------

    private void AddGroup(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        _settings.Groups.Add(new LauncherGroup { Id = NewId(), Name = name, Icon = "folder" });
        Save();
    }

    private void RenameGroup(string id, string name)
    {
        var group = _settings.Groups.FirstOrDefault(g => g.Id == id);
        name = name.Trim();
        if (group == null || name.Length == 0) return;
        group.Name = name;
        Save();
    }

    private void DeleteGroup(string id)
    {
        if (_settings.Groups.RemoveAll(g => g.Id == id) == 0) return;
        foreach (var item in _settings.Items.Where(i => i.GroupId == id)) item.GroupId = "";
        Save();
    }

    /// <summary>Opens every item of a group, 700 ms apart so apps don't fight for focus or disk.</summary>
    private void LaunchGroup(string id)
    {
        var group = _settings.Groups.FirstOrDefault(g => g.Id == id || g.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (group == null)
        {
            _ctx.Toast("That launcher group no longer exists.", "error");
            return;
        }
        var items = _settings.Items.Where(i => i.GroupId == group.Id).ToList();
        if (items.Count == 0)
        {
            _ctx.Toast($"{group.Name} has no items yet.", "info");
            return;
        }

        _ctx.Toast($"Launching {group.Name} ({items.Count} item{(items.Count == 1 ? "" : "s")})", "info");
        RecordUse("group:" + group.Id, group.Name, "group", "", "", "", null, group.Icon);
        _ = Task.Run(async () =>
        {
            var errors = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) await Task.Delay(700).ConfigureAwait(false);
                var item = items[i];
                string target = Environment.ExpandEnvironmentVariables(item.Type == "website" ? NormalizeUrl(item.Target) : item.Target);
                string? error = !string.IsNullOrWhiteSpace(item.Args) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? UserLauncher.Start(target, item.Args)
                    : UserLauncher.Open(target);
                if (error != null) errors.Add($"{item.Name}: {error}");
            }
            if (errors.Count > 0) _ctx.Toast("Some items did not open. " + string.Join("; ", errors), "error");
        });
    }

    // ---------- Browse ----------

    private void Browse(string kind)
    {
        string? path = null;
        if (kind == "folder")
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder" };
            if (dialog.ShowDialog(_ctx.MainWindow) == true) path = dialog.FolderName;
        }
        else
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = kind == "app" ? "Choose a program" : "Choose a file",
                Filter = kind == "app" ? "Programs (*.exe)|*.exe|Shortcuts (*.lnk)|*.lnk|All files (*.*)|*.*" : "All files (*.*)|*.*",
                CheckFileExists = true,
                DereferenceLinks = kind == "app"
            };
            if (dialog.ShowDialog(_ctx.MainWindow) == true) path = dialog.FileName;
        }
        if (path == null) return;
        string type = kind is "folder" or "file" ? kind : "app";
        _ctx.Post("launcher.browsed", new { kind = type, path, name = SuggestName(type, path) });
    }

    private static string SuggestName(string type, string target)
    {
        try
        {
            if (type == "website")
            {
                var uri = IconService.ToWebUri(target);
                if (uri == null) return target;
                string host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
                string first = host.Split('.')[0];
                return first.Length == 0 ? host : char.ToUpperInvariant(first[0]) + first[1..];
            }
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return target;
            string expanded = Environment.ExpandEnvironmentVariables(target);
            if (type == "app" && expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(expanded))
            {
                var info = FileVersionInfo.GetVersionInfo(expanded);
                string? described = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
                if (!string.IsNullOrWhiteSpace(described) && described.Length <= 40) return described.Trim();
            }
            string name = type == "folder" ? Path.GetFileName(expanded.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(expanded);
            return string.IsNullOrEmpty(name) ? expanded : name;
        }
        catch
        {
            return target;
        }
    }

    // ---------- Installed apps catalog ----------

    private async Task RefreshCatalogAsync()
    {
        if (_catalogBuilding) return;
        _catalogBuilding = true;
        try
        {
            var apps = await AppCatalog.BuildAsync().ConfigureAwait(false);
            var items = apps.Select(a => new SearchItem
            {
                Key = a.Key,
                Title = a.Name,
                Subtitle = a.Kind == "store" ? "Microsoft Store app" : a.Detail,
                Kind = a.Kind,
                Target = a.Target,
                IconSource = a.IconSource,
                Glyph = "app-window",
                Keywords = a.ExePath != null ? Path.GetFileNameWithoutExtension(a.ExePath) : "",
                Dedupe = a.ExePath
            }).ToList();

            _ctx.OnUi(() =>
            {
                _catalog = apps;
                _catalogItems = items;
                _catalogBuilt = DateTime.UtcNow;
                _catalogBuilding = false;
                SchedulePost();
                if (_catalogIconsQueued) SendApps();
            });
        }
        catch
        {
            _catalogBuilding = false;
        }
    }

    /// <summary>Sends the installed apps to the picker, rendering their icons in the background.</summary>
    private void SendApps()
    {
        if (_catalogBuilt == DateTime.MinValue)
        {
            _catalogIconsQueued = true;
            _ctx.Post("launcher.apps", new { ready = false, apps = Array.Empty<object>() });
            return;
        }

        _ctx.Post("launcher.apps", new
        {
            ready = true,
            apps = _catalog.Select(a => new
            {
                a.Key,
                a.Name,
                a.Kind,
                Detail = a.Kind == "store" ? "Microsoft Store app" : a.Detail,
                IconUrl = _shellIcons.TryGetUrl(a.IconSource)
            })
        });

        if (_catalogIconsQueued && _catalog.All(a => _shellIcons.TryGetUrl(a.IconSource) != null)) return;
        _catalogIconsQueued = true;
        var missing = _catalog.Where(a => _shellIcons.TryGetUrl(a.IconSource) == null).ToList();
        if (missing.Count == 0) return;
        _ = Task.Run(async () =>
        {
            var icons = new Dictionary<string, string>();
            foreach (var app in missing)
            {
                if (_disposed) return;
                string? url = await _shellIcons.EnsureUrlAsync(app.IconSource).ConfigureAwait(false);
                if (url != null) icons[app.Key] = url;
                if (icons.Count >= 40)
                {
                    _ctx.Post("launcher.appIcons", new Dictionary<string, string>(icons));
                    icons.Clear();
                }
            }
            if (icons.Count > 0) _ctx.Post("launcher.appIcons", icons);
        });
    }

    // ---------- Search ----------

    private IEnumerable<SearchItem> AllSearchItems()
    {
        foreach (var item in _settings.Items)
        {
            string target = item.Type == "website" ? NormalizeUrl(item.Target) : Environment.ExpandEnvironmentVariables(item.Target);
            var group = _settings.Groups.FirstOrDefault(g => g.Id == item.GroupId);
            yield return new SearchItem
            {
                Key = "fav:" + item.Id,
                Title = item.Name,
                Subtitle = (group != null ? group.Name + " · " : "") + FriendlyTarget(item),
                Kind = "favourite",
                Target = target,
                Args = item.Args,
                IconSource = IconSourceFor(item),
                IconUrl = ItemIconUrl(item),
                Glyph = ItemGlyph(item),
                Keywords = item.Type == "website" ? (IconService.ToWebUri(target)?.Host ?? "") : Path.GetFileNameWithoutExtension(target),
                BaseBoost = 120
            };
        }

        foreach (var group in _settings.Groups)
        {
            int count = _settings.Items.Count(i => i.GroupId == group.Id);
            if (count == 0) continue;
            yield return new SearchItem
            {
                Key = "group:" + group.Id,
                Title = group.Name,
                Subtitle = $"Launch all {count} item{(count == 1 ? "" : "s")} in this group",
                Kind = "group",
                Glyph = group.Icon,
                Keywords = "group launch all",
                BaseBoost = 40
            };
        }

        foreach (var game in GameCatalog.Games)
        {
            yield return new SearchItem
            {
                Key = "game:" + game.Id,
                Title = game.Name,
                Subtitle = GameCatalog.PlatformLabel(game.Platform) + " game",
                Kind = "game",
                Target = game.LaunchUri,
                IconSource = game.IconFile ?? game.CoverFile ?? game.ExePath ?? "",
                IconUrl = game.IconUrl ?? game.CoverUrl,
                Glyph = "gamepad-2",
                Keywords = GameCatalog.PlatformLabel(game.Platform) + " game",
                BaseBoost = 30
            };
        }

        foreach (var item in _catalogItems) yield return item;
    }

    private Dictionary<string, (int Count, DateTime Last)> Usage()
    {
        var usage = new Dictionary<string, (int, DateTime)>(StringComparer.Ordinal);
        foreach (var r in _settings.Recent)
        {
            if (r.Target.Length > 0) usage[r.Target.ToLowerInvariant()] = (r.Count, r.LastUsed);
        }
        return usage;
    }

    private List<SearchItem> Search(string query)
    {
        if (DateTime.UtcNow - _catalogBuilt > CatalogMaxAge) _ = RefreshCatalogAsync();
        var results = SearchRanking.Rank(AllSearchItems(), query, Usage(), 12);
        foreach (var r in results) _lastResults[r.Key] = r;
        return results;
    }

    /// <summary>What the popup shows before typing: recently used, then favourites.</summary>
    private List<SearchItem> DefaultItems()
    {
        var list = new List<SearchItem>();
        foreach (var r in _settings.Recent.OrderByDescending(r => r.LastUsed).Take(5))
        {
            list.Add(new SearchItem
            {
                Key = r.Key,
                Title = r.Title,
                Subtitle = r.Kind == "group" ? "Launch group" : FriendlyRecent(r),
                Kind = r.Kind == "favourite" ? "favourite" : r.Kind,
                Target = r.Target,
                Args = r.Args,
                IconSource = r.IconSource,
                IconUrl = r.IconUrl,
                Glyph = r.Glyph,
                IsRecent = true
            });
        }
        foreach (var fav in AllSearchItems().Where(i => i.Kind == "favourite"))
        {
            if (list.Count >= 7) break;
            if (list.Any(l => l.Key == fav.Key || l.Target.Equals(fav.Target, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(fav);
        }
        foreach (var item in list) _lastResults[item.Key] = item;
        return list;
    }

    private void Query(string q, int seq)
    {
        var results = Search(q);
        _ctx.Post("launcher.results", new
        {
            seq,
            q,
            results = results.Select(r => new
            {
                r.Key,
                r.Title,
                r.Subtitle,
                r.Kind,
                IconUrl = r.IconUrl ?? (r.IconSource.Length > 0 && r.Kind is "app" or "store" or "path" ? ShellIconUrl(r.IconSource) : null),
                r.Glyph
            })
        });
    }

    private void OpenResult(string key)
    {
        if (!_lastResults.TryGetValue(key, out var item)) return;
        OpenSearchItem(item);
    }

    private void OpenSearchItem(SearchItem item)
    {
        if (item.Kind == "group" && item.Key.StartsWith("group:", StringComparison.Ordinal))
        {
            LaunchGroup(item.Key[6..]);
            return;
        }
        if (item.Kind == "game" && item.Key.StartsWith("game:", StringComparison.Ordinal))
        {
            // The Games module records "last launched" for its sort order.
            GamesModule.NotifyLaunched(item.Key[5..]);
        }
        OpenRaw(item.Target, item.Args, item.Title, item.Kind, item.Key, item.IconSource, item.IconUrl, item.Glyph);
    }

    // ---------- Popup + hotkey ----------

    private void TogglePopup()
    {
        if (_popup is { IsOpen: true }) _popup.HidePopup();
        else ShowPopup("");
    }

    private void ShowPopup(string query)
    {
        if (_disposed) return;
        _popup ??= new SearchPopup(Search, DefaultItems, item => _ctx.OnUi(() => OpenSearchItem(item)), _shellIcons);
        _popup.ShowPopup(query ?? "");
        if (DateTime.UtcNow - _catalogBuilt > CatalogMaxAge) _ = RefreshCatalogAsync();
        PostPopupState();
    }

    private void ApplyHotkey()
    {
        _hotkeyError = null;
        if (_hotkey == null) return;
        if (!_settings.HotkeyEnabled)
        {
            _hotkey.Unregister();
            return;
        }
        _hotkeyError = _hotkey.Register(_settings.Hotkey);
    }

    private void SetHotkey(string combo)
    {
        if (!GlobalHotkey.TryParse(combo, out _, out _, out string normalized, out string? parseError))
        {
            _ctx.Toast(parseError ?? "Invalid shortcut.", "error");
            PostState();
            return;
        }
        string previous = _settings.Hotkey;
        _settings.Hotkey = normalized;
        _settings.HotkeyEnabled = true;
        ApplyHotkey();
        if (_hotkeyError != null)
        {
            _ctx.Toast(_hotkeyError, "error");
            // Keep the new choice visible with its error; restore the old one so search keeps working.
            string error = _hotkeyError;
            _settings.Hotkey = previous;
            ApplyHotkey();
            _hotkeyError = error + $" Still using {previous}.";
            if (_hotkey?.Current == null) _hotkeyError = error;
        }
        else
        {
            _ctx.Toast($"Quick search opens with {normalized}.", "success");
        }
        _ctx.SaveSettings(_settings);
        PostState();
    }

    // ---------- Events ----------

    private void OnFaviconReady(string host, string url) => _ctx.OnUi(SchedulePost);

    private void OnGamesChanged() => _ctx.OnUi(SchedulePost);

    // ---------- Helpers ----------

    private static string FriendlyRecent(RecentEntry r)
    {
        if (r.Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return "Microsoft Store app";
        if (r.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return "Start Menu shortcut";
        if (r.Target.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) || r.Target.StartsWith("com.epicgames", StringComparison.OrdinalIgnoreCase)) return "Game";
        return r.Target;
    }

    private static string FriendlyTarget(LauncherItem item)
    {
        string t = item.Target;
        if (t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return "Microsoft Store app";
        if (t.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return "Start Menu shortcut";
        return item.Type == "website" ? NormalizeUrl(t) : t;
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..10];

    private static string NormalizeUrl(string target)
    {
        string value = target.Trim();
        if (value.Length == 0) return value;
        if (!value.Contains("://", StringComparison.Ordinal) && !value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) value = "https://" + value;
        return value;
    }

    public void Dispose()
    {
        _disposed = true;
        try { _ctx.Icons.FaviconReady -= OnFaviconReady; } catch { }
        GameCatalog.Changed -= OnGamesChanged;
        _postTimer?.Stop();
        _hotkey?.Dispose();
        _hotkey = null;
        try { _popup?.Close(); } catch { }
        _popup = null;
    }
}
