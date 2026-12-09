using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Captures only what one app (and its child processes) plays, with Windows' process loopback
/// (Windows 10 2004+, the same approach as Microsoft's ApplicationLoopback sample):
/// <c>ActivateAudioInterfaceAsync("VAD\Process_Loopback")</c> with <c>AUDIOCLIENT_ACTIVATION_PARAMS</c>
/// (type PROCESS_LOOPBACK, mode INCLUDE_TARGET_PROCESS_TREE) passed as a <c>VT_BLOB</c> PROPVARIANT.
/// The activated IAudioClient is then used like a normal event-driven loopback capture.
/// <para>A process loopback client has no mix format (GetMixFormat is not implemented), so the capture
/// format is chosen here: 48 kHz stereo float, or 16-bit PCM if float is refused.</para>
/// </summary>
internal sealed class ProcessLoopbackCapture : IDisposable
{
    private const string VirtualDeviceProcessLoopback = "VAD\\Process_Loopback";
    private const ushort VT_BLOB = 65;
    private const int ActivationTypeProcessLoopback = 1;   // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
    private const int LoopbackModeIncludeTree = 0;          // PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
    private const int LoopbackModeExcludeTree = 1;          // PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE
    private const long BufferDuration100Ns = 1_000_000;     // 100 ms

    private readonly int _processId;
    private readonly bool _includeTree;
    private Thread? _thread;
    private volatile bool _stop;
    private readonly ManualResetEventSlim _started = new();
    private Exception? _startError;

    /// <summary>Raw captured bytes in <see cref="WaveFormat"/> (capture thread).</summary>
    public event Action<byte[], int>? DataAvailable;

    /// <summary>The capture ended by itself (the app closed, the audio service restarted...). Capture thread.</summary>
    public event Action<Exception?>? Stopped;

    public ProcessLoopbackCapture(int processId, bool includeTree = true)
    {
        _processId = processId;
        _includeTree = includeTree;
    }

    public WaveFormat WaveFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    /// <summary>Process loopback needs Windows 10 version 2004 (build 19041) or later.</summary>
    public static bool IsSupported => Environment.OSVersion.Version.Build >= 19041;

    /// <summary>Activates and starts the capture; throws with a readable message if Windows refuses.</summary>
    public void Start()
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Recording one app needs Windows 10 version 2004 or newer.");
        _thread = new Thread(Run) { IsBackground = true, Name = "AudioPlus app capture", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        if (!_started.Wait(6000)) throw new TimeoutException("Windows did not start the app capture in time.");
        if (_startError != null) throw _startError;
    }

    private void Run()
    {
        AudioClient? client = null;
        EventWaitHandle? ready = null;
        Exception? endError = null;
        bool started = false;
        try
        {
            client = Activate(_processId, _includeTree);
            WaveFormat = InitializeClient(client);
            ready = new EventWaitHandle(false, EventResetMode.AutoReset);
            client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
            var capture = client.AudioCaptureClient;
            client.Start();
            started = true;
            _started.Set();

            int blockAlign = WaveFormat.BlockAlign;
            byte[] buffer = new byte[WaveFormat.AverageBytesPerSecond / 2];
            while (!_stop)
            {
                ready.WaitOne(100);
                int packet = capture.GetNextPacketSize();
                while (packet > 0 && !_stop)
                {
                    IntPtr data = capture.GetBuffer(out int frames, out AudioClientBufferFlags flags);
                    int bytes = frames * blockAlign;
                    if (buffer.Length < bytes) buffer = new byte[bytes];
                    if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(buffer, 0, bytes);
                    else Marshal.Copy(data, buffer, 0, bytes);
                    capture.ReleaseBuffer(frames);
                    if (bytes > 0) DataAvailable?.Invoke(buffer, bytes);
                    packet = capture.GetNextPacketSize();
                }
            }
        }
        catch (Exception ex)
        {
            if (!started) _startError = Friendly(ex);
            else endError = ex;
        }
        finally
        {
            try { client?.Stop(); } catch { }
            try { client?.Dispose(); } catch { }
            ready?.Dispose();
            _started.Set();
            if (started && !_stop) Stopped?.Invoke(endError);
        }
    }

