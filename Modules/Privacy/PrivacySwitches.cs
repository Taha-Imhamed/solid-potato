using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>One registry value a switch controls. <see cref="Off"/> null means "delete the value" (policies).</summary>
internal sealed record RegValue(RegistryHive Hive, string Path, string Name, RegistryValueKind Kind, object On, object? Off)
{
    public string HiveName => Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
    public string Display => $@"{HiveName}\{Path}\{Name}";
    /// <summary>HKLM and HKCU\Software\Policies are only writable by administrators.</summary>
    public bool NeedsAdmin => Hive == RegistryHive.LocalMachine || Path.StartsWith(@"Software\Policies", StringComparison.OrdinalIgnoreCase);
}

internal sealed class SwitchDef
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Icon { get; init; } = "shield";
    /// <summary>"" (applies at once), "signout" (sign out or restart Explorer) or "restart".</summary>
    public string Restart { get; init; } = "";
    public bool Recommended { get; init; }
    public int MinBuild { get; init; }
    public RegValue[] Values { get; init; } = Array.Empty<RegValue>();
    public Func<string?>? Detail { get; init; }
    public bool NeedsAdmin => Values.Any(v => v.NeedsAdmin);
    public bool Available => Environment.OSVersion.Version.Build >= MinBuild;
}

