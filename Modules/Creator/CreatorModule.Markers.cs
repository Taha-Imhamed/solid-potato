using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using MultiKeyDashboard.Modules.Streaming;

namespace MultiKeyDashboard.Modules.Creator;

/// <summary>The sidecar file next to a video: "name.markers.json".</summary>
internal sealed class MarkerFile
{
    public int Version { get; set; } = 1;
    public string Video { get; set; } = "";
    public DateTime Created { get; set; }
    public List<Marker> Markers { get; set; } = new();
}

/// <summary>Markers being collected, or waiting for their video.</summary>
internal sealed class MarkerSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>manual, capture (the Capture recorder) or obs.</summary>
    public string Kind { get; set; } = "manual";
    /// <summary>For capture: the recorder's work folder.</summary>
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public List<Marker> Markers { get; set; } = new();
}

// Recording markers. A marker is a time in a recording, kept in "name.markers.json" next to the video.
// While recording, the time comes from the Capture recorder's work files, from OBS (when the Streaming
// module is connected to it), from a replay that is saved afterwards, or from a session started by hand.
public sealed partial class CreatorModule
{
    private readonly object _markLock = new();
    private MarkerSession? _session;
    private List<MarkerSession> _pending = new();
    private readonly List<(DateTime Utc, string Label)> _replayMarks = new();
    private readonly HashSet<string> _replaysSeen = new(StringComparer.OrdinalIgnoreCase);
    private System.Threading.Timer? _watch;
    private DateTime? _captureGoneUtc;
    private ObsClient? _obs;
    private DateTime _obsUsedUtc;

    private string PendingPath => Path.Combine(_dataDir, "pending-markers.json");
    private string CaptureWork => Path.Combine(_ctx.DataDirectory, "capture", "work");
    private string CaptureRing => Path.Combine(_ctx.DataDirectory, "capture", "ring");

    internal static string SidecarPath(string video) => Path.ChangeExtension(video, ".markers.json");

    private static List<Marker> ReadSidecar(string video)
    {
        try
        {
            string file = SidecarPath(video);
            if (!File.Exists(file) || new FileInfo(file).Length > 2 * 1024 * 1024) return new();
            return CreatorText.Clean(JsonSerializer.Deserialize<MarkerFile>(File.ReadAllText(file), Json)?.Markers);
        }
        catch
        {
            return new();
        }
    }