    /// <summary>Float is what the recorder mixes in; AUTOCONVERTPCM lets Windows convert from the engine format.</summary>
    private static WaveFormat InitializeClient(AudioClient client)
    {
        var flags = AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback
                    | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
        var formats = new[] { WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), new WaveFormat(48000, 16, 2), new WaveFormat(44100, 16, 2) };
        Exception? last = null;
        foreach (var format in formats)
        {
            try
            {
                client.Initialize(AudioClientShareMode.Shared, flags, BufferDuration100Ns, 0, format, Guid.Empty);
                return format;
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                last = ex;
            }
        }
        throw last ?? new InvalidOperationException("The app capture could not be set up.");
    }

    /// <summary>ActivateAudioInterfaceAsync with process loopback parameters, waited on synchronously.</summary>
    private static AudioClient Activate(int processId, bool includeTree)
    {
        IntPtr activationParams = IntPtr.Zero;
        IntPtr propVariant = IntPtr.Zero;
        try
        {
            var p = new AudioClientActivationParams
            {
                ActivationType = ActivationTypeProcessLoopback,
                TargetProcessId = (uint)processId,
                ProcessLoopbackMode = includeTree ? LoopbackModeIncludeTree : LoopbackModeExcludeTree
            };
            int size = Marshal.SizeOf<AudioClientActivationParams>();
            activationParams = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(p, activationParams, false);

            var blob = new PropVariantBlob { VarType = VT_BLOB, BlobSize = (uint)size, BlobData = activationParams };
            propVariant = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariantBlob>());
            Marshal.StructureToPtr(blob, propVariant, false);

            var handler = new CompletionHandler();
            Guid iid = typeof(IAudioClient).GUID;
            int hr = ActivateAudioInterfaceAsync(VirtualDeviceProcessLoopback, ref iid, propVariant, handler, out var operation);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);

            // The handler is called on a Windows worker thread; the parameters must stay alive until then.
            if (!handler.Done.Wait(5000)) throw new TimeoutException("Windows did not answer the app capture request.");
            GC.KeepAlive(operation);
            if (handler.Result < 0) Marshal.ThrowExceptionForHR(handler.Result);
            if (handler.Client is not IAudioClient audioClient) throw new InvalidOperationException("Windows returned no audio client for the app capture.");
            return new AudioClient(audioClient);
        }
        finally
        {
            if (propVariant != IntPtr.Zero) Marshal.FreeHGlobal(propVariant); // VT_BLOB data is ours: not PropVariantClear
            if (activationParams != IntPtr.Zero) Marshal.FreeHGlobal(activationParams);
        }
    }

    private static Exception Friendly(Exception ex)
    {
        if (ex is TimeoutException or PlatformNotSupportedException) return ex;
        uint hr = unchecked((uint)ex.HResult);
        string message = hr switch
        {
            0x80070057 => "Windows refused to record that app (it may have closed).",
            0x80070005 => "Windows denied access to that app's audio.",
            0x80004001 or 0x80004002 => "Recording a single app is not supported on this version of Windows.",
            0x88890008 => "Windows refused the recording format.",
            _ => "The app capture could not start: " + ex.Message
        };
        return new InvalidOperationException(message, ex);
    }

    public void Dispose()
    {
        _stop = true;
        if (_thread != null && _thread.IsAlive && Thread.CurrentThread != _thread) _thread.Join(1500);
        // _started is not disposed: a capture thread that outlives the join may still set it.
    }

    // ================= Interop =================

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParams
    {
        public int ActivationType;          // AUDIOCLIENT_ACTIVATION_TYPE
        public uint TargetProcessId;        // AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS.TargetProcessId
        public int ProcessLoopbackMode;     // AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS.ProcessLoopbackMode
    }

    /// <summary>A PROPVARIANT holding a BLOB: vt at 0, BLOB.cbSize at 8, BLOB.pBlobData at 16 (x64; 24 bytes total).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariantBlob
    {
        public ushort VarType;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public uint BlobSize;
        public IntPtr BlobData;
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig]
        int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig]
        int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    /// <summary>Marker: the completion handler may be called from any thread (required by ActivateAudioInterfaceAsync).</summary>
    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject
    {
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Done = new();
        public volatile int Result;
        public object? Client;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                int hr = activateOperation.GetActivateResult(out int result, out object? client);
                Result = hr < 0 ? hr : result;
                Client = client;
            }
            catch (Exception ex)
            {
                Result = ex.HResult;
            }
            finally
            {
                Done.Set();
            }
            return 0;
        }
    }
}

/// <summary>Process list with parent ids (one Toolhelp snapshot), to find the root process of an app.</summary>
internal static class ProcessTree
{
    public readonly record struct Entry(int Pid, int ParentPid, string Exe);

    public static List<Entry> Snapshot()
    {
        var list = new List<Entry>();
        IntPtr snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32FirstW(snap, ref entry)) return list;
            do
            {
                list.Add(new Entry((int)entry.ProcessId, (int)entry.ParentProcessId, (entry.ExeFile ?? "").ToLowerInvariant()));
                entry.Size = (uint)Marshal.SizeOf<ProcessEntry32>();
            }
            while (Process32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }
        return list;
    }

    /// <summary>
    /// The process to record for an app: walk up from a process that plays sound while the parent is the
    /// same exe (Discord, browsers: sound comes from a child), so INCLUDE_TARGET_PROCESS_TREE covers all of it.
    /// </summary>
    public static int RootOf(int pid, List<Entry> snapshot)
    {
        var byPid = snapshot.GroupBy(e => e.Pid).ToDictionary(g => g.Key, g => g.First());
        if (!byPid.TryGetValue(pid, out var current)) return pid;
        for (int guard = 0; guard < 16; guard++)
        {
            if (!byPid.TryGetValue(current.ParentPid, out var parent) || parent.Exe != current.Exe || parent.Pid == current.Pid) break;
            current = parent;
        }
        return current.Pid;
    }

    /// <summary>Root processes of an exe (no parent with the same exe), e.g. the main Discord.exe.</summary>
    public static List<int> RootsOfExe(string exe, List<Entry> snapshot)
    {
        exe = exe.ToLowerInvariant();
        var pids = snapshot.Where(e => e.Exe == exe).Select(e => e.Pid).ToHashSet();
        return snapshot.Where(e => e.Exe == exe && !pids.Contains(e.ParentPid)).Select(e => e.Pid).ToList();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
