using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MultiKeyDashboard;

/// <summary>
/// Executes the four supported action types: launch an application,
/// open a URL/folder, send a media/system command, or send a key combination.
/// </summary>
public static class ActionExecutor
{
    private static readonly Dictionary<string, ushort> MediaKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["playpause"] = 0xB3,
        ["next"] = 0xB0,
        ["prev"] = 0xB1,
        ["stop"] = 0xB2,
        ["volup"] = 0xAF,
        ["voldown"] = 0xAE,
        ["mute"] = 0xAD
    };

    /// <summary>
    /// Plays a soundboard sound by id; set by the audio service at startup.
    /// Returns null on success or an error message.
    /// </summary>
    public static Func<string, string?>? SoundPlayer { get; set; }

    private sealed record Handler(Func<string, string?> Press, Func<string, string?>? Release);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Handler> Handlers =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Lets a module add an action type for macro keys. Handlers get the action's Target and
    /// return null on success or an error message. They run on the keyboard thread, so they
    /// must return quickly (offload slow work with Task.Run). <paramref name="release"/>, if
    /// given, runs when the key is let go (e.g. push-to-talk).
    /// </summary>
    public static void Register(string type, Func<string, string?> press, Func<string, string?>? release = null) =>
        Handlers[type] = new Handler(press, release);

    /// <summary>The action types modules have registered, for pickers and rule validation.</summary>
    public static IReadOnlyCollection<string> RegisteredTypes => Handlers.Keys.ToArray();

    /// <summary>Called by the keyboard thread when a bound key is released.</summary>
    public static void Release(ActionConfig action)
    {
        try
        {
            if (Handlers.TryGetValue(action.Type, out var handler) && handler.Release != null)
            {
                handler.Release(action.Target);
            }
        }
        catch
        {
            // A failing release handler must never break typing.
        }
    }

    public static bool Run(ActionConfig action) => Run(action, out _);

    private static bool PlaySound(string soundId, out string? error)
    {
        error = null;
        if (SoundPlayer == null)
        {
            error = "Audio is not available.";
            return false;
        }
        error = SoundPlayer(soundId);
        return error == null;
    }

    public static bool Run(ActionConfig action, out string? error)
    {
        error = null;
        try
        {
            if (Handlers.TryGetValue(action.Type, out var handler))
            {
                error = handler.Press(action.Target);
                return error == null;
            }

            return action.Type switch
            {
                "launch" => Launch(action.Target, out error),
                "open" => OpenTarget(action.Target, out error),
                "media" => Media(action.Target, out error),
                "shortcut" => Shortcut(action.Target, out error),
                "sound" => PlaySound(action.Target, out error),
                _ => Fail($"Unknown action type '{action.Type}'.", out error)
            };
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }

    private static bool Launch(string target, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(target))
        {
            error = "No application selected.";
            return false;
        }

        target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (!File.Exists(target))
        {
            error = $"File not found: {target}";
            return false;
        }

        error = UserLauncher.Open(target);
        return error == null;
    }

    private static bool OpenTarget(string target, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(target))
        {
            error = "Nothing to open.";
            return false;
        }

        target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        // URLs and app links (https, mailto, steam://, com.epicgames.launcher://, spotify:, ...)
        // and shell: names such as shell:AppsFolder\<app id> for Store and Xbox apps.
        bool isUrl = target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                     || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                     || System.Text.RegularExpressions.Regex.IsMatch(target, @"^[A-Za-z][A-Za-z0-9+.\-]{1,}:(//)?[^\\]")
                        && !System.Text.RegularExpressions.Regex.IsMatch(target, @"^[A-Za-z]:[\\/]");

        if (!isUrl && !Directory.Exists(target) && !File.Exists(target))
        {
            error = $"Path not found: {target}";
            return false;
        }

        error = UserLauncher.Open(target);
        return error == null;
    }

    private static bool Media(string target, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(target))
        {
            error = "No media command selected.";
            return false;
        }

        if (target.Equals("micmute", StringComparison.OrdinalIgnoreCase))
        {
            // Windows 11 system-wide microphone mute shortcut.
            return Shortcut("Win+Alt+K", out error);
        }

        if (!MediaKeys.TryGetValue(target, out ushort vk))
        {
            error = $"Unknown media command '{target}'.";
            return false;
        }

        SendInputs(new List<NativeMethods.INPUT> { KeyInput(vk, false), KeyInput(vk, true) });
        return true;
    }

    private static bool Shortcut(string combo, out string? error)
    {
        error = null;
        var tokens = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            error = "Shortcut is empty.";
            return false;
        }

        var keys = new List<ushort>();
        foreach (var token in tokens)
        {
            if (!TryParseKey(token, out ushort vk))
            {
                error = $"Unknown key '{token}'.";
                return false;
            }
            keys.Add(vk);
        }

        var inputs = new List<NativeMethods.INPUT>();
        foreach (ushort vk in keys)
        {
            inputs.Add(KeyInput(vk, false));
        }
        for (int i = keys.Count - 1; i >= 0; i--)
        {
            inputs.Add(KeyInput(keys[i], true));
        }

        SendInputs(inputs);
        return true;
    }

    private static void SendInputs(List<NativeMethods.INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static NativeMethods.INPUT KeyInput(ushort virtualKey, bool keyUp) => new()
    {
        type = NativeMethods.InputKeyboard,
        u = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = virtualKey,
                dwFlags = keyUp ? NativeMethods.KeyEventKeyUp : 0
            }
        }
    };

    private static readonly Dictionary<string, ushort> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 0x11,
        ["Control"] = 0x11,
        ["Shift"] = 0x10,
        ["Alt"] = 0x12,
        ["Win"] = 0x5B,
        ["Windows"] = 0x5B,
        ["Enter"] = 0x0D,
        ["Return"] = 0x0D,
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
        ["Tab"] = 0x09,
        ["Space"] = 0x20,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Del"] = 0x2E,
        ["Insert"] = 0x2D,
        ["Ins"] = 0x2D,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PgUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["PgDn"] = 0x22,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["CapsLock"] = 0x14,
        ["NumLock"] = 0x90,
        ["ScrollLock"] = 0x91,
        ["PrintScreen"] = 0x2C,
        ["PrtSc"] = 0x2C,
        ["Pause"] = 0x13,
        ["Plus"] = 0xBB,
        ["Minus"] = 0xBD,
        ["Comma"] = 0xBC,
        ["Period"] = 0xBE,
        ["Slash"] = 0xBF,
        ["Backslash"] = 0xDC,
        ["Semicolon"] = 0xBA,
        ["Quote"] = 0xDE,
        ["Backtick"] = 0xC0,
        ["BracketLeft"] = 0xDB,
        ["BracketRight"] = 0xDD,
        ["PlayPause"] = 0xB3,
        ["NextTrack"] = 0xB0,
        ["PrevTrack"] = 0xB1,
        ["StopMedia"] = 0xB2,
        ["VolumeUp"] = 0xAF,
        ["VolumeDown"] = 0xAE,
        ["VolumeMute"] = 0xAD,
        ["Sleep"] = 0x5F
    };

    private static bool TryParseKey(string token, out ushort virtualKey)
    {
        virtualKey = 0;

        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z')
            {
                virtualKey = c;
                return true;
            }
            if (c is >= '0' and <= '9')
            {
                virtualKey = c;
                return true;
            }

            switch (token[0])
            {
                case '-': virtualKey = 0xBD; return true;
                case '=': virtualKey = 0xBB; return true;
                case ',': virtualKey = 0xBC; return true;
                case '.': virtualKey = 0xBE; return true;
                case '/': virtualKey = 0xBF; return true;
                case ';': virtualKey = 0xBA; return true;
                case '\'': virtualKey = 0xDE; return true;
                case '`': virtualKey = 0xC0; return true;
                case '[': virtualKey = 0xDB; return true;
                case ']': virtualKey = 0xDD; return true;
                case '\\': virtualKey = 0xDC; return true;
            }
        }

        if (NamedKeys.TryGetValue(token, out virtualKey))
        {
            return true;
        }

        if (token.StartsWith('F') && int.TryParse(token[1..], out int functionNumber)
            && functionNumber is >= 1 and <= 24)
        {
            virtualKey = (ushort)(0x70 + functionNumber - 1);
            return true;
        }

        if (token.StartsWith("Numpad", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(token[6..], out int numpadNumber) && numpadNumber is >= 0 and <= 9)
        {
            virtualKey = (ushort)(0x60 + numpadNumber);
            return true;
        }

        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(token[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out virtualKey))
        {
            return true;
        }

        return false;
    }

    // ---------- Auto-detection of common installed applications ----------

    private static readonly Dictionary<string, string[]> CommonAppExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["discord"] = new[] { "Discord.exe" },
        ["spotify"] = new[] { "Spotify.exe" },
        ["chrome"] = new[] { "chrome.exe" },
        ["obs"] = new[] { "obs64.exe" },
        ["vscode"] = new[] { "Code.exe" }
    };

    /// <summary>
    /// Finds a well-known application (discord, spotify, chrome, obs, vscode)
    /// through the registry App Paths keys, common install folders, and
    /// versioned Discord app folders. Returns null when nothing was found.
    /// </summary>
    public static string? ResolveCommonApp(string app)
    {
        if (!CommonAppExeNames.TryGetValue(app, out var exeNames))
        {
            return null;
        }

        foreach (var exe in exeNames)
        {
            string? path = FindInAppPaths(exe);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                return path;
            }
        }

        foreach (var candidate in FallbackPaths(app))
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // Discord installs into %LocalAppData%\Discord\app-<version>\Discord.exe.
        if (app.Equals("discord", StringComparison.OrdinalIgnoreCase))
        {
            string discordRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord");
            if (Directory.Exists(discordRoot))
            {
                var newest = Directory.GetDirectories(discordRoot, "app-*")
                    .Select(dir => Path.Combine(dir, "Discord.exe"))
                    .Where(path => File.Exists(path))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (newest != null) return newest;
            }
        }

        return null;
    }

    private static IEnumerable<string> FallbackPaths(string app)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        return app.ToLowerInvariant() switch
        {
            "chrome" => new[]
            {
                Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe")
            },
            "spotify" => new[] { Path.Combine(appData, "Spotify", "Spotify.exe") },
            "obs" => new[]
            {
                Path.Combine(programFiles, "obs-studio", "bin", "64bit", "obs64.exe"),
                Path.Combine(programFilesX86, "obs-studio", "bin", "64bit", "obs64.exe")
            },
            "vscode" => new[]
            {
                Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe"),
                Path.Combine(programFiles, "Microsoft VS Code", "Code.exe")
            },
            _ => Array.Empty<string>()
        };
    }

    private static string? FindInAppPaths(string exeName)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(
                        $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
                    if (key?.GetValue(null) is string value && !string.IsNullOrWhiteSpace(value))
                    {
                        return value.Trim().Trim('"');
                    }
                }
                catch
                {
                    // Inaccessible registry view; try the next one.
                }
            }
        }
        return null;
    }
}