/// <summary>A registry value as it was before we changed it.</summary>
public sealed class SavedRegValue
{
    public string Hive { get; set; } = "";
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Existed { get; set; }
    public string Kind { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>
/// Windows privacy switches and browser DNS-over-HTTPS policies. Each switch saves the previous value of
/// every registry value it touches the first time it is turned on; turning it off or "Undo" puts those
/// exact values back (deleting values that did not exist).
/// </summary>
internal static class PrivacySwitches
{
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string ExplorerAdv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const RegistryHive HKCU = RegistryHive.CurrentUser;
    private const RegistryHive HKLM = RegistryHive.LocalMachine;
    private const RegistryValueKind DW = RegistryValueKind.DWord;
    private const RegistryValueKind SZ = RegistryValueKind.String;

    public static readonly SwitchDef[] Windows =
    {
        new()
        {
            Id = "telemetry", Title = "Send only required diagnostic data", Icon = "activity", Recommended = true, Restart = "restart",
            Description = "Sets the AllowTelemetry policy to Required, so Windows stops sending optional diagnostic data.",
            Values = new[] { new RegValue(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", DW, 1, null) },
            Detail = TelemetryDetail
        },
        new()
        {
            Id = "adid", Title = "Turn off the advertising ID", Icon = "id-card", Recommended = true,
            Description = "Apps can no longer use your advertising ID to show personalised ads.",
            Values = new[] { new RegValue(HKCU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", DW, 0, 1) }
        },
        new()
        {
            Id = "tailored", Title = "Turn off tailored experiences", Icon = "user-search", Recommended = true,
            Description = "Microsoft stops using your diagnostic data for personalised tips, ads and recommendations.",
            Values = new[] { new RegValue(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", DW, 0, 1) }
        },
        new()
        {
            Id = "startads", Title = "No suggestions or ads in Start", Icon = "layout-grid", Recommended = true,
            Description = "Removes suggested apps, promoted installs and recommendations for tips and new apps in Start.",
            Values = new[]
            {
                new RegValue(HKCU, Cdm, "SystemPaneSuggestionsEnabled", DW, 0, 1),
                new RegValue(HKCU, Cdm, "SubscribedContent-338388Enabled", DW, 0, 1),
                new RegValue(HKCU, Cdm, "SilentInstalledAppsEnabled", DW, 0, 1),
                new RegValue(HKCU, ExplorerAdv, "Start_IrisRecommendations", DW, 0, 1)
            }
        },
        new()
        {
            Id = "locktips", Title = "No tips and fun facts on the lock screen", Icon = "lock", Recommended = true,
            Description = "Stops Windows Spotlight overlays with tips, tricks and promotions on the lock screen.",
            Values = new[]
            {
                new RegValue(HKCU, Cdm, "RotatingLockScreenOverlayEnabled", DW, 0, 1),
                new RegValue(HKCU, Cdm, "SubscribedContent-338387Enabled", DW, 0, 1)
            }
        },
        new()
        {
            Id = "bing", Title = "No Bing web results in Start search", Icon = "search-x", Recommended = true, Restart = "signout",
            Description = "Start search only searches your PC. Sets BingSearchEnabled and the DisableSearchBoxSuggestions policy.",
            Values = new[]
            {
                new RegValue(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", DW, 0, null),
                new RegValue(HKCU, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", DW, 1, null)
            }
        },
        new()
        {
            Id = "activity", Title = "Turn off activity history", Icon = "history", Recommended = true,
            Description = "Windows stops collecting and uploading the apps, files and sites you use (Timeline policies).",
            Values = new[]
            {
                new RegValue(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", DW, 0, null),
                new RegValue(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", DW, 0, null),
                new RegValue(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", DW, 0, null)
            }
        },
        new()
        {
            Id = "applaunch", Title = "Don't track app launches", Icon = "mouse-pointer-click", Restart = "signout",
            Description = "Windows stops recording which apps you start. Start and search lose their \"Most used\" lists.",
            Values = new[] { new RegValue(HKCU, ExplorerAdv, "Start_TrackProgs", DW, 0, 1) }
        },
        new()
        {
            Id = "tips", Title = "No \"tips and suggestions\" notifications", Icon = "bell-off", Recommended = true,
            Description = "Turns off tips notifications, the welcome experience after updates and \"finish setting up\" prompts.",
            Values = new[]
            {
                new RegValue(HKCU, Cdm, "SubscribedContent-338389Enabled", DW, 0, 1),
                new RegValue(HKCU, Cdm, "SoftLandingEnabled", DW, 0, 1),
                new RegValue(HKCU, Cdm, "SubscribedContent-310093Enabled", DW, 0, 1),
                new RegValue(HKCU, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", DW, 0, 1)
            }
        },
        new()
        {
            Id = "copilot", Title = "Turn off Copilot in Windows", Icon = "bot-off", Restart = "signout", MinBuild = 22000,
            Description = "Sets the TurnOffWindowsCopilot policy. The separate Copilot app, if installed, can be uninstalled in Settings.",
            Values = new[]
            {
                new RegValue(HKCU, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", DW, 1, null),
                new RegValue(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", DW, 1, null)
            }
        },
        new()
        {
            Id = "recall", Title = "Turn off Recall snapshots", Icon = "camera-off", Recommended = true, Restart = "signout", MinBuild = 26100,
            Description = "Sets the DisableAIDataAnalysis policy, so Recall does not save snapshots of your screen.",
            Values = new[]
            {
                new RegValue(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", DW, 1, null),
                new RegValue(HKCU, @"Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", DW, 1, null)
            }
        }
    };

    /// <summary>Browser policies that turn off each browser's own DNS-over-HTTPS ("Secure DNS").</summary>
    public static readonly SwitchDef BrowserDoh = new()
    {
        Id = "browser-doh", Title = "Turn off Secure DNS in browsers", Icon = "globe", Restart = "browser",
        Description = "Policies for Chrome, Edge, Brave and Firefox, so they use the system DNS (and this ad blocker).",
        Values = new[]
        {
            new RegValue(HKLM, @"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode", SZ, "off", null),
            new RegValue(HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "DnsOverHttpsMode", SZ, "off", null),
            new RegValue(HKLM, @"SOFTWARE\Policies\BraveSoftware\Brave", "DnsOverHttpsMode", SZ, "off", null),
            new RegValue(HKLM, @"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS", "Enabled", DW, 0, null)
        }
    };

    public static SwitchDef? Find(string id) => id == BrowserDoh.Id ? BrowserDoh : Windows.FirstOrDefault(s => s.Id == id);

    // ================= State =================

    /// <summary>"on" (all values private), "off" or "partial".</summary>
    public static string State(SwitchDef def)
    {
        int on = def.Values.Count(v => Equal(Read(v.Hive, v.Path, v.Name, out _), v.On));
        return on == def.Values.Length ? "on" : on == 0 ? "off" : "partial";
    }

    /// <summary>Per-value states (used for the browser rows).</summary>
    public static bool ValueOn(RegValue v) => Equal(Read(v.Hive, v.Path, v.Name, out _), v.On);

    private static string? TelemetryDetail()
    {
        var policy = Read(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", out _);
        var setting = Read(HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", out _);
        static string Level(object? v) => Convert.ToInt32(v ?? -1) switch
        {
            0 => "Security (off)",
            1 => "Required",
            2 => "Enhanced",
            3 => "Optional",
            _ => "Unknown"
        };
        if (policy != null) return "Policy: " + Level(policy);
        return setting != null ? "No policy · Settings: " + Level(setting) : "No policy set";
    }

    // ================= Changes =================

    public static void TurnOn(SwitchDef def, Dictionary<string, List<SavedRegValue>> backups, bool elevated, ChangePlan plan)
    {
        if (!CheckAdmin(def, elevated, plan)) return;
        if (!backups.ContainsKey(def.Id))
        {
            var saved = def.Values.Select(Capture).ToList();
            plan.Add("Remember the current values for undo");
            if (!plan.DryRun) backups[def.Id] = saved;
        }
        foreach (var v in def.Values) Write(v.Hive, v.Path, v.Name, v.Kind, v.On, plan);
    }

    /// <summary>Back to the saved values (undo) or, with nothing saved, to Windows' defaults.</summary>
    public static void TurnOff(SwitchDef def, Dictionary<string, List<SavedRegValue>> backups, bool elevated, ChangePlan plan)
    {
        if (!CheckAdmin(def, elevated, plan)) return;
        if (backups.ContainsKey(def.Id))
        {
            Undo(def, backups, elevated, plan);
            return;
        }
        foreach (var v in def.Values) Write(v.Hive, v.Path, v.Name, v.Kind, v.Off, plan);
    }

    public static void Undo(SwitchDef def, Dictionary<string, List<SavedRegValue>> backups, bool elevated, ChangePlan plan)
    {
        if (!backups.TryGetValue(def.Id, out var saved)) return;
        if (!CheckAdmin(def, elevated, plan)) return;
        int before = plan.Errors.Count;
        foreach (var s in saved)
        {
            var hive = s.Hive == "HKLM" ? HKLM : HKCU;
            if (!s.Existed) Write(hive, s.Path, s.Name, RegistryValueKind.Unknown, null, plan);
            else
            {
                var kind = Enum.TryParse<RegistryValueKind>(s.Kind, out var k) ? k : RegistryValueKind.String;
                object value = kind switch
                {
                    RegistryValueKind.DWord => int.TryParse(s.Value, out int i) ? i : 0,
                    RegistryValueKind.QWord => long.TryParse(s.Value, out long l) ? l : 0L,
                    _ => s.Value
                };
                Write(hive, s.Path, s.Name, kind, value, plan);
            }
        }
        if (!plan.DryRun && plan.Errors.Count == before) backups.Remove(def.Id);
    }

    private static bool CheckAdmin(SwitchDef def, bool elevated, ChangePlan plan)
    {
        if (!def.NeedsAdmin || elevated) return true;
        if (plan.DryRun)
        {
            plan.Add($"(\"{def.Title}\" needs administrator; the installed app runs as administrator)");
            return true;
        }
        plan.Errors.Add($"\"{def.Title}\" needs administrator.");
        return false;
    }

    private static SavedRegValue Capture(RegValue v)
    {
        var value = Read(v.Hive, v.Path, v.Name, out var kind);
        return new SavedRegValue
        {
            Hive = v.HiveName,
            Path = v.Path,
            Name = v.Name,
            Existed = value != null,
            Kind = value != null ? kind.ToString() : "",
            Value = value switch { null => "", byte[] b => Convert.ToBase64String(b), string[] a => string.Join("\n", a), _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "" }
        };
    }

    // ================= Registry =================

    private static RegistryKey Base(RegistryHive hive) => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    public static object? Read(RegistryHive hive, string path, string name, out RegistryValueKind kind)
    {
        kind = RegistryValueKind.Unknown;
        try
        {
            using var root = Base(hive);
            using var key = root.OpenSubKey(path);
            var value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value != null) kind = key!.GetValueKind(name);
            return value;
        }
        catch
        {
            return null;
        }
    }

    private static bool Equal(object? current, object expected)
    {
        if (current == null) return false;
        if (expected is int i) return current is int c && c == i;
        return string.Equals(Convert.ToString(current), Convert.ToString(expected), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Sets (or with a null value deletes) a registry value, or only records it in dry-run mode.</summary>
    private static void Write(RegistryHive hive, string path, string name, RegistryValueKind kind, object? value, ChangePlan plan)
    {
        string hiveName = hive == HKLM ? "HKLM" : "HKCU";
        plan.Add(value == null
            ? $@"Delete {hiveName}\{path}\{name}"
            : $@"{hiveName}\{path}\{name} = {value} ({(kind == RegistryValueKind.DWord ? "DWORD" : kind.ToString())})");
        if (plan.DryRun) return;
        try
        {
            using var root = Base(hive);
            if (value == null)
            {
                using var key = root.OpenSubKey(path, writable: true);
                key?.DeleteValue(name, throwOnMissingValue: false);
            }
            else
            {
                using var key = root.CreateSubKey(path, writable: true);
                key.SetValue(name, value, kind);
            }
        }
        catch (UnauthorizedAccessException)
        {
            plan.Errors.Add($@"Access denied to {hiveName}\{path} (needs administrator).");
        }
        catch (Exception ex)
        {
            plan.Errors.Add(ex.Message);
        }
    }
}
