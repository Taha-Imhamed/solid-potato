using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// The OBS side of "Duo cam": builds or updates the scene "MultiKey Duo" (my webcam, optional, plus a
/// window capture of Discord), lays the two out side by side or picture-in-picture with
/// SetSceneItemTransform, makes it the live scene and starts the OBS Virtual Camera. Only our own scene
/// and our two inputs are created or changed; the user's other scenes are left alone.
/// </summary>
internal static class DuoVideo
{
    public const string SceneName = "MultiKey Duo";
    public const string FriendInput = "MultiKey Duo - Friend (Discord)";
    public const string CameraInput = "MultiKey Duo - Me (Webcam)";

    public sealed record Options(string Camera, string Layout, bool MeLeft, string DiscordWindow);

    public sealed record Result(string? PreviousScene, bool CameraUsed, string? Warning, int CanvasWidth, int CanvasHeight);

    public readonly record struct Box(double X, double Y, double Width, double Height);

    /// <summary>Where each source goes on a <paramref name="w"/> x <paramref name="h"/> canvas.</summary>
    public static (Box Friend, Box? Me) Layout(int w, int h, string layout, bool meLeft, bool hasCamera)
    {
        var full = new Box(0, 0, w, h);
        if (!hasCamera) return (full, null);
        if (layout == "pip")
        {
            double bw = Math.Round(w * 0.3), bh = Math.Round(h * 0.3), m = Math.Round(h * 0.03);
            return (full, new Box(w - bw - m, h - bh - m, bw, bh));
        }
        double half = Math.Round(w / 2.0);
        var left = new Box(0, 0, half, h);
        var right = new Box(half, 0, w - half, h);
        return meLeft ? (right, left) : (left, right);
    }

    public static async Task<Result> StartAsync(ObsWebSocket obs, Options o, CancellationToken ct = default)
    {
        // Remember what was live so "Stop" can go back to it.
        var current = await obs.CallAsync("GetCurrentProgramScene", null, ct).ConfigureAwait(false);
        string previous = FirstNonEmpty(ObsWebSocket.Str(current, "sceneName"), ObsWebSocket.Str(current, "currentProgramSceneName"));

        var video = await obs.CallAsync("GetVideoSettings", null, ct).ConfigureAwait(false);
        int w = (int)ObsWebSocket.Num(video, "baseWidth", 1920);
        int h = (int)ObsWebSocket.Num(video, "baseHeight", 1080);
        if (w < 16 || h < 16) (w, h) = (1920, 1080);

        if (!await SceneExistsAsync(obs, SceneName, ct).ConfigureAwait(false))
            await obs.CallAsync("CreateScene", new JsonObject { ["sceneName"] = SceneName }, ct).ConfigureAwait(false);

        // Friend: a capture of the Discord window (matched by exe, so it survives title changes).
        var friendSettings = new JsonObject
        {
            ["window"] = o.DiscordWindow,
            ["priority"] = 2,   // WINDOW_PRIORITY_EXE: match title, otherwise any window of Discord.exe
            ["method"] = 2,     // Windows Graphics Capture: Chromium/Electron windows are black with BitBlt
            ["cursor"] = false,
            ["capture_audio"] = false // the audio goes through VB-Cable, not OBS
        };
        int friendId = await EnsureInputAsync(obs, FriendInput, "window_capture", friendSettings, ct).ConfigureAwait(false);

        // Me: the webcam, if there is one.
        int? camId = null;
        string? warning = null;
        if (!string.IsNullOrWhiteSpace(o.Camera))
        {
            camId = await EnsureInputAsync(obs, CameraInput, "dshow_input", new JsonObject(), ct).ConfigureAwait(false);
            string? deviceValue = await FindCameraAsync(obs, o.Camera, ct).ConfigureAwait(false);
            if (deviceValue == null)
            {
                warning = $"OBS can't see the webcam \"{o.Camera}\", so only your friend is shown.";
                await SetEnabledAsync(obs, camId.Value, false, ct).ConfigureAwait(false);
                camId = null;
            }
            else
            {
                await obs.CallAsync("SetInputSettings", new JsonObject
                {
                    ["inputName"] = CameraInput,
                    ["inputSettings"] = new JsonObject { ["video_device_id"] = deviceValue, ["active"] = true },
                    ["overlay"] = true
                }, ct).ConfigureAwait(false);
                await SetEnabledAsync(obs, camId.Value, true, ct).ConfigureAwait(false);
            }
        }
        else
        {
            int? existing = await SceneItemIdAsync(obs, CameraInput, ct).ConfigureAwait(false);
            if (existing != null) await SetEnabledAsync(obs, existing.Value, false, ct).ConfigureAwait(false);
        }
        await SetEnabledAsync(obs, friendId, true, ct).ConfigureAwait(false);

        var (friendBox, meBox) = Layout(w, h, o.Layout, o.MeLeft, camId != null);
        await SetTransformAsync(obs, friendId, friendBox, ct).ConfigureAwait(false);
        if (camId != null && meBox != null)
        {
            await SetTransformAsync(obs, camId.Value, meBox.Value, ct).ConfigureAwait(false);
            if (o.Layout == "pip")
            {
                // The small picture goes on top.
                var list = await obs.CallAsync("GetSceneItemList", new JsonObject { ["sceneName"] = SceneName }, ct).ConfigureAwait(false);
                int count = list.TryGetProperty("sceneItems", out var items) && items.ValueKind == JsonValueKind.Array ? items.GetArrayLength() : 2;
                await obs.CallAsync("SetSceneItemIndex", new JsonObject
                {
                    ["sceneName"] = SceneName, ["sceneItemId"] = camId.Value, ["sceneItemIndex"] = Math.Max(0, count - 1)
                }, ct).ConfigureAwait(false);
            }
        }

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

        return new Result(previous == SceneName ? null : (previous.Length > 0 ? previous : null), camId != null, warning, w, h);
    }

