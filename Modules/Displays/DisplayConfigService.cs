using System.Runtime.InteropServices;
using static MultiKeyDashboard.Modules.Displays.DisplayNative;

namespace MultiKeyDashboard.Modules.Displays;

internal sealed class ModeGroup
{
    public int Width { get; init; }
    public int Height { get; init; }
    public List<int> Rates { get; init; } = new();
}

internal sealed class HdrInfo
{
    public bool Supported { get; init; }
    public bool Enabled { get; init; }
    /// <summary>SDR, WCG or HDR (from the 24H2 API), or Advanced color / SDR on older builds.</summary>
    public string Mode { get; init; } = "SDR";
    /// <summary>2 = GET_ADVANCED_COLOR_INFO_2 / SET_HDR_STATE, 1 = GET_ADVANCED_COLOR_INFO / SET_ADVANCED_COLOR_STATE, 0 = unavailable.</summary>
    public int Api { get; init; }
    public int BitsPerColor { get; init; }
    public bool LimitedByPolicy { get; init; }
}

internal sealed class MonitorState
{
    public string Id { get; init; } = "";          // target id key: "<adapter>:<targetId>"
    public int Number { get; init; }               // from \\.\DISPLAYn
    public string Name { get; init; } = "";
    public string GdiName { get; init; } = "";
    public string DevicePath { get; init; } = "";
    public string Connection { get; init; } = "";
    public bool Internal { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public double RefreshRate { get; init; }
    public int RefreshInt { get; init; }
    public bool Primary { get; init; }
    public int Orientation { get; init; }
    public int BitsPerPixel { get; init; }
    public int ScalePercent { get; init; }
    public int RecommendedScale { get; init; }
    public bool ScaleSupported { get; init; }
    public List<int> ScaleOptions { get; init; } = new();
    public HdrInfo Hdr { get; init; } = new();
    public List<ModeGroup> Modes { get; init; } = new();
    public string? CloneOf { get; init; }

    [System.Text.Json.Serialization.JsonIgnore] public LUID Adapter { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public uint SourceId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public uint TargetId { get; init; }
}

/// <summary>A QueryDisplayConfig result: the paths and modes SetDisplayConfig takes back.</summary>
internal sealed class DisplayConfigBlob
{
    public DISPLAYCONFIG_PATH_INFO[] Paths { get; init; } = Array.Empty<DISPLAYCONFIG_PATH_INFO>();
    public DISPLAYCONFIG_MODE_INFO[] Modes { get; init; } = Array.Empty<DISPLAYCONFIG_MODE_INFO>();

    public string PathsBase64 => Convert.ToBase64String(MemoryMarshal.AsBytes(Paths.AsSpan()));
    public string ModesBase64 => Convert.ToBase64String(MemoryMarshal.AsBytes(Modes.AsSpan()));

    public static DisplayConfigBlob FromBase64(string paths, string modes)
    {
        byte[] p = Convert.FromBase64String(paths);
        byte[] m = Convert.FromBase64String(modes);
        int ps = Marshal.SizeOf<DISPLAYCONFIG_PATH_INFO>(), ms = Marshal.SizeOf<DISPLAYCONFIG_MODE_INFO>();
        if (p.Length % ps != 0 || m.Length % ms != 0) throw new System.IO.InvalidDataException("The saved display profile is damaged.");
        return new DisplayConfigBlob
        {
            Paths = MemoryMarshal.Cast<byte, DISPLAYCONFIG_PATH_INFO>(p).ToArray(),
            Modes = MemoryMarshal.Cast<byte, DISPLAYCONFIG_MODE_INFO>(m).ToArray()
        };
    }
}

/// <summary>Reads and changes display configuration. All writes have a validate-only (dry run) form.</summary>
internal static class DisplayConfigService
{
    /// <summary>The scale steps Windows uses; the DPI-scale device info is relative to the recommended one.</summary>
    public static readonly int[] DpiSteps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };

    // ---------- Reading ----------

    public static DisplayConfigBlob? Query(uint flags = QDC_ONLY_ACTIVE_PATHS)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(flags, out uint pc, out uint mc) != 0) return null;
            var paths = new DISPLAYCONFIG_PATH_INFO[pc];
            var modes = new DISPLAYCONFIG_MODE_INFO[mc];
            int rc = QueryDisplayConfig(flags, ref pc, paths, ref mc, modes, IntPtr.Zero);
            if (rc == 122) continue; // ERROR_INSUFFICIENT_BUFFER: the config changed between the calls
            if (rc != 0) return null;
            return new DisplayConfigBlob { Paths = paths.Take((int)pc).ToArray(), Modes = modes.Take((int)mc).ToArray() };
        }
        return null;
    }

    /// <summary>The topology Windows has in its database (internal, clone, extend, external), or 0.</summary>
    public static uint CurrentTopology()
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_DATABASE_CURRENT, out uint pc, out uint mc) != 0) return 0;
            var paths = new DISPLAYCONFIG_PATH_INFO[pc];
            var modes = new DISPLAYCONFIG_MODE_INFO[mc];
            return QueryDisplayConfig(QDC_DATABASE_CURRENT, ref pc, paths, ref mc, modes, out uint topology) == 0 ? topology : 0;
        }
        catch
        {
            return 0;
        }
    }

    public static string TopologyName(uint t) => t switch
    {
        DISPLAYCONFIG_TOPOLOGY_INTERNAL => "internal",
        DISPLAYCONFIG_TOPOLOGY_CLONE => "clone",
        DISPLAYCONFIG_TOPOLOGY_EXTEND => "extend",
        DISPLAYCONFIG_TOPOLOGY_EXTERNAL => "external",
        _ => ""
    };

    public static List<MonitorState> ReadMonitors()
    {
        var list = new List<MonitorState>();
        var config = Query();
        if (config == null) return list;

        var dpiByGdi = EffectiveDpiByGdiName();
        var firstTargetBySource = new Dictionary<string, string>();

        foreach (var path in config.Paths)
        {
            if ((path.flags & DISPLAYCONFIG_PATH_ACTIVE) == 0) continue;

            var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = Header<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, path.sourceInfo.adapterId, path.sourceInfo.id)
            };
            string gdi = DisplayConfigGetDeviceInfo(ref source) == 0 ? source.viewGdiDeviceName ?? "" : "";

            var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = Header<DISPLAYCONFIG_TARGET_DEVICE_NAME>(DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, path.targetInfo.adapterId, path.targetInfo.id)
            };
            bool hasTarget = DisplayConfigGetDeviceInfo(ref target) == 0;

            int width = 0, height = 0, x = 0, y = 0;
            if (path.sourceInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID && path.sourceInfo.modeInfoIdx < config.Modes.Length)
            {
                var mode = config.Modes[path.sourceInfo.modeInfoIdx];
                if (mode.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    width = (int)mode.sourceMode.width;
                    height = (int)mode.sourceMode.height;
                    x = mode.sourceMode.position.x;
                    y = mode.sourceMode.position.y;
                }
            }

            double refresh = path.targetInfo.refreshRate.Denominator == 0 ? 0
                : (double)path.targetInfo.refreshRate.Numerator / path.targetInfo.refreshRate.Denominator;

            var current = DEVMODE.Create();
            bool hasCurrent = gdi.Length > 0 && EnumDisplaySettingsEx(gdi, ENUM_CURRENT_SETTINGS, ref current, 0);

            uint tech = hasTarget ? target.outputTechnology : path.targetInfo.outputTechnology;
            bool isInternal = tech is DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL or DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
                or DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED;

            var (scale, recommended, options, scaleOk) = ReadScale(path.sourceInfo.adapterId, path.sourceInfo.id);
            if (!scaleOk && dpiByGdi.TryGetValue(gdi, out uint dpi)) scale = (int)Math.Round(dpi * 100.0 / 96);

            string key = path.targetInfo.adapterId.Value.ToString("X") + ":" + path.targetInfo.id;
            string sourceKey = path.sourceInfo.adapterId.Value.ToString("X") + ":" + path.sourceInfo.id;
            string? cloneOf = firstTargetBySource.TryGetValue(sourceKey, out var first) ? first : null;
            if (cloneOf == null) firstTargetBySource[sourceKey] = key;

            string name = hasTarget && !string.IsNullOrWhiteSpace(target.monitorFriendlyDeviceName)
                ? target.monitorFriendlyDeviceName
                : isInternal ? "Built-in display" : "Display " + GdiNumber(gdi);

            list.Add(new MonitorState
            {
                Id = key,
                Number = GdiNumber(gdi),
                Name = name,
                GdiName = gdi,
                DevicePath = hasTarget ? target.monitorDevicePath ?? "" : "",
                Connection = ConnectionName(tech),
                Internal = isInternal,
                Width = width > 0 ? width : hasCurrent ? (int)current.dmPelsWidth : 0,
                Height = height > 0 ? height : hasCurrent ? (int)current.dmPelsHeight : 0,
                X = x,
                Y = y,
                RefreshRate = Math.Round(refresh, 2),
                RefreshInt = hasCurrent ? (int)current.dmDisplayFrequency : (int)Math.Round(refresh),
                Primary = x == 0 && y == 0,
                Orientation = hasCurrent ? (int)current.dmDisplayOrientation : 0,
                BitsPerPixel = hasCurrent ? (int)current.dmBitsPerPel : 0,
                ScalePercent = scale,
                RecommendedScale = recommended,
                ScaleSupported = scaleOk,
                ScaleOptions = options,
                Hdr = ReadHdr(path.targetInfo.adapterId, path.targetInfo.id),
                Modes = gdi.Length > 0 ? ReadModes(gdi) : new List<ModeGroup>(),
                CloneOf = cloneOf,
                Adapter = path.sourceInfo.adapterId,
                SourceId = path.sourceInfo.id,
                TargetId = path.targetInfo.id
            });
        }

        return list.OrderBy(m => m.X).ThenBy(m => m.Y).ThenBy(m => m.Number).ToList();
    }

    private static int GdiNumber(string gdi)
    {
        var digits = new string(gdi.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
        return int.TryParse(digits, out int n) ? n : 0;
    }

    private static string ConnectionName(uint tech) => tech switch
    {
        0 => "VGA",
        1 => "S-Video",
        2 => "Composite",
        3 => "Component",
        4 => "DVI",
        5 => "HDMI",
        6 => "LVDS",
        8 => "D-JPN",
        9 => "SDI",
        10 => "DisplayPort",
        11 => "Embedded DisplayPort",
        12 => "UDI",
        13 => "Embedded UDI",
        14 => "SDTV dongle",
        15 => "Miracast",
        16 => "Indirect (wired)",
        17 => "Indirect (virtual)",
        18 => "DisplayPort (USB tunnel)",
        DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL => "Internal",
        _ => "Other"
    };

    private static Dictionary<string, uint> EffectiveDpiByGdiName()
    {
        var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(h, ref info) && GetDpiForMonitor(h, 0, out uint dx, out _) == 0)
                    map[info.szDevice ?? ""] = dx;
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return map;
    }

    /// <summary>Supported modes grouped by resolution (largest first), refresh rates descending.</summary>
    public static List<ModeGroup> ReadModes(string gdi)
    {
        var current = DEVMODE.Create();
        EnumDisplaySettingsEx(gdi, ENUM_CURRENT_SETTINGS, ref current, 0);
        var sets = new Dictionary<(int W, int H), SortedSet<int>>();
        for (int i = 0; i < 4000; i++)
        {
            var dm = DEVMODE.Create();
            if (!EnumDisplaySettingsEx(gdi, i, ref dm, 0)) break;
            // Keep the current colour depth and orientation so every listed mode can be applied as-is.
            if (current.dmBitsPerPel != 0 && dm.dmBitsPerPel != current.dmBitsPerPel) continue;
            if (dm.dmDisplayOrientation != current.dmDisplayOrientation) continue;
            if (dm.dmDisplayFrequency <= 1) continue; // 0/1 = hardware default
            var key = ((int)dm.dmPelsWidth, (int)dm.dmPelsHeight);
            if (!sets.TryGetValue(key, out var rates)) sets[key] = rates = new SortedSet<int>();
            rates.Add((int)dm.dmDisplayFrequency);
        }
        return sets
            .OrderByDescending(kv => kv.Key.W * kv.Key.H).ThenByDescending(kv => kv.Key.W)
            .Select(kv => new ModeGroup { Width = kv.Key.W, Height = kv.Key.H, Rates = kv.Value.Reverse().ToList() })
            .ToList();
    }

    private static (int Current, int Recommended, List<int> Options, bool Ok) ReadScale(LUID adapter, uint sourceId)
    {
        try
        {
            var get = new DISPLAYCONFIG_SOURCE_DPI_SCALE_GET
            {
                header = Header<DISPLAYCONFIG_SOURCE_DPI_SCALE_GET>(DISPLAYCONFIG_DEVICE_INFO_GET_DPI_SCALE, adapter, sourceId)
            };
            if (DisplayConfigGetDeviceInfo(ref get) != 0) return (0, 0, new List<int>(), false);
            // Sanity checks: undocumented struct, so refuse values that make no sense.
            if (get.minScaleRel > 0 || get.maxScaleRel < 0 || get.curScaleRel < get.minScaleRel || get.curScaleRel > get.maxScaleRel)
                return (0, 0, new List<int>(), false);
            int rec = Math.Abs(get.minScaleRel);
            int cur = rec + get.curScaleRel;
            int max = rec + get.maxScaleRel;
            if (rec >= DpiSteps.Length || cur >= DpiSteps.Length) return (0, 0, new List<int>(), false);
            max = Math.Min(max, DpiSteps.Length - 1);
            return (DpiSteps[cur], DpiSteps[rec], DpiSteps.Take(max + 1).ToList(), true);
        }
        catch
        {
            return (0, 0, new List<int>(), false);
        }
    }

    public static HdrInfo ReadHdr(LUID adapter, uint targetId)
    {
        try
        {
            var info2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
            {
                header = Header<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, adapter, targetId)
            };
            if (DisplayConfigGetDeviceInfo(ref info2) == 0)
            {
                bool hdrSupported = (info2.value & (1u << 4)) != 0;
                bool hdrEnabled = (info2.value & (1u << 5)) != 0 || info2.activeColorMode == 2;
                return new HdrInfo
                {
                    Supported = hdrSupported,
                    Enabled = hdrSupported && hdrEnabled,
                    Mode = info2.activeColorMode switch { 2 => "HDR", 1 => "WCG", _ => "SDR" },
                    Api = 2,
                    BitsPerColor = (int)info2.bitsPerColorChannel,
                    LimitedByPolicy = (info2.value & (1u << 3)) != 0
                };
            }

            var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
            {
                header = Header<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, adapter, targetId)
            };
            if (DisplayConfigGetDeviceInfo(ref info) == 0)
            {
                bool supported = (info.value & 1) != 0;
                bool enabled = (info.value & 2) != 0;
                return new HdrInfo
                {
                    Supported = supported,
                    Enabled = supported && enabled,
                    Mode = enabled ? "HDR" : "SDR",
                    Api = 1,
                    BitsPerColor = (int)info.bitsPerColorChannel,
                    LimitedByPolicy = (info.value & 8) != 0
                };
            }
        }
        catch { }
        return new HdrInfo { Api = 0 };
    }

    // ---------- Resolution / refresh rate (GDI) ----------

    private static DEVMODE BuildMode(string gdi, int width, int height, int hz, out string? error)
    {
        error = null;
        var dm = DEVMODE.Create();
        if (!EnumDisplaySettingsEx(gdi, ENUM_CURRENT_SETTINGS, ref dm, 0))
        {
            error = "Could not read the current mode of " + gdi + ".";
            return dm;
        }
        dm.dmPelsWidth = (uint)width;
        dm.dmPelsHeight = (uint)height;
        dm.dmDisplayFrequency = (uint)hz;
        dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
        return dm;
    }

    /// <summary>ChangeDisplaySettingsEx with CDS_TEST: validates without changing anything.</summary>
    public static string? TestMode(string gdi, int width, int height, int hz)
    {
        var dm = BuildMode(gdi, width, height, hz, out string? error);
        if (error != null) return error;
        int rc = ChangeDisplaySettingsEx(gdi, ref dm, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
        return rc == DISP_CHANGE_SUCCESSFUL ? null : $"{width}×{height} at {hz} Hz was rejected: {DispChangeText(rc)}.";
    }

    /// <summary>Applies a mode dynamically (not saved): RevertMode returns to the saved mode, PersistMode keeps it.</summary>
    public static string? ApplyModeDynamic(string gdi, int width, int height, int hz)
    {
        string? test = TestMode(gdi, width, height, hz);
        if (test != null) return test;
        var dm = BuildMode(gdi, width, height, hz, out string? error);
        if (error != null) return error;
        int rc = ChangeDisplaySettingsEx(gdi, ref dm, IntPtr.Zero, 0, IntPtr.Zero);
        return rc == DISP_CHANGE_SUCCESSFUL ? null : "Could not change the mode: " + DispChangeText(rc) + ".";
    }

    /// <summary>Saves the current (dynamic) mode to the registry without applying anything again.</summary>
    public static string? PersistMode(string gdi)
    {
        var dm = DEVMODE.Create();
        if (!EnumDisplaySettingsEx(gdi, ENUM_CURRENT_SETTINGS, ref dm, 0)) return "Could not read the current mode.";
        dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
        int rc = ChangeDisplaySettingsEx(gdi, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_NORESET, IntPtr.Zero);
        return rc == DISP_CHANGE_SUCCESSFUL ? null : "Could not save the mode: " + DispChangeText(rc) + ".";
    }

    /// <summary>Returns a device to its saved (registry) mode after a dynamic change.</summary>
    public static string? RevertMode(string gdi)
    {
        int rc = ChangeDisplaySettingsEx(gdi, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        return rc == DISP_CHANGE_SUCCESSFUL ? null : "Could not restore the mode: " + DispChangeText(rc) + ".";
    }

    // ---------- Scaling (undocumented DPI scale device info) ----------

    /// <summary>Validates a scale against the range the driver reports; applies it unless dryRun.</summary>
    public static string? SetScale(MonitorState monitor, int percent, bool dryRun)
    {
        var (current, recommended, options, ok) = ReadScale(monitor.Adapter, monitor.SourceId);
        if (!ok) return "Scaling can't be changed from here for this display. Use Windows Settings.";
        if (!options.Contains(percent)) return $"{percent}% is not available for {monitor.Name} (allowed: {string.Join(", ", options)}%).";
        if (percent == current) return null;
        if (dryRun) return null;

        int recIndex = Array.IndexOf(DpiSteps, recommended);
        int target = Array.IndexOf(DpiSteps, percent);
        var set = new DISPLAYCONFIG_SOURCE_DPI_SCALE_SET
        {
            header = Header<DISPLAYCONFIG_SOURCE_DPI_SCALE_SET>(DISPLAYCONFIG_DEVICE_INFO_SET_DPI_SCALE, monitor.Adapter, monitor.SourceId),
            scaleRel = target - recIndex
        };
        int rc = DisplayConfigSetDeviceInfo(ref set);
        if (rc != 0) return "Windows refused the scale change: " + Win32Text(rc) + ".";
        var after = ReadScale(monitor.Adapter, monitor.SourceId);
        return after.Ok && after.Current != percent ? $"Scale is {after.Current}% after the change (asked for {percent}%)." : null;
    }

    // ---------- HDR ----------

    public static string? SetHdr(MonitorState monitor, bool enable, bool dryRun)
    {
        var hdr = ReadHdr(monitor.Adapter, monitor.TargetId);
        if (hdr.Api == 0 || !hdr.Supported) return $"{monitor.Name} does not support HDR.";
        if (hdr.LimitedByPolicy) return "HDR is blocked by a policy (for example battery saver).";
        if (dryRun || hdr.Enabled == enable) return null;

        var set = new DISPLAYCONFIG_SET_STATE
        {
            header = Header<DISPLAYCONFIG_SET_STATE>(hdr.Api == 2 ? DISPLAYCONFIG_DEVICE_INFO_SET_HDR_STATE : DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE,
                monitor.Adapter, monitor.TargetId),
            value = enable ? 1u : 0u
        };
        int rc = DisplayConfigSetDeviceInfo(ref set);
        return rc == 0 ? null : "Could not change HDR: " + Win32Text(rc) + ".";
    }

    // ---------- Topology and whole configurations (CCD) ----------

    public static uint TopologyFlag(string name) => name.ToLowerInvariant() switch
    {
        "internal" => SDC_TOPOLOGY_INTERNAL,
        "clone" => SDC_TOPOLOGY_CLONE,
        "extend" => SDC_TOPOLOGY_EXTEND,
        "external" => SDC_TOPOLOGY_EXTERNAL,
        _ => 0
    };

    /// <summary>SetDisplayConfig with SDC_VALIDATE: checks the topology exists in the database, changes nothing.</summary>
    public static string? ValidateTopology(uint flag)
    {
        int rc = SetDisplayConfig(0, null, 0, null, SDC_VALIDATE | flag);
        return rc == 0 ? null : "Windows can't use this mode right now: " + Win32Text(rc) + ".";
    }

    public static string? ApplyTopology(uint flag)
    {
        string? v = ValidateTopology(flag);
        if (v != null) return v;
        int rc = SetDisplayConfig(0, null, 0, null, SDC_APPLY | flag);
        return rc == 0 ? null : "Could not switch displays: " + Win32Text(rc) + ".";
    }

    public static string? Validate(DisplayConfigBlob config)
    {
        int rc = SetDisplayConfig((uint)config.Paths.Length, config.Paths, (uint)config.Modes.Length, config.Modes,
            SDC_VALIDATE | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES);
        return rc == 0 ? null : "The display configuration is not valid now: " + Win32Text(rc) + ".";
    }

    public static string? Apply(DisplayConfigBlob config)
    {
        string? v = Validate(config);
        if (v != null) return v;
        int rc = SetDisplayConfig((uint)config.Paths.Length, config.Paths, (uint)config.Modes.Length, config.Modes,
            SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_SAVE_TO_DATABASE | SDC_ALLOW_CHANGES);
        return rc == 0 ? null : "Could not apply the display configuration: " + Win32Text(rc) + ".";
    }

    /// <summary>Adapter LUID → adapter device path, for every adapter with a display path (LUIDs change at reboot).</summary>
    public static Dictionary<long, string> AdapterPaths(DisplayConfigBlob? config = null)
    {
        config ??= Query(QDC_ALL_PATHS);
        var map = new Dictionary<long, string>();
        if (config == null) return map;
        var luids = config.Paths.SelectMany(p => new[] { p.sourceInfo.adapterId, p.targetInfo.adapterId })
            .Concat(config.Modes.Select(m => m.adapterId));
        foreach (var luid in luids)
        {
            if (map.ContainsKey(luid.Value)) continue;
            var name = new DISPLAYCONFIG_ADAPTER_NAME
            {
                header = Header<DISPLAYCONFIG_ADAPTER_NAME>(DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME, luid, 0)
            };
            map[luid.Value] = DisplayConfigGetDeviceInfo(ref name) == 0 ? name.adapterDevicePath ?? "" : "";
        }
        return map;
    }

    /// <summary>
    /// Rewrites the adapter LUIDs of a saved configuration to the current ones (matched by adapter device path,
    /// or the single adapter if there is only one). Returns an error when an adapter can't be found.
    /// </summary>
    public static string? RemapAdapters(DisplayConfigBlob config, Dictionary<long, string> savedAdapters)
    {
        var current = AdapterPaths();
        var byPath = current.Where(kv => kv.Value.Length > 0)
            .GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        var distinctCurrent = current.Keys.Distinct().ToList();

        var remap = new Dictionary<long, long>();
        foreach (var (oldLuid, path) in savedAdapters)
        {
            if (current.ContainsKey(oldLuid) && (path.Length == 0 || string.Equals(current[oldLuid], path, StringComparison.OrdinalIgnoreCase)))
                remap[oldLuid] = oldLuid;
            else if (path.Length > 0 && byPath.TryGetValue(path, out long now))
                remap[oldLuid] = now;
            else if (distinctCurrent.Count == 1)
                remap[oldLuid] = distinctCurrent[0];
            else
                return "A graphics adapter from this profile is not present.";
        }

        LUID Map(LUID l) => remap.TryGetValue(l.Value, out long v) ? LUID.From(v) : l;
        for (int i = 0; i < config.Paths.Length; i++)
        {
            config.Paths[i].sourceInfo.adapterId = Map(config.Paths[i].sourceInfo.adapterId);
            config.Paths[i].targetInfo.adapterId = Map(config.Paths[i].targetInfo.adapterId);
        }
        for (int i = 0; i < config.Modes.Length; i++) config.Modes[i].adapterId = Map(config.Modes[i].adapterId);
        return null;
    }
}
