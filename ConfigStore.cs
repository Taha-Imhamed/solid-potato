using System.Text.Json;
using System.IO;

namespace MultiKeyDashboard;

/// <summary>
/// Loads and saves the dashboard configuration to
/// %APPDATA%\MultiKeyDashboard\config.json.
/// </summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly object _sync = new();
    private readonly string _path;

    public ConfigStore()
    {
        string directory = Modules.ModuleHost.DataDirectory;
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "config.json");
    }

    public string FilePath => _path;

    /// <summary>Settings file format. Raise it when a change needs <see cref="Migrate"/> to convert old files.</summary>
    public const int CurrentSchema = 1;

    public AppConfig Load()
    {
        lock (_sync)
        {
            if (!File.Exists(_path) && !File.Exists(BackupPath))
            {
                return new AppConfig { Schema = CurrentSchema };
            }

            // The main file, then the copy kept from the previous save.
            foreach (string candidate in new[] { _path, BackupPath })
            {
                if (TryRead(candidate, out AppConfig? config))
                {
                    if (candidate != _path)
                    {
                        // The main file is damaged: keep it for inspection and go on with the backup.
                        Quarantine(_path);
                    }
                    return Migrate(config!);
                }
            }

            // Both copies are unreadable. Keep them, so the next save cannot overwrite the user's
            // settings with an empty file, and start with defaults.
            Quarantine(_path);
            Quarantine(BackupPath);
            return new AppConfig { Schema = CurrentSchema };
        }
    }

    public void Save(AppConfig config)
    {
        lock (_sync)
        {
            config.Schema = CurrentSchema;
            string json = JsonSerializer.Serialize(config, Options);

            // Write a new file and swap it in, so a crash or power cut mid-save never leaves a
            // half-written config. The previous good file becomes config.json.bak.
            string temp = _path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_path) && TryRead(_path, out _))
            {
                File.Replace(temp, _path, BackupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temp, _path, overwrite: true);
            }
        }
    }

    private string BackupPath => _path + ".bak";

    private static bool TryRead(string path, out AppConfig? config)
    {
        config = null;
        try
        {
            if (!File.Exists(path)) return false;
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return false;
            config = JsonSerializer.Deserialize<AppConfig>(json, Options);
            return config != null;
        }
        catch
        {
            return false;
        }
    }

    private static void Quarantine(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Move(path, $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
            }
        }
        catch
        {
            // Leave it where it is; Save still writes through a temp file.
        }
    }

    /// <summary>
    /// Converts settings saved by an older version. Files from before the format had a number
    /// (2.0.x) are schema 0 and need no conversion. Before converting, the old file is copied to
    /// config.schema-N.json so an update can never lose settings.
    /// </summary>
    private AppConfig Migrate(AppConfig config)
    {
        if (config.Schema >= CurrentSchema) return config;
        try
        {
            string keep = Path.Combine(Path.GetDirectoryName(_path)!, $"config.schema-{config.Schema}.json");
            if (!File.Exists(keep) && File.Exists(_path)) File.Copy(_path, keep);
        }
        catch
        {
        }

        // Schema 0 -> 1: nothing to convert; the number is recorded on the next save.
        config.Schema = CurrentSchema;
        return config;
    }
}