    /// <summary>Stops the virtual camera and optionally goes back to the scene that was live before.</summary>
    public static async Task StopAsync(ObsWebSocket obs, string? restoreScene, CancellationToken ct = default)
    {
        var cam = await obs.CallAsync("GetVirtualCamStatus", null, ct).ConfigureAwait(false);
        if (ObsWebSocket.Bool(cam, "outputActive")) await obs.CallAsync("StopVirtualCam", null, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(restoreScene) && restoreScene != SceneName && await SceneExistsAsync(obs, restoreScene, ct).ConfigureAwait(false))
            await obs.CallAsync("SetCurrentProgramScene", new JsonObject { ["sceneName"] = restoreScene }, ct).ConfigureAwait(false);
    }

    public static async Task<bool> VirtualCamActiveAsync(ObsWebSocket obs, CancellationToken ct = default)
    {
        var reply = await obs.RequestAsync("GetVirtualCamStatus", null, ct).ConfigureAwait(false);
        return reply.Ok && ObsWebSocket.Bool(reply.Data, "outputActive");
    }

    // ---------- helpers ----------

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

    /// <summary>Creates the input in our scene, or updates it and makes sure it is in the scene. Returns its scene item id.</summary>
    private static async Task<int> EnsureInputAsync(ObsWebSocket obs, string name, string kind, JsonObject settings, CancellationToken ct)
    {
        var existing = await obs.RequestAsync("GetInputSettings", new JsonObject { ["inputName"] = name }, ct).ConfigureAwait(false);
        if (!existing.Ok)
        {
            if (existing.Code != ObsWebSocket.CodeResourceNotFound) throw new ObsRequestException("GetInputSettings", existing.Code, existing.Comment);
            var created = await obs.CallAsync("CreateInput", new JsonObject
            {
                ["sceneName"] = SceneName,
                ["inputName"] = name,
                ["inputKind"] = kind,
                ["inputSettings"] = settings,
                ["sceneItemEnabled"] = true
            }, ct).ConfigureAwait(false);
            return (int)ObsWebSocket.Num(created, "sceneItemId");
        }

        string actualKind = ObsWebSocket.Str(existing.Data, "inputKind");
        if (actualKind.Length > 0 && actualKind != kind && !actualKind.StartsWith(kind, StringComparison.Ordinal))
            throw new InvalidOperationException($"OBS already has a source called \"{name}\" of another type. Rename or delete it in OBS.");
        if (settings.Count > 0)
        {
            await obs.CallAsync("SetInputSettings", new JsonObject
            {
                ["inputName"] = name, ["inputSettings"] = settings.DeepClone(), ["overlay"] = true
            }, ct).ConfigureAwait(false);
        }
        int? id = await SceneItemIdAsync(obs, name, ct).ConfigureAwait(false);
        if (id != null) return id.Value;
        var item = await obs.CallAsync("CreateSceneItem", new JsonObject
        {
            ["sceneName"] = SceneName, ["sourceName"] = name, ["sceneItemEnabled"] = true
        }, ct).ConfigureAwait(false);
        return (int)ObsWebSocket.Num(item, "sceneItemId");
    }

