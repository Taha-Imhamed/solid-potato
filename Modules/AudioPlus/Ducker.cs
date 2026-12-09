using System.IO;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Soundboard ducking: while a clip plays, other apps' session volumes fade down to a % of their own
/// volume, then fade back once the last clip ends. The originals are written to a small file before the
/// first change and removed after the restore, so a crash or restart mid-duck is repaired on the next
/// start, and an app that restarted while ducked (Windows remembers its lowered volume) is restored when
/// its sound session appears again. A volume the user changed during the duck is left alone.
/// All Core Audio work runs on one MTA work queue.
/// </summary>
internal sealed class Ducker : IDisposable
{
    private const int StepMs = 15;
    private const float MatchTolerance = 0.025f;
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(7);

    private readonly WorkQueue _queue = new("AudioPlus ducking");
    private readonly AudioService? _audio;
    private readonly string _restorePath;
    private readonly int _selfPid = Environment.ProcessId;
    private readonly System.Threading.Timer _timer;
    private readonly System.Threading.Timer _pendingTimer;
    private volatile DuckSettings _settings = new();
    private volatile bool _disposed;

    // ---- Work queue state ----
    private MMDeviceEnumerator? _enumerator;
    private readonly List<DuckedSession> _ducked = new();
    private List<PendingRestore> _pending = new();
    private float _progress;            // 0 = normal, 1 = fully ducked
    private bool _wantDucked;
    private long _releaseAt;            // tick count when a release may start
    private bool _micDucked;
    private DuckSettings _active = new(); // settings the current duck started with

    public Ducker(AudioService? audio, string dataDirectory)
    {
        _audio = audio;
        _restorePath = Path.Combine(dataDirectory, "audioplus-duck-restore.json");
        _timer = new System.Threading.Timer(_ => _queue.Post(Step), null, Timeout.Infinite, Timeout.Infinite);
        _pendingTimer = new System.Threading.Timer(_ => _queue.Post(RetryPending), null, Timeout.Infinite, Timeout.Infinite);
        if (_audio != null) _audio.SoundsChanged += OnSoundsChanged;
        _queue.Post(LoadPendingFromDisk);
    }

    /// <summary>True while other apps are (being) lowered.</summary>
    public bool IsDucking { get; private set; }

    public void Configure(DuckSettings settings)
    {
        _settings = settings.Clone();
        _queue.Post(() =>
        {
            if (!_settings.Enabled && (_wantDucked || _progress > 0))
            {
                _wantDucked = false;
                _releaseAt = 0;
                StartTimer();
            }
            else if (_settings.Enabled && _audio?.AnySoundPlaying == true)
            {
                Evaluate();
            }
        });
    }

    /// <summary>Plays the duck once (down, short hold, up) so the user can hear the settings.</summary>
    public void Preview()
    {
        _queue.Post(() =>
        {
            BeginDuck(force: true);
            _releaseAt = Environment.TickCount64 + Math.Max(600, _active.FadeMs + 700);
        });
    }

    private void OnSoundsChanged()
    {
        if (_disposed) return;
        _queue.Post(Evaluate);
    }

    private void Evaluate()
    {
        var settings = _settings;
        bool playing = _audio?.AnySoundPlaying == true;
        if (playing && settings.Enabled)
        {
            BeginDuck(force: false);
        }
        else if (_wantDucked && !playing && _releaseAt == 0)
        {
            _releaseAt = Environment.TickCount64 + _active.HoldMs;
            StartTimer();
        }
    }

    private void BeginDuck(bool force)
    {
        _releaseAt = 0;
        if (!_wantDucked)
        {
            _active = _settings.Clone();
            if (force) _active.Enabled = true;
            _wantDucked = true;
            IsDucking = true;
            if (_ducked.Count == 0) CollectSessions();
            else AddNewSessions();
            SaveRestoreFile();
            if (_active.DuckMic && _audio != null)
            {
                _audio.SetMicDuck(_active.MicAmount / 100f, _active.FadeMs);
                _micDucked = true;
            }
        }
        StartTimer();
    }

    private void StartTimer() => _timer.Change(0, StepMs);