    private static void WriteSidecar(string video, List<Marker> markers)
    {
        string file = SidecarPath(video);
        if (markers.Count == 0)
        {
            File.Delete(file);
            return;
        }
        DateTime created = DateTime.UtcNow;
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<MarkerFile>(File.ReadAllText(file), Json) is { } old && old.Created != default) created = old.Created;
        }
        catch { }
        var content = new MarkerFile { Video = Path.GetFileName(video), Created = created, Markers = CreatorText.Clean(markers) };
        File.WriteAllText(file, JsonSerializer.Serialize(content, new JsonSerializerOptions(Json) { WriteIndented = true }), Utf8NoBom);
    }

    private void LoadPending()
    {
        try
        {
            if (!File.Exists(PendingPath)) return;
            var list = JsonSerializer.Deserialize<List<MarkerSession>>(File.ReadAllText(PendingPath), Json) ?? new();
            lock (_markLock) _pending = list.Where(s => s.Markers.Count > 0).Take(50).ToList();
        }
        catch
        {
            // A damaged list starts empty.
        }
    }

    private void SavePendingLocked()
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(PendingPath, JsonSerializer.Serialize(_pending, Json), Utf8NoBom);
        }
        catch
        {
            // Kept in memory.
        }
    }

    private object? SessionInfo()
    {
        lock (_markLock)
        {
            var s = _session;
            return s == null ? null : new { id = s.Id, kind = s.Kind, label = s.Label, startedUtc = s.StartUtc, count = s.Markers.Count, markers = s.Markers.ToList() };
        }
    }

    // ---------- What is recording right now ----------

    /// <summary>True when another program has the file open for writing.</summary>
    private static bool IsBeingWritten(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return File.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The Capture recorder keeps its parts in DataDirectory\capture\work\rec-*\partN.mkv while it records
    /// (one part per stretch between pauses). Returns the folder, when it started, and the time recorded so far.
    /// </summary>
    private (string Key, DateTime StartUtc, double Seconds)? FindCaptureRecording(DateTime nowUtc)
    {
        try
        {
            if (!Directory.Exists(CaptureWork)) return null;
            foreach (var dir in new DirectoryInfo(CaptureWork).EnumerateDirectories("rec-*").OrderByDescending(d => d.CreationTimeUtc))
            {
                var parts = dir.EnumerateFiles("part*.mkv").OrderBy(f => f.CreationTimeUtc).ToList();
                if (parts.Count == 0) continue;
                double seconds = 0;
                foreach (var part in parts)
                {
                    bool live = IsBeingWritten(part.FullName);
                    seconds += Math.Max(0, ((live ? nowUtc : part.LastWriteTimeUtc) - part.CreationTimeUtc).TotalSeconds);
                }
                return (dir.FullName, parts[0].CreationTimeUtc, seconds);
            }
        }
        catch
        {
            // Not recording, as far as we can tell.
        }
        return null;
    }

    private bool ReplayRunning()
    {
        try
        {
            return Directory.Exists(CaptureRing) && new DirectoryInfo(CaptureRing).EnumerateFiles("seg*.ts").Any(f => IsBeingWritten(f.FullName));
        }
        catch
        {
            return false;
        }
    }

    // ---------- OBS (soft dependency on the Streaming module) ----------

    /// <summary>
    /// When the Streaming module is on and connected to OBS (its "connect at start" flag is set while it is),
    /// asks OBS for the recording time and adds a chapter to the recording. Uses its own small connection with
    /// the Streaming module's saved address and password. Returns the recording time, or null when OBS is not recording.
    /// </summary>
    private async Task<double?> ObsChapterAsync(string label)
    {
        try
        {
            var settings = _streaming;
            if (settings == null || !settings.ObsAutoConnect || !_ctx.Host.IsRunning("streaming")) return null;
            ObsClient obs;
            lock (_markLock)
            {
                if (_obs == null)
                {
                    _obs = new ObsClient();
                    _obs.EventReceived += OnObsEvent;
                    _obs.Connect(settings.ObsHost, settings.ObsPort, SecretBox.Unprotect(settings.ObsPassword));
                }
                obs = _obs;
                _obsUsedUtc = DateTime.UtcNow;
            }
            for (int i = 0; i < 30 && !obs.IsConnected; i++) await Task.Delay(100);
            if (!obs.IsConnected) return null;
            var status = await obs.RequestAsync("GetRecordStatus");
            if (!status.Ok || !ObsClient.Bool(status.Data, "outputActive")) return null;
            double seconds = ObsClient.Num(status.Data, "outputDuration") / 1000.0;
            // Needs OBS 30.2+ recording to Hybrid MP4; otherwise OBS answers with an error and the sidecar marker is all there is.
            var chapter = await obs.RequestAsync("CreateRecordChapter", new JsonObject { ["chapterName"] = label.Length > 0 ? label : "Marker" });
            if (!chapter.Ok) _log.Write("OBS CreateRecordChapter: " + chapter.Comment);
            return seconds;
        }
        catch
        {
            return null;
        }
    }

    private void OnObsEvent(string type, JsonElement data)
    {
        if (type != "RecordStateChanged" || ObsClient.Str(data, "outputState") != "OBS_WEBSOCKET_OUTPUT_STOPPED") return;
        string file = ObsClient.Str(data, "outputPath");
        MarkerSession? done = null;
        lock (_markLock)
        {
            if (_session is { Kind: "obs" } s)
            {
                done = s;
                _session = null;
            }
        }
        if (done != null) FinishSession(done, file.Length > 0 && File.Exists(file) ? file : null);
    }

    // ---------- Marking ----------

    /// <summary>Adds a marker now. Background thread.</summary>
    private async Task MarkAsync(string label, bool fromKey)
    {
        try
        {
            label = CreatorText.Clean(new[] { new Marker { Label = label } })[0].Label;
            DateTime now = DateTime.UtcNow;
            var obsTask = ObsChapterAsync(label);

            Marker? added = null;
            string where = "";
            lock (_markLock)
            {
                if (_session is { Kind: "manual" } manual)
                {
                    added = new Marker { T = (now - manual.StartUtc).TotalSeconds, Label = label };
                    manual.Markers.Add(added);
                    where = "session";
                }
            }
            if (added == null && FindCaptureRecording(now) is { } rec)
            {
                MarkerSession? replaced = null;
                lock (_markLock)
                {
                    if (_session == null || _session.Key != rec.Key)
                    {
                        replaced = _session;
                        _session = new MarkerSession { Kind = "capture", Key = rec.Key, StartUtc = rec.StartUtc, Label = "Capture recording" };
                        _captureGoneUtc = null;
                    }
                    added = new Marker { T = rec.Seconds, Label = label };
                    _session.Markers.Add(added);
                    where = "recording";
                }
                if (replaced != null) FinishSession(replaced, null);
                StartWatch();
            }
            if (added == null && await obsTask is { } obsSeconds)
            {
                lock (_markLock)
                {
                    if (_session == null) _session = new MarkerSession { Kind = "obs", StartUtc = now.AddSeconds(-obsSeconds), Label = "OBS recording" };
                    if (_session.Kind == "obs")
                    {
                        added = new Marker { T = obsSeconds, Label = label };
                        _session.Markers.Add(added);
                        where = "OBS recording";
                    }
                }
                StartWatch();
            }
            if (added == null && ReplayRunning())
            {
                lock (_markLock) _replayMarks.Add((now, label));
                StartWatch();
                Feedback($"Marker saved{(label.Length > 0 ? $" \"{label}\"" : "")}. It goes into the next replay you save.", "success", fromKey);
                return;
            }
            if (added == null)
            {
                Feedback("Nothing is recording. Start a recording, or a marker session in Creator > Markers.", "error", fromKey);
                return;
            }
            int count;
            lock (_markLock) count = _session?.Markers.Count ?? 0;
            Feedback($"Marker {count} at {CreatorText.Clock(added.T, added.T >= 3600)}{(label.Length > 0 ? $": {label}" : "")} ({where}).", "success", fromKey);
            _ctx.Post("creator.marked", new { t = added.T, label, count, where });
            PostStateSoon();
        }
        catch (Exception ex)
        {
            _log.Write("Marker failed: " + ex.Message);
        }
    }

    /// <summary>A toast in the dashboard; from a macro key with the window hidden, a tray notification when the user asked for one.</summary>
    private void Feedback(string message, string kind, bool fromKey)
    {
        _ctx.Toast(message, kind);
        if (!fromKey || _ctx.IsWindowVisible) return;
        bool notify = kind == "error" || (_s.Prefs.TryGetValue("markNotify", out var v) && v.ValueKind == JsonValueKind.True);
        if (notify) _ctx.Notify("Creator", message);
    }

    private void StartSession(string label)
    {
        MarkerSession? replaced;
        lock (_markLock)
        {
            replaced = _session;
            _session = new MarkerSession { Kind = "manual", StartUtc = DateTime.UtcNow, Label = CreatorText.SafeName(label, 80) };
        }
        if (replaced != null) FinishSession(replaced, null);
        _ctx.Toast("Marker session started. Press your marker key, or Add marker, as you record.", "success");
        PostState();
    }

    private void StopSession()
    {
        MarkerSession? session;
        lock (_markLock)
        {
            session = _session;
            _session = null;
        }
        if (session != null) FinishSession(session, null);
        PostState();
        PostMarkers();
    }

    /// <summary>Writes a finished session's markers next to its video, or keeps them until the user picks the video.</summary>
    private void FinishSession(MarkerSession session, string? video)
    {
        session.EndUtc ??= DateTime.UtcNow;
        if (session.Markers.Count == 0) return;
        try
        {
            if (video != null)
            {
                var merged = ReadSidecar(video);
                merged.AddRange(session.Markers);
                WriteSidecar(video, merged);
                _ctx.Toast($"{session.Markers.Count} marker{(session.Markers.Count == 1 ? "" : "s")} saved with {Path.GetFileName(video)}.", "success");
                PostMarkers();
                return;
            }
        }
        catch (Exception ex)
        {
            _log.Write("Could not write the marker file: " + ex.Message);
        }
        lock (_markLock)
        {
            _pending.Insert(0, session);
            if (_pending.Count > 50) _pending.RemoveRange(50, _pending.Count - 50);
            SavePendingLocked();
        }
        if (session.Kind != "manual") _ctx.Toast("The recording's markers are waiting in Creator > Markers: choose their video there.", "info");
        PostMarkers();
    }

    // ---------- Watching for the finished file (runs only while something is waiting) ----------

    private void StartWatch()
    {
        lock (_markLock)
        {
            if (_disposed || _watch != null) return;
            _watch = new System.Threading.Timer(_ => { try { WatchTick(); } catch { } }, null, 2000, 2000);
        }
    }

    private int _watchBusy;

    private void WatchTick()
    {
        if (_disposed || Interlocked.Exchange(ref _watchBusy, 1) == 1) return;
        try
        {
            DateTime now = DateTime.UtcNow;
            MarkerSession? capture;
            lock (_markLock) capture = _session is { Kind: "capture" } s ? s : null;
            if (capture != null && !Directory.Exists(capture.Key))
            {
                // The recorder finished: its file is the newest "Recording ..." written since it started.
                _captureGoneUtc ??= now;
                var file = FolderFiles(videoOnly: true).FirstOrDefault(f => f.Name.StartsWith("Recording ", StringComparison.OrdinalIgnoreCase)
                                                                             && f.LastWriteTimeUtc >= capture.StartUtc.AddSeconds(-2) && !IsBeingWritten(f.FullName));
                if (file != null || now - _captureGoneUtc > TimeSpan.FromSeconds(45))
                {
                    lock (_markLock) { if (_session == capture) _session = null; }
                    _captureGoneUtc = null;
                    FinishSession(capture, file?.FullName);
                    PostStateSoon();
                }
            }

            List<(DateTime Utc, string Label)> marks;
            lock (_markLock)
            {
                // A replay holds two minutes at most: older marks can no longer be in one.
                _replayMarks.RemoveAll(m => now - m.Utc > TimeSpan.FromMinutes(4));
                marks = _replayMarks.ToList();
            }
            if (marks.Count > 0)
            {
                DateTime oldest = marks.Min(m => m.Utc);
                foreach (var file in FolderFiles(videoOnly: true).Where(f => f.Name.StartsWith("Replay ", StringComparison.OrdinalIgnoreCase) && f.LastWriteTimeUtc > oldest))
                {
                    if (IsBeingWritten(file.FullName) || !_replaysSeen.Add(file.FullName)) continue;
                    var info = ProbeAsync(file.FullName, _cts.Token).GetAwaiter().GetResult();
                    if (info == null || info.Duration <= 0) continue;
                    // The replay ends when it was saved; it began its length before that.
                    DateTime end = file.CreationTimeUtc;
                    DateTime start = end.AddSeconds(-info.Duration);
                    var inside = marks.Where(m => m.Utc >= start && m.Utc <= end.AddSeconds(1)).ToList();
                    if (inside.Count == 0) continue;
                    var merged = ReadSidecar(file.FullName);
                    merged.AddRange(inside.Select(m => new Marker { T = Math.Clamp((m.Utc - start).TotalSeconds, 0, info.Duration), Label = m.Label }));
                    WriteSidecar(file.FullName, merged);
                    lock (_markLock) _replayMarks.RemoveAll(m => inside.Contains(m));
                    _ctx.Toast($"{inside.Count} marker{(inside.Count == 1 ? "" : "s")} saved with {file.Name}.", "success");
                    PostMarkers();
                }
            }

            lock (_markLock)
            {
                // The OBS connection is only kept while an OBS recording has markers.
                if (_obs != null && _session?.Kind != "obs" && now - _obsUsedUtc > TimeSpan.FromMinutes(2))
                {
                    _obs.Dispose();
                    _obs = null;
                }
                bool needed = _session is { Kind: "capture" or "obs" } || _replayMarks.Count > 0 || _obs != null;
                if (!needed)
                {
                    _watch?.Dispose();
                    _watch = null;
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _watchBusy, 0);
        }
    }

    // ---------- Markers panel ----------

    private void PostMarkers()
    {
        if (_disposed) return;
        _ = Task.Run(() =>
        {
            try
            {
                string folder = _folder;
                var recordings = new List<object>();
                if (Directory.Exists(folder))
                {
                    foreach (var side in new DirectoryInfo(folder).EnumerateFiles("*.markers.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(200))
                    {
                        string stem = side.FullName[..^".markers.json".Length];
                        string? video = VideoExt.Select(e => stem + e).FirstOrDefault(File.Exists);
                        if (video == null) continue;
                        var markers = ReadSidecar(video);
                        if (markers.Count == 0) continue;
                        recordings.Add(new { path = video, name = Path.GetFileName(video), modified = File.GetLastWriteTime(video), markers });
                    }
                }
                List<object> pending;
                lock (_markLock)
                {
                    pending = _pending.Select(s => (object)new { id = s.Id, kind = s.Kind, label = s.Label, started = s.StartUtc, ended = s.EndUtc, markers = s.Markers.ToList() }).ToList();
                }
                _ctx.Post("creator.markers", new { folder, recordings, pending, session = SessionInfo() });
            }
            catch (Exception ex)
            {
                _log.Write("Marker list failed: " + ex.Message);
            }
        });
    }

    private static List<Marker> ReadMarkers(JsonElement p) =>
        p.TryGetProperty("markers", out var m) && m.ValueKind == JsonValueKind.Array ? CreatorText.Clean(m.Deserialize<List<Marker>>(Json)) : new();

    private void SaveMarkers(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        if (!File.Exists(path) || !HasExt(path, VideoExt)) { _ctx.Toast("The video is no longer there.", "error"); return; }
        try
        {
            WriteSidecar(path, ReadMarkers(p));
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not save the markers: " + ex.Message, "error");
        }
        PostMarkers();
    }

    private void AttachPending(string id, string path)
    {
        if (!File.Exists(path) || !HasExt(path, VideoExt)) { _ctx.Toast("Choose the video these markers belong to.", "error"); return; }
        MarkerSession? session;
        lock (_markLock)
        {
            session = _pending.FirstOrDefault(s => s.Id == id);
            if (session == null) return;
            _pending.Remove(session);
            SavePendingLocked();
        }
        FinishSession(session, path);
    }

    private void DeletePending(string id)
    {
        lock (_markLock)
        {
            _pending.RemoveAll(s => s.Id == id);
            SavePendingLocked();
        }
        PostMarkers();
    }

    /// <summary>YouTube chapters (text for the page to show and copy), or a .csv / .edl file next to the video.</summary>
    private void ExportMarkers(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        string format = ModuleContext.GetString(p, "format");
        var markers = p.TryGetProperty("markers", out _) ? ReadMarkers(p) : ReadSidecar(path);
        if (!File.Exists(path) || !HasExt(path, VideoExt)) { _ctx.Toast("The video is no longer there.", "error"); return; }
        _ = Task.Run(async () =>
        {
            try
            {
                var info = _ff.Ready ? await ProbeAsync(path, _cts.Token) : null;
                double fps = info is { Fps: > 0 } ? info.Fps : 30;
                if (format == "chapters")
                {
                    var (text, warnings) = CreatorText.ToChapters(markers, info?.Duration ?? 0);
                    _ctx.Post("creator.exportText", new { path, format, text, warnings });
                    return;
                }
                if (markers.Count == 0) throw new InvalidOperationException("This recording has no markers.");
                string file = Path.ChangeExtension(path, format == "edl" ? ".markers.edl" : ".markers.csv");
                string content = format == "edl"
                    ? CreatorText.ToEdl(markers, fps, Path.GetFileNameWithoutExtension(path))
                    : CreatorText.ToCsv(markers, fps);
                await File.WriteAllTextAsync(file, content, Utf8NoBom, _cts.Token);
                _ctx.Post("creator.exportText", new { path, format, text = content, file, name = Path.GetFileName(file), warnings = Array.Empty<string>() });
                _ctx.Toast($"Saved {Path.GetFileName(file)} next to the video.", "success");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not export the markers: " + ex.Message, "error");
            }
        });
    }

    /// <summary>Exports the part of the recording around a marker as its own clip.</summary>
    private void CutAroundMarker(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        double t = ModuleContext.GetDouble(p, "t");
        double before = Math.Clamp(ModuleContext.GetDouble(p, "before", 15), 0, 3600);
        double after = Math.Clamp(ModuleContext.GetDouble(p, "after", 15), 0, 3600);
        string label = CreatorText.SafeName(ModuleContext.GetString(p, "label"), 40);
        if (before + after < 0.2) { _ctx.Toast("Choose how many seconds to keep around the marker.", "error"); return; }
        StartExport(new ExportSpec
        {
            // The end is limited to the clip's length when the job starts.
            Segments = new List<ExportSegment> { new() { Path = path, Start = Math.Max(0, t - before), End = t + after } },
            Preset = "original",
            Fast = ModuleContext.GetBool(p, "fast"),
            Quality = 2,
            Name = "Marker " + (label.Length > 0 ? label : CreatorText.Clock(t, t >= 3600).Replace(':', '-')),
            Tag = "marker"
        });
    }

    private void DisposeMarkers()
    {
        MarkerSession? session;
        lock (_markLock)
        {
            _watch?.Dispose();
            _watch = null;
            _obs?.Dispose();
            _obs = null;
            session = _session;
            _session = null;
            if (session is { Markers.Count: > 0 })
            {
                // Markers of a session still open when the app closes wait for their video.
                session.EndUtc = DateTime.UtcNow;
                _pending.Insert(0, session);
                SavePendingLocked();
            }
        }
    }
}
