using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Discord;

internal sealed record DiscordProbe(bool Running, string? Flavor, string? ExePath, bool? MicInUse, long MicSince);

/// <summary>Read-only checks: is Discord running, and is it using the microphone right now.</summary>
internal static class DiscordStatus
{
    private static readonly (string Process, string Flavor)[] Flavors =
    {
        ("Discord", "Discord"), ("DiscordPTB", "Discord PTB"), ("DiscordCanary", "Discord Canary"), ("DiscordDevelopment", "Discord Dev")
    };

    private const string MicKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged";

    private static readonly Regex ChannelLink = new(
        @"^(?:https?://)?(?:(?:www|ptb|canary)\.)?discord(?:app)?\.com/channels/(@me|\d{5,25})/(\d{5,25})/?(?:\d{5,25})?/?(?:[?#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AppLink = new(
        @"^discord://-?/channels/(@me|\d{5,25})/(\d{5,25})/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Test copies only: pretend Discord is closed so the "not running" paths can be checked without touching the real Discord.</summary>
    public static volatile bool SimulateClosed;

    private static long _checkedAt;
    private static volatile bool _lastRunning;

    /// <summary>Last known "Discord is running" and whether it was checked in the last <paramref name="maxAgeMs"/>.</summary>
    public static bool TryCached(int maxAgeMs, out bool running)
    {
        running = _lastRunning;
        return Environment.TickCount64 - Interlocked.Read(ref _checkedAt) < maxAgeMs;
    }

    /// <summary>Full check (process list + microphone registry). Takes a few ms: call off the keyboard thread.</summary>
    public static DiscordProbe Probe()
    {
        bool running = false;
        string? flavor = null;
        string? exe = null; // not looked up: reading another process's modules is slow
        int session = -1;
        try { session = Process.GetCurrentProcess().SessionId; } catch { }

        // One process snapshot (GetProcessesByName would take a full snapshot per name).
        Process[] all;
        try { all = Process.GetProcesses(); }
        catch { all = Array.Empty<Process>(); }
        int best = int.MaxValue;
        foreach (var p in all)
        {
            try
            {
                int rank = Array.FindIndex(Flavors, f => f.Process.Equals(p.ProcessName, StringComparison.OrdinalIgnoreCase));
                if (rank < 0 || rank >= best || (session >= 0 && p.SessionId != session)) continue;
                best = rank;
                running = true;
                flavor = Flavors[rank].Flavor;
            }
            catch
            {
                // Exited meanwhile.
            }
            finally
            {
                p.Dispose();
            }
        }
        if (SimulateClosed) (running, flavor, exe) = (false, null, null);

        _lastRunning = running;
        Interlocked.Exchange(ref _checkedAt, Environment.TickCount64);

        var (inUse, since) = MicUse();
        return new DiscordProbe(running, flavor, exe, running ? inUse : (inUse == null ? null : false), since);
    }

    /// <summary>
    /// Windows records microphone use per desktop app under CapabilityAccessManager. An entry for a
    /// Discord exe with LastUsedTimeStop == 0 means it has the microphone open (in a call).
    /// Returns null when Windows has no entry for Discord (privacy setting off, or never used).
    /// </summary>
    private static (bool? InUse, long Since) MicUse()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(MicKey);
            if (key == null) return (null, 0);
            bool found = false;
            foreach (string sub in key.GetSubKeyNames())
            {
                string file = sub.Replace('#', '\\');
                string exe = Path.GetFileNameWithoutExtension(file);
                if (!Flavors.Any(f => f.Process.Equals(exe, StringComparison.OrdinalIgnoreCase))) continue;
                found = true;
                using var entry = key.OpenSubKey(sub);
                if (entry == null) continue;
                long start = ToLong(entry.GetValue("LastUsedTimeStart"));
                long stop = ToLong(entry.GetValue("LastUsedTimeStop"));
                if (start > 0 && stop == 0)
                {
                    long since = 0;
                    try { since = DateTimeOffset.FromFileTime(start).ToUnixTimeSeconds(); } catch { }
                    return (true, since);
                }
            }
            return (found ? false : null, 0);
        }
        catch
        {
            return (null, 0);
        }
    }

    private static long ToLong(object? value) => value switch
    {
        long l => l,
        int i => i,
        byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
        _ => 0
    };

    /// <summary>Turns a pasted channel link into discord://-/channels/&lt;guild&gt;/&lt;channel&gt;, or null.</summary>
    public static string? ToAppLink(string link, out string guild, out string channel)
    {
        guild = channel = "";
        link = (link ?? "").Trim().Trim('<', '>', '"');
        var m = ChannelLink.Match(link);
        if (!m.Success) m = AppLink.Match(link);
        if (!m.Success) return null;
        guild = m.Groups[1].Value;
        channel = m.Groups[2].Value;
        return $"discord://-/channels/{guild}/{channel}";
    }
}