    /// <summary>One fade step (work queue).</summary>
    private void Step()
    {
        if (_disposed) return;

        if (_wantDucked && _releaseAt > 0 && Environment.TickCount64 >= _releaseAt)
        {
            if (_audio?.AnySoundPlaying == true && _settings.Enabled)
            {
                _releaseAt = 0; // Another clip started: stay down.
            }
            else
            {
                _wantDucked = false;
                _releaseAt = 0;
                if (_micDucked && _audio != null)
                {
                    _audio.SetMicDuck(1f, _active.FadeMs);
                    _micDucked = false;
                }
            }
        }

        float target = _wantDucked ? 1f : 0f;
        float delta = StepMs / (float)Math.Max(StepMs, _active.FadeMs);
        float before = _progress;
        _progress = target > _progress ? Math.Min(target, _progress + delta) : Math.Max(target, _progress - delta);
        if (_progress != before) ApplyProgress();

        if (_progress == target && (!_wantDucked || _releaseAt == 0))
        {
            if (!_wantDucked)
            {
                FinishRestore();
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            else if (_releaseAt == 0)
            {
                _timer.Change(Timeout.Infinite, Timeout.Infinite); // Holding until the clips end.
            }
        }
    }

    private void ApplyProgress()
    {
        // Smooth S-curve so the fade sounds even.
        float eased = _progress * _progress * (3f - 2f * _progress);
        float factor = 1f - eased * (1f - _active.Amount / 100f);
        foreach (var d in _ducked)
        {
            if (d.Lost) continue;
            if (d.Exited)
            {
                // The app quit: Windows keeps the last level we set while it ran (LastSet) for its next start.
                d.Lost = true;
                continue;
            }
            try
            {
                float current = d.Session.SimpleAudioVolume.Volume;
                if (d.LastSet >= 0 && Math.Abs(current - d.LastSet) > MatchTolerance)
                {
                    d.UserChanged = true; // The user moved it: stop touching this one.
                    d.Lost = true;
                    continue;
                }
                float value = Math.Clamp(d.Original * factor, 0f, 1f);
                d.Session.SimpleAudioVolume.Volume = value;
                d.LastSet = value;
            }
            catch
            {
                d.Lost = true; // Session closed (the app quit or restarted): restored by exe later.
            }
        }
    }

    private void FinishRestore()
    {
        IsDucking = false;
        var lost = new List<PendingRestore>();
        foreach (var d in _ducked)
        {
            if (d.UserChanged) continue;
            bool restored = false;
            if (!d.Lost && SessionAlive(d))
            {
                try
                {
                    d.Session.SimpleAudioVolume.Volume = d.Original;
                    restored = true;
                }
                catch
                {
                    // Fall through to the by-exe restore.
                }
            }
            if (!restored && d.Exe.Length > 0)
            {
                // Windows remembers the last level we set for the app and gives it to its next session.
                float ducked = d.LastSet >= 0 ? d.LastSet : d.Original * _active.Amount / 100f;
                lost.Add(new PendingRestore { Exe = d.Exe, Original = d.Original, Ducked = ducked, Utc = DateTime.UtcNow });
            }
        }
        DisposeSessions();
        _progress = 0f;

        if (lost.Count > 0)
        {
            _pending.AddRange(lost);
            RetryPending();
        }
        else
        {
            SaveRestoreFile();
        }
    }

    // ---------- Sessions ----------

    /// <summary>False when the session's app has quit or restarted (setting an old session would do nothing).</summary>
    private static bool SessionAlive(DuckedSession d)
    {
        try
        {
            if (d.Session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) return false;
            if (d.Exited) return false;
            using var process = System.Diagnostics.Process.GetProcessById(d.Pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private IEnumerable<(AudioSessionControl Session, int Pid, string Exe)> EnumerateSessions()
    {
        _enumerator ??= new MMDeviceEnumerator();
        foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            AudioSessionManager? manager = null;
            List<AudioSessionControl> sessions = new();
            try
            {
                manager = device.AudioSessionManager;
                manager.RefreshSessions();
                var collection = manager.Sessions;
                for (int i = 0; collection != null && i < collection.Count; i++) sessions.Add(collection[i]);
            }
            catch
            {
                // Device went away.
            }

            foreach (var session in sessions)
            {
                int pid;
                bool keep = false;
                string exe = "";
                try
                {
                    pid = (int)session.GetProcessID;
                    keep = session.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired
                           && !session.IsSystemSoundsSession && pid != _selfPid && pid != 0;
                    if (keep)
                    {
                        string path = MixerService.QueryImagePath(pid);
                        exe = path.Length > 0 ? Path.GetFileName(path).ToLowerInvariant() : "";
                        keep = exe.Length > 0;
                    }
                }
                catch
                {
                    pid = 0;
                    keep = false;
                }
                if (keep) yield return (session, pid, exe);
                else session.Dispose();
            }
            // The manager and device are released with the sessions' RCWs; dispose the device wrapper.
            device.Dispose();
        }
    }

    private bool Wanted(string exe)
    {
        var s = _active;
        return s.Mode != "selected" || s.Apps.Contains(exe);
    }

    private void CollectSessions()
    {
        try
        {
            foreach (var (session, pid, exe) in EnumerateSessions())
            {
                if (!Wanted(exe))
                {
                    session.Dispose();
                    continue;
                }
                try
                {
                    float volume = session.SimpleAudioVolume.Volume;
                    _ducked.Add(new DuckedSession(session, pid, exe, volume));
                }
                catch
                {
                    session.Dispose();
                }
            }
        }
        catch
        {
            // Windows audio unavailable: nothing to duck.
        }
    }

    /// <summary>A clip started while we were coming back up: also catch apps that started playing since.</summary>
    private void AddNewSessions()
    {
        try
        {
            var known = _ducked.Where(d => !d.Lost).Select(d => d.Pid).ToHashSet();
            foreach (var (session, pid, exe) in EnumerateSessions())
            {
                if (known.Contains(pid) || !Wanted(exe))
                {
                    session.Dispose();
                    continue;
                }
                try
                {
                    float volume = session.SimpleAudioVolume.Volume;
                    // Started while ducked and Windows restored its lowered volume? Then restore its real one.
                    var pending = _pending.FirstOrDefault(p => p.Exe == exe && Math.Abs(p.Ducked - volume) <= MatchTolerance);
                    var d = new DuckedSession(session, pid, exe, pending?.Original ?? volume);
                    if (pending != null) _pending.Remove(pending);
                    _ducked.Add(d);
                    known.Add(pid);
                }
                catch
                {
                    session.Dispose();
                }
            }
        }
        catch
        {
            // Best effort.
        }
    }

    private void DisposeSessions()
    {
        foreach (var d in _ducked)
        {
            try { d.Session.Dispose(); } catch { }
            d.DisposeProcess();
        }
        _ducked.Clear();
    }

    // ---------- Persisted restore info ----------

    private void SaveRestoreFile()
    {
        try
        {
            var entries = new List<PendingRestore>(_pending);
            if (_wantDucked || _progress > 0)
            {
                entries.AddRange(_ducked.Where(d => !d.UserChanged && d.Exe.Length > 0).Select(d => new PendingRestore
                {
                    Exe = d.Exe,
                    Original = d.Original,
                    Ducked = d.Original * _active.Amount / 100f,
                    Utc = DateTime.UtcNow
                }));
            }
            if (entries.Count == 0)
            {
                if (File.Exists(_restorePath)) File.Delete(_restorePath);
                return;
            }
            string tmp = _restorePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entries));
            File.Move(tmp, _restorePath, overwrite: true);
        }
        catch
        {
            // Not being able to persist must not stop ducking.
        }
    }

    private void LoadPendingFromDisk()
    {
        try
        {
            if (!File.Exists(_restorePath)) return;
            var entries = JsonSerializer.Deserialize<List<PendingRestore>>(File.ReadAllText(_restorePath)) ?? new();
            _pending = entries.Where(e => e != null && e.Exe.Length > 0 && e.Original is >= 0f and <= 1f && DateTime.UtcNow - e.Utc < PendingLifetime)
                .GroupBy(e => (e.Exe, MathF.Round(e.Ducked, 3)))
                .Select(g => g.First())
                .ToList();
            RetryPending();
        }
        catch
        {
            try { File.Delete(_restorePath); } catch { }
        }
    }

    /// <summary>
    /// Restores volumes left lowered by an interrupted duck: every session of the exe that is still at the
    /// lowered level gets its original back. Entries for apps that aren't running are retried every 5 s.
    /// </summary>
    private void RetryPending()
    {
        if (_disposed || _wantDucked) return; // Never fight an active duck.
        _pending.RemoveAll(p => DateTime.UtcNow - p.Utc >= PendingLifetime);
        if (_pending.Count == 0)
        {
            _pendingTimer.Change(Timeout.Infinite, Timeout.Infinite);
            SaveRestoreFile();
            return;
        }

        var done = new HashSet<PendingRestore>();
        try
        {
            foreach (var (session, _, exe) in EnumerateSessions())
            {
                try
                {
                    foreach (var p in _pending.Where(p => p.Exe == exe))
                    {
                        float volume = session.SimpleAudioVolume.Volume;
                        if (Math.Abs(volume - p.Ducked) <= MatchTolerance)
                        {
                            session.SimpleAudioVolume.Volume = p.Original;
                            done.Add(p);
                            break;
                        }
                        // Running but at another level: the user changed it, or it was already restored.
                        done.Add(p);
                    }
                }
                catch
                {
                    // Closed while reading.
                }
                finally
                {
                    session.Dispose();
                }
            }
        }
        catch
        {
            // Audio unavailable: try again later.
        }

        _pending.RemoveAll(done.Contains);
        SaveRestoreFile();
        _pendingTimer.Change(_pending.Count > 0 ? 5000 : Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Exe names with a restore still waiting for the app to play again (shown in the UI).</summary>
    public List<string> PendingApps()
    {
        var result = new List<string>();
        _queue.Invoke(() => result = _pending.Select(p => p.Exe).Distinct().ToList(), 1000);
        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_audio != null) _audio.SoundsChanged -= OnSoundsChanged;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _pendingTimer.Change(Timeout.Infinite, Timeout.Infinite);
        // Closing mid-duck: put volumes back now (the restore file covers a crash instead).
        _queue.Invoke(() =>
        {
            if (_ducked.Count > 0 || _progress > 0)
            {
                _wantDucked = false;
                FinishRestore();
            }
            if (_micDucked) _audio?.SetMicDuck(1f, 20);
            DisposeSessions();
            try { _enumerator?.Dispose(); } catch { }
            _enumerator = null;
        }, 2000);
        _disposed = true;
        _timer.Dispose();
        _pendingTimer.Dispose();
        _queue.Dispose();
    }

    // ---------- Types ----------

    private sealed class DuckedSession
    {
        public DuckedSession(AudioSessionControl session, int pid, string exe, float original)
        {
            Session = session;
            Pid = pid;
            Exe = exe;
            Original = original;
            try
            {
                _process = System.Diagnostics.Process.GetProcessById(pid);
            }
            catch
            {
                _process = null; // Gone already or no access: SessionAlive checks again on restore.
            }
        }

        private System.Diagnostics.Process? _process;

        /// <summary>True once the app has quit. Checked before every fade step: setting a dead session's
        /// volume does nothing, and its LastSet must stay the level Windows remembers for the app.</summary>
        public bool Exited
        {
            get
            {
                try { return _process?.HasExited ?? false; }
                catch { return false; }
            }
        }

        public void DisposeProcess()
        {
            try { _process?.Dispose(); } catch { }
            _process = null;
        }

        public AudioSessionControl Session { get; }
        public int Pid { get; }
        public string Exe { get; }
        public float Original { get; }
        public float LastSet { get; set; } = -1f;
        public bool Lost { get; set; }
        public bool UserChanged { get; set; }
    }

    public sealed class PendingRestore
    {
        public string Exe { get; set; } = "";
        public float Original { get; set; }
        public float Ducked { get; set; }
        public DateTime Utc { get; set; }
    }
}
