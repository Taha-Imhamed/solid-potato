using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// Games: a cover-art library of Steam, Epic, Xbox and manually added games, plus Game mode.
/// Free games, price watch, crosshair, FPS limit and controller live in GamesModule.Extras.cs.
/// </summary>
public sealed partial class GamesModule : IAppModule
{
    private static GamesModule? _instance;

    private ModuleContext _ctx = null!;
    private GamesSettings _settings = new();
    private CoverArt _covers = null!;
    private GameModeService? _gameMode;
    private List<GameEntry> _games = new();
    private Dictionary<string, string> _platformStatus = new();
    private bool _scanning;
    private bool _scanned;
    private bool _pendingRestore;
    private DispatcherTimer? _postTimer;
    private List<PowerScheme>? _schemes;
    private bool _disposed;

    public string Id => "games";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _instance = this;
        _settings = context.GetSettings<GamesSettings>();
        _covers = new CoverArt(context.IconsDirectory);
        _covers.Updated += _ => _ctx.OnUi(SchedulePost);
        _gameMode = new GameModeService(context, () => _settings, () => _ctx.SaveSettings(_settings));
        _gameMode.Changed += () =>
        {
            GameModeSignal.Publish(_settings.GameModeState.Active);
            _ctx.OnUi(PostGameMode);
        };
        GameModeSignal.Publish(_settings.GameModeState.Active);

        _postTimer = new DispatcherTimer(DispatcherPriority.Background, context.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        _postTimer.Tick += (_, _) =>
        {
            _postTimer!.Stop();
            PostLibrary();
        };

        // Game mode was on when the app last closed: its changes are still in effect. Ask what to do.
        if (_settings.GameModeState.Active)
        {
            _pendingRestore = true;
            context.Notify("Game mode is still on",
                "It was on when MultiKey Dashboard closed. Open Games to keep it or restore your settings.");
        }

        if (_settings.GameMode.AutoOnGameStart) _gameMode.SetWatching(true);

        context.RegisterAction("games.gamemode", target =>
        {
            string t = (target ?? "").Trim().ToLowerInvariant();
            bool active = _settings.GameModeState.Active;
            bool turnOn = t switch
            {
                "on" => true,
                "off" => false,
                _ => !active
            };
            _ctx.OnUi(() =>
            {
                _pendingRestore = false;
                if (turnOn && !active) _gameMode.TurnOn("key");
                else if (!turnOn && active) _gameMode.TurnOff();
                PostGameMode();
            });
            return null;
        });
        context.RegisterAction("games.launch", target =>
        {
            if (string.IsNullOrWhiteSpace(target)) return "No game selected.";
            var game = _games.FirstOrDefault(g => g.Id == target || g.LaunchUri == target);
            string uri = game?.LaunchUri ?? target;
            _ctx.OnUi(() => Launch(game, uri));
            return null;
        });

        _ = ScanAsync();
        StartExtras();
    }