    private static async Task<int?> SceneItemIdAsync(ObsWebSocket obs, string source, CancellationToken ct)
    {
        var reply = await obs.RequestAsync("GetSceneItemId", new JsonObject { ["sceneName"] = SceneName, ["sourceName"] = source }, ct).ConfigureAwait(false);
        if (!reply.Ok) return null;
        return (int)ObsWebSocket.Num(reply.Data, "sceneItemId");
    }

    private static Task SetEnabledAsync(ObsWebSocket obs, int id, bool enabled, CancellationToken ct) =>
        obs.CallAsync("SetSceneItemEnabled", new JsonObject
        {
            ["sceneName"] = SceneName, ["sceneItemId"] = id, ["sceneItemEnabled"] = enabled
        }, ct);

    private static Task SetTransformAsync(ObsWebSocket obs, int id, Box box, CancellationToken ct) =>
        obs.CallAsync("SetSceneItemTransform", new JsonObject
        {
            ["sceneName"] = SceneName,
            ["sceneItemId"] = id,
            ["sceneItemTransform"] = new JsonObject
            {
                ["positionX"] = box.X,
                ["positionY"] = box.Y,
                ["rotation"] = 0.0,
                ["alignment"] = 5,                       // top-left
                ["boundsType"] = "OBS_BOUNDS_SCALE_INNER", // fit inside the box, keep the aspect ratio
                ["boundsAlignment"] = 0,                 // centred in the box
                ["boundsWidth"] = Math.Max(1, box.Width),
                ["boundsHeight"] = Math.Max(1, box.Height)
            }
        }, ct);

    /// <summary>The OBS value for a webcam, matched by name from the dshow source's device list.</summary>
    private static async Task<string?> FindCameraAsync(ObsWebSocket obs, string camera, CancellationToken ct)
    {
        var reply = await obs.RequestAsync("GetInputPropertiesListPropertyItems", new JsonObject
        {
            ["inputName"] = CameraInput, ["propertyName"] = "video_device_id"
        }, ct).ConfigureAwait(false);
        if (!reply.Ok || !reply.Data.TryGetProperty("propertyItems", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        string? partial = null;
        foreach (var item in items.EnumerateArray())
        {
            string name = ObsWebSocket.Str(item, "itemName");
            string value = ObsWebSocket.Str(item, "itemValue");
            if (value.Length == 0) continue;
            if (string.Equals(name, camera, StringComparison.OrdinalIgnoreCase)) return value;
            if (partial == null && (name.Contains(camera, StringComparison.OrdinalIgnoreCase) || camera.Contains(name, StringComparison.OrdinalIgnoreCase)) && name.Length > 0)
                partial = value;
        }
        return partial;
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";

    // ---------- Discord window ----------

    /// <summary>
    /// The OBS window-capture string for Discord's main window ("title:class:exe", with ':' and '#'
    /// escaped the way OBS does). Falls back to a generic Discord string when its window isn't found.
    /// </summary>
    public static string DiscordWindowString(string exe = "discord.exe")
    {
        string fallback = "Discord:Chrome_WidgetWin_1:Discord.exe";
        try
        {
            var pids = new HashSet<int>(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Select(p =>
            {
                using (p) return p.Id;
            }));
            if (pids.Count == 0) return fallback;
            string? bestTitle = null;
            string bestClass = "Chrome_WidgetWin_1";
            long bestArea = 0;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (!pids.Contains((int)pid)) return true;
                var title = new StringBuilder(512);
                GetWindowText(hwnd, title, title.Capacity);
                if (title.Length == 0) return true;
                var cls = new StringBuilder(256);
                GetClassName(hwnd, cls, cls.Capacity);
                if (!GetWindowRect(hwnd, out var r)) return true;
                long area = (long)Math.Max(0, r.Right - r.Left) * Math.Max(0, r.Bottom - r.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    bestTitle = title.ToString();
                    bestClass = cls.ToString();
                }
                return true;
            }, IntPtr.Zero);
            return bestTitle == null ? fallback : $"{Encode(bestTitle)}:{Encode(bestClass)}:Discord.exe";
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>OBS's encode_dstr: '#' becomes "#22" and ':' becomes "#3A".</summary>
    public static string Encode(string s) => s.Replace("#", "#22").Replace(":", "#3A");

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
}
