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

    public AppConfig Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return new AppConfig();
                }

                string json = File.ReadAllText(_path);
                var config = JsonSerializer.Deserialize<AppConfig>(json, Options);
                return config ?? new AppConfig();
            }
            catch
            {
                // A damaged file must never prevent the app from starting.
                return new AppConfig();
            }
        }
    }

    public void Save(AppConfig config)
    {
        lock (_sync)
        {
            string json = JsonSerializer.Serialize(config, Options);
            File.WriteAllText(_path, json);
        }
    }
}