    public void OnPageReady()
    {
        PostLibrary();
        PostGameMode();
        PostExtras();
    }

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostLibrary();
                PostGameMode();
                break;
            case "refresh":
                _ = ScanAsync(announce: true);
                break;
            case "play":
            {
                string id = ModuleContext.GetString(payload, "id");
                var game = _games.FirstOrDefault(g => g.Id == id);
                if (game != null) Launch(game, game.LaunchUri);
                break;
            }
            case "openFolder":
            {
                var game = _games.FirstOrDefault(g => g.Id == ModuleContext.GetString(payload, "id"));
                if (game != null && Directory.Exists(game.InstallDir)) UserLauncher.Open(game.InstallDir);
                else _ctx.Toast("The install folder was not found.", "error");
                break;
            }
            case "browseExe":
                BrowseExe();
                break;
            case "addManual":
                AddManual(ModuleContext.GetString(payload, "name"), ModuleContext.GetString(payload, "exePath"));
                break;
            case "remove":
                Remove(ModuleContext.GetString(payload, "id"));
                break;
            case "setSort":
                _settings.Sort = ModuleContext.GetString(payload, "sort");
                _ctx.SaveSettings(_settings);
                break;
            case "gameMode":
                SetGameMode(ModuleContext.GetString(payload, "action"));
                break;
            case "gameModeOptions":
                SaveGameModeOptions(payload);
                break;
            case "runningApps":
                _ = Task.Run(() =>
                {
                    var apps = GameModeService.RunningApps(_ctx.Icons);
                    _ctx.Post("games.runningApps", new { apps });
                });
                break;
            case "powerPlans":
                _ = Task.Run(() =>
                {
                    _schemes = GameModeService.ListSchemes();
                    _ctx.OnUi(PostGameMode);
                });
                break;
            default:
                HandleExtras(type, payload);
                break;
        }
    }

    /// <summary>The Launcher search reports games it started, for "recently played" sorting.</summary>
    internal static void NotifyLaunched(string gameId)
    {
        var self = _instance;
        if (self == null || self._disposed) return;
        self._ctx.OnUi(() =>
        {
            self._settings.Launched[gameId] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            self._ctx.SaveSettings(self._settings);
            self.SchedulePost();
        });
    }

    // ---------- Library ----------

    private async Task ScanAsync(bool announce = false)
    {
        if (_scanning) return;
        _scanning = true;
        _ctx.Post("games.scanning", new { scanning = true });
        try
        {
            var result = await Task.Run(GameLibrary.Detect).ConfigureAwait(false);
            var games = result.Games;

            foreach (var manual in _settings.ManualGames)
            {
                games.Add(new GameEntry
                {
                    Id = "manual:" + manual.Id,
                    Platform = "manual",
                    Name = manual.Name,
                    LaunchUri = manual.ExePath,
                    ExePath = File.Exists(manual.ExePath) ? manual.ExePath : null,
                    InstallDir = Path.GetDirectoryName(manual.ExePath) ?? "",
                    ExeNames = new List<string> { Path.GetFileNameWithoutExtension(manual.ExePath) }
                });
            }

            var toFetch = new List<GameEntry>();
            foreach (var game in games)
            {
                if (_covers.ApplyCached(game)) toFetch.Add(game);
            }

            _ctx.OnUi(() =>
            {
                _games = games;
                _platformStatus = result.Status;
                _scanning = false;
                _scanned = true;
                GameCatalog.Publish(games.ToList());
                PostLibrary();
                if (announce) _ctx.Toast($"Library refreshed: {games.Count} game{(games.Count == 1 ? "" : "s")}.", "success");
                foreach (var game in toFetch) _covers.Fetch(game);
            });
        }
        catch (Exception ex)
        {
            _scanning = false;
            _ctx.Toast("Could not scan the game library: " + ex.Message, "error");
            _ctx.Post("games.scanning", new { scanning = false });
        }
    }

    private void SchedulePost()
    {
        if (_disposed || _postTimer == null) return;
        _postTimer.Stop();
        _postTimer.Start();
    }

    private void PostLibrary()
    {
        if (_disposed) return;
        _ctx.Post("games.library", new
        {
            scanned = _scanned,
            scanning = _scanning,
            sort = _settings.Sort,
            platforms = _platformStatus,
            games = _games.Select(g => new
            {
                g.Id,
                g.Platform,
                g.Name,
                g.LaunchUri,
                g.InstallDir,
                g.SizeBytes,
                LastPlayed = Math.Max(g.LastPlayed, _settings.Launched.TryGetValue(g.Id, out long l) ? l : 0),
                g.PlaytimeMinutes,
                g.CoverUrl,
                g.CoverKind,
                g.IconUrl,
                // The built-in "open" action takes http(s)/steam:// URIs and real paths; others go through games.launch.
                Bind = g.LaunchUri.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) || g.Platform == "manual"
                    ? new { type = "open", target = g.LaunchUri }
                    : new { type = "games.launch", target = g.Id }
            })
        });
    }

    private void Launch(GameEntry? game, string uri)
    {
        string? error = UserLauncher.Open(uri);
        if (error != null)
        {
            _ctx.Toast($"Could not start {game?.Name ?? "the game"}: {error}", "error");
            return;
        }
        if (game == null) return;
        _ctx.Toast($"Starting {game.Name}…", "success");
        _settings.Launched[game.Id] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _ctx.SaveSettings(_settings);
        SchedulePost();
    }

    private void BrowseExe()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the game's program",
            Filter = "Programs (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        string name;
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(dialog.FileName);
            name = !string.IsNullOrWhiteSpace(info.ProductName) && info.ProductName.Length < 50 ? info.ProductName.Trim() : Path.GetFileNameWithoutExtension(dialog.FileName);
        }
        catch
        {
            name = Path.GetFileNameWithoutExtension(dialog.FileName);
        }
        _ctx.Post("games.browsed", new { path = dialog.FileName, name });
    }

    private void AddManual(string name, string exePath)
    {
        exePath = exePath.Trim().Trim('"');
        if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exePath))
        {
            _ctx.Toast("Choose an existing .exe file.", "error");
            return;
        }
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(exePath);
        _settings.ManualGames.Add(new ManualGame { Id = Guid.NewGuid().ToString("N")[..10], Name = name.Trim(), ExePath = exePath });
        _ctx.SaveSettings(_settings);
        _ctx.Toast($"Added {name.Trim()}.", "success");
        _ = ScanAsync();
    }

    private void Remove(string id)
    {
        if (!id.StartsWith("manual:", StringComparison.Ordinal)) return;
        _settings.ManualGames.RemoveAll(m => "manual:" + m.Id == id);
        _ctx.SaveSettings(_settings);
        _ = ScanAsync();
    }

    // ---------- Game mode ----------

    private void SetGameMode(string action)
    {
        switch (action)
        {
            case "on":
                _pendingRestore = false;
                _gameMode!.TurnOn("manual");
                break;
            case "off":
            case "restore":
                _pendingRestore = false;
                _gameMode!.TurnOff();
                break;
            case "keep":
                _pendingRestore = false;
                _gameMode!.KeepAfterRestart();
                break;
        }
        PostGameMode();
    }

    private void SaveGameModeOptions(JsonElement payload)
    {
        var options = ModuleContext.Read<GameModeOptions>(payload);
        if (options == null) return;
        bool autoChanged = options.AutoOnGameStart != _settings.GameMode.AutoOnGameStart;
        options.CloseApps = options.CloseApps.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _settings.GameMode = options;
        _ctx.SaveSettings(_settings);
        if (autoChanged)
        {
            string? error = _gameMode!.SetWatching(options.AutoOnGameStart);
            if (error != null) _ctx.Toast(error, "error");
        }
        PostGameMode();
    }

    private void PostGameMode()
    {
        if (_disposed || _gameMode == null) return;
        var state = _settings.GameModeState;
        _ctx.Post("games.gamemode", new
        {
            active = state.Active,
            busy = _gameMode.Busy,
            since = state.Since,
            reason = state.Reason,
            autoGame = state.AutoGameId != null ? _games.FirstOrDefault(g => g.Id == state.AutoGameId)?.Name : null,
            closedApps = state.ClosedApps,
            pendingRestore = _pendingRestore && state.Active,
            options = _settings.GameMode,
            elevated = _ctx.IsElevated,
            watching = _gameMode.Watching,
            watcherError = _gameMode.WatcherError,
            powerPlans = _schemes?.Select(s => new { s.Guid, s.Name, s.Active })
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _postTimer?.Stop();
        _gameMode?.Dispose();
        _covers?.Dispose();
        DisposeExtras();
        if (_instance == this) _instance = null;
    }
}
