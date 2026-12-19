using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using MultiKeyDashboard.Modules.AudioPlus;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>
/// The OBS side of the virtual camera, the same approach as Audio's "Duo cam": builds or updates the scene
/// "MultiKey Camera" with one browser source that shows our local feed page, fits it to the canvas, makes it
/// the live scene and starts the OBS Virtual Camera. Only our own scene and input are created or changed.
/// </summary>
internal static class ObsCamera
{
    public const string SceneName = "MultiKey Camera";
    public const string InputName = "MultiKey Camera - Feed";

    public sealed record Result(string? PreviousScene, int CanvasWidth, int CanvasHeight);

    public static async Task<Result> StartAsync(ObsWebSocket obs, string pageUrl, CancellationToken ct = default)
    {
        var current = await obs.CallAsync("GetCurrentProgramScene", null, ct).ConfigureAwait(false);
        string previous = ObsWebSocket.Str(current, "sceneName");
        if (previous.Length == 0) previous = ObsWebSocket.Str(current, "currentProgramSceneName");

        var video = await obs.CallAsync("GetVideoSettings", null, ct).ConfigureAwait(false);
        int w = (int)ObsWebSocket.Num(video, "baseWidth", 1920);
        int h = (int)ObsWebSocket.Num(video, "baseHeight", 1080);
        if (w < 16 || h < 16) (w, h) = (1920, 1080);

        if (!await SceneExistsAsync(obs, SceneName, ct).ConfigureAwait(false))
            await obs.CallAsync("CreateScene", new JsonObject { ["sceneName"] = SceneName }, ct).ConfigureAwait(false);

        var settings = new JsonObject
        {
            ["url"] = pageUrl,
            ["is_local_file"] = false,
            ["width"] = CameraEngine.W,
            ["height"] = CameraEngine.H,
            ["fps_custom"] = true,
            ["fps"] = 30,
            ["reroute_audio"] = false,
            ["shutdown"] = false,           // keep the page loaded while the scene is hidden
            ["restart_when_active"] = false,
            ["css"] = "body { background-color: rgba(0, 0, 0, 0); margin: 0px auto; overflow: hidden; }"
        };
        int itemId = await EnsureInputAsync(obs, settings, ct).ConfigureAwait(false);
        await obs.CallAsync("SetSceneItemEnabled", new JsonObject
        {
            ["sceneName"] = SceneName, ["sceneItemId"] = itemId, ["sceneItemEnabled"] = true
        }, ct).ConfigureAwait(false);
        await obs.CallAsync("SetSceneItemTransform", new JsonObject
        {
            ["sceneName"] = SceneName,
            ["sceneItemId"] = itemId,
            ["sceneItemTransform"] = new JsonObject
            {
                ["positionX"] = 0.0,
                ["positionY"] = 0.0,
                ["rotation"] = 0.0,
                ["alignment"] = 5,                         // top-left
                ["boundsType"] = "OBS_BOUNDS_SCALE_INNER", // fit the canvas, keep the aspect ratio
                ["boundsAlignment"] = 0,
                ["boundsWidth"] = (double)w,
                ["boundsHeight"] = (double)h
            }
        }, ct).ConfigureAwait(false);

        await obs.CallAsync("SetCurrentProgramScene", new JsonObject { ["sceneName"] = SceneName }, ct).ConfigureAwait(false);

        var cam = await obs.CallAsync("GetVirtualCamStatus", null, ct).ConfigureAwait(false);
        if (!ObsWebSocket.Bool(cam, "outputActive"))
        {
            var start = await obs.RequestAsync("StartVirtualCam", null, ct).ConfigureAwait(false);
            if (!start.Ok)
            {
                throw new InvalidOperationException(string.IsNullOrEmpty(start.Comment)
                    ? "OBS could not start the Virtual Camera. Click Start Virtual Camera in OBS once to finish its setup."
                    : "OBS could not start the Virtual Camera: " + start.Comment);
            }
        }
        return new Result(previous == SceneName || previous.Length == 0 ? null : previous, w, h);
    }

    /// <summary>Stops the virtual camera and optionally goes back to the scene that was live before.</summary>
    public static async Task StopAsync(ObsWebSocket obs, string? restoreScene, CancellationToken ct = default)
    {
        var cam = await obs.CallAsync("GetVirtualCamStatus", null, ct).ConfigureAwait(false);
        if (ObsWebSocket.Bool(cam, "outputActive")) await obs.CallAsync("StopVirtualCam", null, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(restoreScene) && restoreScene != SceneName && await SceneExistsAsync(obs, restoreScene, ct).ConfigureAwait(false))
            await obs.CallAsync("SetCurrentProgramScene", new JsonObject { ["sceneName"] = restoreScene }, ct).ConfigureAwait(false);
    }

