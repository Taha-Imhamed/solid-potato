using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>
/// Studio: tools for making videos and calls. A teleprompter (scripts, a topmost scrolling window that is
/// hidden from screen capture, macro-key remote) and a camera with background blur / removal that other
/// apps can use through OBS's virtual camera. This file holds the module plumbing and the teleprompter;
/// the camera is in StudioModule.Camera.cs.
/// </summary>
public sealed partial class StudioModule : IAppModule
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private static readonly string[] PrompterTargets = { "toggle", "start", "pause", "faster", "slower", "back", "forward", "restart", "show" };

    private ModuleContext _ctx = null!;
    private StudioSettings _s = new();
    private ScriptStore? _scripts;
    private PrompterWindow? _prompter;
    private bool _disposed;

    public string Id => "studio";

    public void Start(ModuleContext ctx)
    {
        _ctx = ctx;
        _s = ctx.GetSettings<StudioSettings>();
        _s.Sanitize();

        // Macro keys: the second keyboard is the prompter's remote. Handlers run on the keyboard thread.
        ctx.RegisterAction("studio.prompter", target =>
        {
            string cmd = (target ?? "").Trim().ToLowerInvariant();
            if (!PrompterTargets.Contains(cmd)) return "Unknown teleprompter action: " + target;
            ctx.OnUi(() => PrompterCommand(cmd, null));
            return null;
        });
        StartCamera();
    }

    public void OnPageReady()
    {
        PostState();
    }

    public void Handle(string type, JsonElement payload)
    {
        payload = payload.Clone();
        try
        {
            switch (type)
            {
                case "get":
                    PostState();
                    RefreshCameras();
                    break;
                case "watch":
                    Watch(ModuleContext.GetBool(payload, "on"), ModuleContext.GetString(payload, "tab"));
                    break;
                case "script.get":
                    PostScript(ModuleContext.GetString(payload, "id"));
                    break;
                case "script.save":
                    SaveScript(payload);
                    break;
                case "script.delete":
                    DeleteScript(ModuleContext.GetString(payload, "id"));
                    break;
                case "script.import":
                    ImportScripts();
                    break;
                case "prompter.set":
                    _s.Prompter = Merge(_s.Prompter, payload, "x", "y", "width", "height");
                    _s.Prompter.Sanitize();
                    _prompter?.Apply(_s.Prompter);
                    Save();
                    PostPrompter();
                    break;
                case "prompter.cmd":
                    PrompterCommand(ModuleContext.GetString(payload, "cmd"), ModuleContext.GetString(payload, "id"));
                    break;
                default:
                    if (type.StartsWith("camera.", StringComparison.Ordinal)) HandleCamera(type[7..], payload);
                    break;
            }
        }
        catch (Exception ex)
        {
            _ctx.Toast(ex.Message, "error");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _prompter?.Close(); } catch { }
        _prompter = null;
        DisposeCamera();
    }

    private ScriptStore Scripts => _scripts ??= new ScriptStore(_ctx.DataDirectory);

    private void Save()
    {
        if (_disposed) return;
        _ctx.SaveSettings(_s);
    }

    /// <summary>Copies the known properties of a page payload over a settings object. Blocked names are never taken from the page.</summary>
    private static T Merge<T>(T current, JsonElement patch, params string[] blocked) where T : class
    {
        if (patch.ValueKind != JsonValueKind.Object) return current;
        try
        {
            var node = JsonSerializer.SerializeToNode(current, Json)!.AsObject();
            foreach (var p in patch.EnumerateObject())
            {
                if (blocked.Contains(p.Name) || !node.ContainsKey(p.Name)) continue;
                node[p.Name] = JsonNode.Parse(p.Value.GetRawText());
            }
            return node.Deserialize<T>(Json) ?? current;
        }
        catch (JsonException)
        {
            return current; // a value of the wrong type: keep what we have
        }
    }

    private void PostState()
    {
        _ctx.Post("studio.state", new
        {
            scripts = ScriptList(),
            prompter = PrompterStatus(),
            camera = CameraStatus()
        });
    }

    // ----- Scripts -----

    private object ScriptList() => Scripts.Scripts.Select(s =>
    {
        int words = ScriptStore.CountWords(s.Text);
        string preview = s.Text.Length > 140 ? s.Text[..140] : s.Text;
        return new { id = s.Id, title = s.Title, words, updated = s.Updated, preview = preview.Replace('\n', ' ') };
    }).ToList();

    private void PostScripts() => _ctx.Post("studio.scripts", new { scripts = ScriptList() });

    private void PostScript(string id)
    {
        var s = Scripts.Find(id);
        if (s == null) return;
        _ctx.Post("studio.script", new { id = s.Id, title = s.Title, text = s.Text });
    }

    private void SaveScript(JsonElement p)
    {
        var script = Scripts.Upsert(ModuleContext.GetString(p, "id"), ModuleContext.GetString(p, "title"), ModuleContext.GetString(p, "text"));
        PostScripts();
        _ctx.Post("studio.scriptSaved", new { id = script.Id, title = script.Title });
        if (_prompter != null && _prompter.ScriptId == script.Id) _prompter.SetScript(script.Id, script.Text);
    }

    private void DeleteScript(string id)
    {
        if (!Scripts.Delete(id)) return;
        if (_s.Prompter.ScriptId == id)
        {
            _s.Prompter.ScriptId = "";
            Save();
        }
        if (_prompter != null && _prompter.ScriptId == id) _prompter.Close();
        PostScripts();
        PostPrompter();
    }

    private void ImportScripts()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import scripts",
            Filter = "Scripts (*.txt;*.md;*.docx)|*.txt;*.md;*.docx|All files|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        int done = 0;
        string? lastId = null;
        foreach (string file in dialog.FileNames.Take(20))
        {
            try
            {
                string text = ScriptStore.ReadFile(file);
                var script = Scripts.Upsert("", Path.GetFileNameWithoutExtension(file), text);
                lastId = script.Id;
                done++;
            }
            catch (Exception ex)
            {
                _ctx.Toast($"{Path.GetFileName(file)}: {ex.Message}", "error");
            }
        }
        if (done == 0) return;
        PostScripts();
        _ctx.Toast(done == 1 ? "Script imported." : $"{done} scripts imported.", "success");
        if (lastId != null) _ctx.Post("studio.scriptSaved", new { id = lastId, title = Scripts.Find(lastId)?.Title ?? "", imported = true });
    }

    // ----- Teleprompter -----

    private object PrompterStatus()
    {
        var w = _prompter;
        var script = Scripts.Find(w?.ScriptId ?? _s.Prompter.ScriptId) ?? Scripts.Scripts.FirstOrDefault();
        int words = script == null ? 0 : ScriptStore.CountWords(script.Text);
        return new
        {
            open = w != null,
            state = w == null ? "closed" : w.State.ToString().ToLowerInvariant(),
            scriptId = w?.ScriptId ?? _s.Prompter.ScriptId,
            progress = w?.Progress ?? 0,
            totalSeconds = w?.TotalSeconds ?? words * 60.0 / Math.Max(1, _s.Prompter.Wpm),
            remainingSeconds = w?.RemainingSeconds ?? 0,
            countdown = w?.CountdownLeft ?? 0,
            excluded = w?.ExcludedFromCapture ?? false,
            settings = _s.Prompter
        };
    }

    private void PostPrompter()
    {
        if (_disposed) return;
        _ctx.Post("studio.prompter", PrompterStatus());
    }

    private PrompterWindow? EnsurePrompter(string? scriptId)
    {
        var script = (string.IsNullOrEmpty(scriptId) ? null : Scripts.Find(scriptId))
                     ?? Scripts.Find(_prompter?.ScriptId ?? "")
                     ?? Scripts.Find(_s.Prompter.ScriptId)
                     ?? Scripts.Scripts.FirstOrDefault();
        if (script == null)
        {
            _ctx.Toast("Write or import a script first (Studio > Teleprompter).", "info");
            return null;
        }
        if (_prompter == null)
        {
            var window = new PrompterWindow(_s.Prompter);
            window.StateChanged += PostPrompter;
            window.SettingsChanged += () =>
            {
                Save();
                PostPrompter();
            };
            window.Closed += (_, _) =>
            {
                if (!ReferenceEquals(_prompter, window)) return;
                _prompter = null;
                Save();
                PostPrompter();
            };
            _prompter = window;
            window.SetScript(script.Id, script.Text);
            window.Show();
        }
        else if (_prompter.ScriptId != script.Id && !string.IsNullOrEmpty(scriptId))
        {
            _prompter.SetScript(script.Id, script.Text);
        }
        if (_s.Prompter.ScriptId != script.Id)
        {
            _s.Prompter.ScriptId = script.Id;
            Save();
        }
        return _prompter;
    }

    /// <summary>Runs a teleprompter command from the page, the strip or a macro key. UI thread.</summary>
    private void PrompterCommand(string cmd, string? scriptId)
    {
        if (_disposed) return;
        switch (cmd)
        {
            case "open":
                EnsurePrompter(scriptId);
                break;
            case "close":
                _prompter?.Close();
                break;
            case "show":
                if (_prompter != null) _prompter.Close();
                else EnsurePrompter(scriptId);
                break;
            case "toggle":
                EnsurePrompter(scriptId)?.Toggle();
                break;
            case "start":
                EnsurePrompter(scriptId)?.Start();
                break;
            case "pause":
                _prompter?.Pause();
                break;
            case "restart":
                EnsurePrompter(scriptId)?.Restart();
                break;
            case "back":
                _prompter?.StepLines(-1);
                break;
            case "forward":
                _prompter?.StepLines(1);
                break;
            case "faster":
            case "slower":
                if (_prompter != null) _prompter.ChangeSpeed(cmd == "faster" ? 10 : -10);
                else
                {
                    _s.Prompter.Wpm = Math.Clamp(_s.Prompter.Wpm + (cmd == "faster" ? 10 : -10), 40, 400);
                    Save();
                }
                break;
            default:
                return;
        }
        PostPrompter();
    }
}
