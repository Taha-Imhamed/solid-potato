using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>One HttpClient for the Media module (lyrics, Spotify), plus small file helpers.</summary>
internal static class MediaHttp
{
    /// <summary>Identifies the app to web services. Contains no personal information.</summary>
    public const string UserAgent = "MultiKeyDashboard/1.0.0 (Windows desktop media dashboard)";

    public static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = true
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>Writes a file through a temp file so a crash never leaves half a file.</summary>
    public static void WriteAtomic(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllBytes(temp, data);
        try
        {
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }

    /// <summary>The media folder under the app's data directory.</summary>
    public static string DataFolder(string dataDirectory, string? sub = null)
    {
        string dir = Path.Combine(dataDirectory, "media");
        return sub == null ? dir : Path.Combine(dir, sub);
    }
}