    private static async Task<bool> SceneExistsAsync(ObsWebSocket obs, string name, CancellationToken ct)
    {
        var list = await obs.CallAsync("GetSceneList", null, ct).ConfigureAwait(false);
        if (!list.TryGetProperty("scenes", out var scenes) || scenes.ValueKind != JsonValueKind.Array) return false;
        foreach (var scene in scenes.EnumerateArray())
        {
            if (ObsWebSocket.Str(scene, "sceneName") == name) return true;
        }
        return false;
    }

    /// <summary>Creates our browser source in our scene, or updates it and makes sure it is in the scene.</summary>
    private static async Task<int> EnsureInputAsync(ObsWebSocket obs, JsonObject settings, CancellationToken ct)
    {
        var existing = await obs.RequestAsync("GetInputSettings", new JsonObject { ["inputName"] = InputName }, ct).ConfigureAwait(false);
        if (!existing.Ok)
        {
            if (existing.Code != ObsWebSocket.CodeResourceNotFound) throw new ObsRequestException("GetInputSettings", existing.Code, existing.Comment);
            var created = await obs.CallAsync("CreateInput", new JsonObject
            {
                ["sceneName"] = SceneName,
                ["inputName"] = InputName,
                ["inputKind"] = "browser_source",
                ["inputSettings"] = settings,
                ["sceneItemEnabled"] = true
            }, ct).ConfigureAwait(false);
            return (int)ObsWebSocket.Num(created, "sceneItemId");
        }
        string kind = ObsWebSocket.Str(existing.Data, "inputKind");
        if (kind.Length > 0 && kind != "browser_source")
            throw new InvalidOperationException($"OBS already has a source called \"{InputName}\" of another type. Rename or delete it in OBS.");
        await obs.CallAsync("SetInputSettings", new JsonObject
        {
            ["inputName"] = InputName, ["inputSettings"] = settings.DeepClone(), ["overlay"] = true
        }, ct).ConfigureAwait(false);
        var found = await obs.RequestAsync("GetSceneItemId", new JsonObject { ["sceneName"] = SceneName, ["sourceName"] = InputName }, ct).ConfigureAwait(false);
        if (found.Ok) return (int)ObsWebSocket.Num(found.Data, "sceneItemId");
        var item = await obs.CallAsync("CreateSceneItem", new JsonObject
        {
            ["sceneName"] = SceneName, ["sourceName"] = InputName, ["sceneItemEnabled"] = true
        }, ct).ConfigureAwait(false);
        return (int)ObsWebSocket.Num(item, "sceneItemId");
    }

    // ----- What is on this PC -----

    public static bool Installed()
    {
        try
        {
            using var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
            using var key = hklm.OpenSubKey(@"SOFTWARE\OBS Studio");
            if (key?.GetValue(null) is string dir && File.Exists(Path.Combine(dir, "bin", "64bit", "obs64.exe"))) return true;
        }
        catch { }
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            try
            {
                if (File.Exists(Path.Combine(Environment.GetFolderPath(folder), "obs-studio", "bin", "64bit", "obs64.exe"))) return true;
            }
            catch { }
        }
        return false;
    }

    public static bool Running()
    {
        foreach (string name in new[] { "obs64", "obs" })
        {
            try
            {
                var list = Process.GetProcessesByName(name);
                foreach (var p in list) p.Dispose();
                if (list.Length > 0) return true;
            }
            catch { }
        }
        return false;
    }

    public sealed record WebSocketConfig(bool Found, bool Enabled, int Port, bool AuthRequired, string Password);

    /// <summary>OBS 28+'s own WebSocket settings (plugin_config\obs-websocket\config.json), read-only.</summary>
    public static WebSocketConfig ReadConfig()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio", "plugin_config", "obs-websocket", "config.json");
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > 64 * 1024) return new WebSocketConfig(false, false, 4455, false, "");
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var r = doc.RootElement;
            bool enabled = r.TryGetProperty("server_enabled", out var e) && e.ValueKind == JsonValueKind.True;
            int port = r.TryGetProperty("server_port", out var p) && p.TryGetInt32(out int v) && v is > 0 and < 65536 ? v : 4455;
            bool auth = r.TryGetProperty("auth_required", out var a) && a.ValueKind == JsonValueKind.True;
            string password = r.TryGetProperty("server_password", out var pw) && pw.ValueKind == JsonValueKind.String ? pw.GetString() ?? "" : "";
            return new WebSocketConfig(true, enabled, port, auth, password);
        }
        catch
        {
            return new WebSocketConfig(false, false, 4455, false, "");
        }
    }
}
