using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Devices;

/// <summary>One adjustable camera property (DirectShow IAMVideoProcAmp or IAMCameraControl).</summary>
internal sealed class CameraProperty
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public int Min { get; init; }
    public int Max { get; init; }
    public int Step { get; init; }
    public int Default { get; init; }
    public int Value { get; init; }
    public bool CanAuto { get; init; }
    public bool CanManual { get; init; }
    public bool Auto { get; init; }
}

internal sealed class CameraInfo
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    /// <summary>"vid:pid" in lowercase hex for USB cameras, used to match the page's camera list.</summary>
    public string VidPid { get; init; } = "";
    public string Path { get; init; } = "";
}

/// <summary>
/// Webcam image settings through DirectShow: enumerates video input devices with ICreateDevEnum, binds the
/// capture filter (this does not start streaming, so the camera light stays off) and uses IAMVideoProcAmp
/// and IAMCameraControl. These go to the driver, so changes apply to every app, as in the camera's own
/// "Properties" dialog. All calls are serialised; each call binds and releases the filter.
/// </summary>
internal static class WebcamControl
{
    private static readonly Guid ClsidSystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputDeviceCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");
    private static readonly Guid IidPropertyBag = new("55272A00-42CB-11CE-8135-00AA004BB851");
    private static readonly Guid IidBaseFilter = new("56a86895-0ad4-11ce-b03a-0020af0ba770");

    private const int FlagsAuto = 1;
    private const int FlagsManual = 2;

    private static readonly object Gate = new();

    // Property ids: "p<n>" = VideoProcAmpProperty n, "c<n>" = CameraControlProperty n.
    private static readonly (string Id, int Prop, string Label)[] ProcAmp =
    {
        ("p0", 0, "Brightness"),
        ("p1", 1, "Contrast"),
        ("p3", 3, "Saturation"),
        ("p4", 4, "Sharpness"),
        ("p7", 7, "White balance"),
        ("p2", 2, "Hue"),
        ("p5", 5, "Gamma"),
        ("p9", 9, "Gain"),
        ("p8", 8, "Backlight compensation")
    };

    private static readonly (string Id, int Prop, string Label)[] CameraCtl =
    {
        ("c4", 4, "Exposure"),
        ("c6", 6, "Focus"),
        ("c3", 3, "Zoom"),
        ("c0", 0, "Pan"),
        ("c1", 1, "Tilt")
    };

    public static List<CameraInfo> List()
    {
        lock (Gate)
        {
            var result = new List<CameraInfo>();
            ForEachMoniker((index, moniker) =>
            {
                var (name, path) = ReadNames(moniker);
                result.Add(new CameraInfo { Index = index, Name = name, Path = path, VidPid = VidPidFromPath(path) });
                return false;
            });
            return result;
        }
    }

    /// <summary>Reads every supported property of a camera (by device path, falling back to index).</summary>
    public static (List<CameraProperty> Properties, string? Error) Read(string path, int index)
    {
        lock (Gate)
        {
            List<CameraProperty>? props = null;
            string? error = WithFilter(path, index, filter =>
            {
                props = new List<CameraProperty>();
                if (filter is IAMVideoProcAmp amp)
                {
                    foreach (var (id, prop, label) in ProcAmp)
                    {
                        var p = ReadOne(id, label, () => (amp.GetRange(prop, out int min, out int max, out int step, out int def, out int caps), min, max, step, def, caps),
                            () => (amp.Get(prop, out int value, out int flags), value, flags));
                        if (p != null) props.Add(p);
                    }
                }
                if (filter is IAMCameraControl cam)
                {
                    foreach (var (id, prop, label) in CameraCtl)
                    {
                        var p = ReadOne(id, label, () => (cam.GetRange(prop, out int min, out int max, out int step, out int def, out int caps), min, max, step, def, caps),
                            () => (cam.Get(prop, out int value, out int flags), value, flags));
                        if (p != null) props.Add(p);
                    }
                }
            });
            return (props ?? new List<CameraProperty>(), error);
        }
    }

    /// <summary>Sets one property (value is ignored when auto is true). Returns null or an error.</summary>
    public static string? Set(string path, int index, string id, int value, bool auto)
    {
        if (id.Length < 2 || !int.TryParse(id[1..], out int prop)) return "Unknown camera setting.";
        bool procAmp = id[0] == 'p';
        if (!procAmp && id[0] != 'c') return "Unknown camera setting.";
        int flags = auto ? FlagsAuto : FlagsManual;
        lock (Gate)
        {
            string? setError = null;
            string? error = WithFilter(path, index, filter =>
            {
                int hr;
                if (procAmp)
                {
                    if (filter is not IAMVideoProcAmp amp) { setError = "This camera has no image settings."; return; }
                    if (auto) amp.Get(prop, out value, out _);
                    hr = amp.Set(prop, value, flags);
                }
                else
                {
                    if (filter is not IAMCameraControl cam) { setError = "This camera has no camera controls."; return; }
                    if (auto) cam.Get(prop, out value, out _);
                    hr = cam.Set(prop, value, flags);
                }
                if (hr < 0) setError = $"The camera refused the change (0x{hr:X8}).";
            });
            return error ?? setError;
        }
    }

    // ---------- helpers ----------

    private static CameraProperty? ReadOne(string id, string label, Func<(int Hr, int Min, int Max, int Step, int Def, int Caps)> range,
        Func<(int Hr, int Value, int Flags)> get)
    {
        try
        {
            var r = range();
            if (r.Hr != 0 || r.Max <= r.Min) return null;
            var g = get();
            if (g.Hr < 0) return null;
            return new CameraProperty
            {
                Id = id,
                Label = label,
                Min = r.Min,
                Max = r.Max,
                Step = Math.Max(1, r.Step),
                Default = r.Def,
                Value = Math.Clamp(g.Value, r.Min, r.Max),
                CanAuto = (r.Caps & FlagsAuto) != 0,
                CanManual = (r.Caps & FlagsManual) != 0 || r.Caps == 0,
                Auto = (g.Flags & FlagsAuto) != 0
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? WithFilter(string path, int index, Action<object> action)
    {
        string? error = "That camera is not connected any more.";
        int fallbackIndex = -1;
        if (path.Length > 0)
        {
            // Prefer the exact device path; the index only as a fallback.
            ForEachMoniker((i, moniker) =>
            {
                if (!string.Equals(ReadNames(moniker).Path, path, StringComparison.OrdinalIgnoreCase)) return false;
                fallbackIndex = i;
                return true;
            });
        }
        else
        {
            fallbackIndex = index;
        }
        if (fallbackIndex < 0) return error;

        ForEachMoniker((i, moniker) =>
        {
            if (i != fallbackIndex) return false;
            object? filter = null;
            try
            {
                Guid iid = IidBaseFilter;
                moniker.BindToObject(null!, null!, ref iid, out filter);
                action(filter);
                error = null;
            }
            catch (Exception ex)
            {
                error = "Could not open the camera driver: " + ex.Message;
            }
            finally
            {
                if (filter != null && Marshal.IsComObject(filter)) Marshal.ReleaseComObject(filter);
            }
            return true;
        });
        return error;
    }

    /// <summary>Calls back for each video input moniker until the callback returns true.</summary>
    private static void ForEachMoniker(Func<int, IMoniker, bool> callback)
    {
        object? devEnumObj = null;
        IEnumMoniker? monikers = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidSystemDeviceEnum);
            if (type == null) return;
            devEnumObj = Activator.CreateInstance(type);
            if (devEnumObj is not ICreateDevEnum devEnum) return;
            Guid category = VideoInputDeviceCategory;
            int hr = devEnum.CreateClassEnumerator(ref category, out monikers, 0);
            if (hr != 0 || monikers == null) return; // S_FALSE: no cameras.

            var one = new IMoniker[1];
            int index = 0;
            while (monikers.Next(1, one, IntPtr.Zero) == 0)
            {
                var moniker = one[0];
                try
                {
                    if (callback(index++, moniker)) break;
                }
                finally
                {
                    Marshal.ReleaseComObject(moniker);
                }
            }
        }
        finally
        {
            if (monikers != null) Marshal.ReleaseComObject(monikers);
            if (devEnumObj != null && Marshal.IsComObject(devEnumObj)) Marshal.ReleaseComObject(devEnumObj);
        }
    }

    private static (string Name, string Path) ReadNames(IMoniker moniker)
    {
        object? bagObj = null;
        try
        {
            Guid iid = IidPropertyBag;
            moniker.BindToStorage(null!, null!, ref iid, out bagObj);
            if (bagObj is not IPropertyBag bag) return ("Camera", "");
            string name = ReadString(bag, "FriendlyName") ?? "Camera";
            string path = ReadString(bag, "DevicePath") ?? "";
            return (name, path);
        }
        catch
        {
            return ("Camera", "");
        }
        finally
        {
            if (bagObj != null && Marshal.IsComObject(bagObj)) Marshal.ReleaseComObject(bagObj);
        }
    }

    private static string? ReadString(IPropertyBag bag, string property)
    {
        try
        {
            return bag.Read(property, out object value, IntPtr.Zero) == 0 ? value as string : null;
        }
        catch
        {
            return null;
        }
    }

    private static string VidPidFromPath(string path)
    {
        var m = Regex.Match(path, @"vid_([0-9a-f]{4}).*?pid_([0-9a-f]{4})", RegexOptions.IgnoreCase);
        return m.Success ? $"{m.Groups[1].Value}:{m.Groups[2].Value}".ToLowerInvariant() : "";
    }

    // ---------- COM interfaces ----------

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator([In] ref Guid clsidDeviceClass, out IEnumMoniker? enumMoniker, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read([MarshalAs(UnmanagedType.LPWStr)] string propName, [MarshalAs(UnmanagedType.Struct)] out object value, IntPtr errorLog);

        [PreserveSig]
        int Write([MarshalAs(UnmanagedType.LPWStr)] string propName, [MarshalAs(UnmanagedType.Struct)] ref object value);
    }

    [ComImport, Guid("C6E13360-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAMVideoProcAmp
    {
        [PreserveSig]
        int GetRange(int property, out int min, out int max, out int steppingDelta, out int defaultValue, out int capsFlags);

        [PreserveSig]
        int Set(int property, int value, int flags);

        [PreserveSig]
        int Get(int property, out int value, out int flags);
    }

    [ComImport, Guid("C6E13370-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAMCameraControl
    {
        [PreserveSig]
        int GetRange(int property, out int min, out int max, out int steppingDelta, out int defaultValue, out int capsFlags);

        [PreserveSig]
        int Set(int property, int value, int flags);

        [PreserveSig]
        int Get(int property, out int value, out int flags);
    }
}
