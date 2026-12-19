using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>
/// The person-segmentation model: MediaPipe Selfie Segmentation (general, 256 x 256), Apache-2.0, by Google.
/// The ONNX conversion is published by the "onnx-community" organisation on Hugging Face. It is downloaded
/// on first use from a pinned revision and must match a pinned SHA-256 before it is loaded.
/// </summary>
internal static class SegmentationModel
{
    public const string Name = "MediaPipe Selfie Segmentation";
    public const string License = "Apache-2.0";
    public const string Page = "https://huggingface.co/onnx-community/mediapipe_selfie_segmentation";
    public const string Url = "https://huggingface.co/onnx-community/mediapipe_selfie_segmentation/resolve/be49485c8e027524be38591817fc5cd31bd9d00e/onnx/model.onnx";
    public const string Sha256 = "3241ac4ad8aa35bdaf33946776db29f7c283a413aa0b0dacb9483594b4531aad";
    public const long Size = 462_352;
    private const long MaxBytes = 4 * 1024 * 1024;

    public static string PathIn(string dataDirectory) =>
        System.IO.Path.Combine(dataDirectory, "studio", "models", "selfie_segmentation.onnx");

    /// <summary>True when the file is there and matches the pinned hash.</summary>
    public static bool Verify(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != Size) return false;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool HostAllowed(string host) =>
        host.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".huggingface.co", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".hf.co", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Downloads the model (https only, known hosts, size-capped), checks the SHA-256 and only then moves it
    /// into place. Throws with a message for the user.
    /// </summary>
    public static async Task DownloadAsync(string destination, Action<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
        string temp = destination + ".download";
        try { File.Delete(temp); } catch { }
        using var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/1.0");
        try
        {
            using var response = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var final = response.RequestMessage?.RequestUri;
            if (final == null || final.Scheme != Uri.UriSchemeHttps || !HostAllowed(final.Host))
                throw new InvalidOperationException("Unexpected download host: " + final?.Host);
            long? total = response.Content.Headers.ContentLength;
            if (total > MaxBytes) throw new InvalidOperationException("The download is unexpectedly large.");

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > MaxBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                    sha.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress(Math.Min(1, done / (double)(total > 0 ? total.Value : Size)));
                }
            }
            string hash = Convert.ToHexString(sha.GetHashAndReset());
            if (!hash.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The downloaded model failed its integrity check (SHA-256 mismatch), so it was not used.");
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}

/// <summary>Runs the segmentation model with ONNX Runtime on the CPU. One instance, one thread.</summary>
internal sealed class Segmenter : IDisposable
{
    private readonly InferenceSession _session;
    private readonly RunOptions _run = new();
    private readonly OrtValue _inputValue;
    private readonly float[] _input;
    private readonly string[] _inputNames;
    private readonly string[] _outputNames;
    private readonly bool _channelsLast;

    public int Width { get; }
    public int Height { get; }

    private Segmenter(InferenceSession session)
    {
        _session = session;
        var input = session.InputMetadata.First();
        int[] dims = input.Value.Dimensions;
        if (dims.Length != 4) throw new InvalidDataException("Unexpected model input.");
        _channelsLast = dims[3] == 3;
        Height = _channelsLast ? dims[1] : dims[2];
        Width = _channelsLast ? dims[2] : dims[3];
        if (Width is < 16 or > 1024 || Height is < 16 or > 1024) throw new InvalidDataException("Unexpected model input size.");
        _input = new float[Width * Height * 3];
        long[] shape = _channelsLast ? new long[] { 1, Height, Width, 3 } : new long[] { 1, 3, Height, Width };
        _inputValue = OrtValue.CreateTensorValueFromMemory(_input, shape);
        _inputNames = new[] { input.Key };
        _outputNames = new[] { session.OutputMetadata.First().Key };
    }

    public static Segmenter Load(string path)
    {
        if (!SegmentationModel.Verify(path)) throw new InvalidDataException("The segmentation model is missing or damaged. Download it again.");
        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 2),
            InterOpNumThreads = 1
        };
        // Idle worker threads sleep instead of spinning: a little slower per frame, far less CPU at 30 fps.
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        // Read the bytes ourselves so the file that was hashed is the one that is loaded.
        byte[] bytes = File.ReadAllBytes(path);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(SegmentationModel.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The segmentation model changed on disk. Download it again.");
        return new Segmenter(new InferenceSession(bytes, options));
    }

    /// <summary>
    /// Segments a BGRA frame. <paramref name="mask"/> (Width x Height) receives the chance, 0..1, that each
    /// pixel is a person.
    /// </summary>
    public void Run(byte[] bgra, int width, int height, float[] mask)
    {
        Fill(bgra, width, height);
        using var results = _session.Run(_run, _inputNames, new[] { _inputValue }, _outputNames);
        var output = results[0].GetTensorDataAsSpan<float>();
        int pixels = Width * Height;
        if (output.Length == pixels)
        {
            output.CopyTo(mask);
        }
        else if (output.Length == pixels * 2)
        {
            // Two classes (background, person): softmax.
            long[] shape = results[0].GetTensorTypeAndShape().Shape;
            bool last = shape.Length == 4 && shape[3] == 2;
            for (int i = 0; i < pixels; i++)
            {
                float bg = last ? output[i * 2] : output[i];
                float fg = last ? output[i * 2 + 1] : output[pixels + i];
                mask[i] = 1f / (1f + MathF.Exp(bg - fg));
            }
        }
        else
        {
            throw new InvalidDataException("Unexpected model output.");
        }
    }

    /// <summary>Area-averaged downscale of the frame into the model's RGB 0..1 input.</summary>
    private void Fill(byte[] bgra, int width, int height)
    {
        int mw = Width, mh = Height;
        const float scale = 1f / 255f;
        int plane = mw * mh;
        for (int my = 0; my < mh; my++)
        {
            int y0 = my * height / mh, y1 = Math.Max(y0 + 1, (my + 1) * height / mh);
            int stepY = Math.Max(1, (y1 - y0) / 3);
            for (int mx = 0; mx < mw; mx++)
            {
                int x0 = mx * width / mw, x1 = Math.Max(x0 + 1, (mx + 1) * width / mw);
                int stepX = Math.Max(1, (x1 - x0) / 3);
                int b = 0, g = 0, r = 0, n = 0;
                for (int y = y0; y < y1; y += stepY)
                {
                    int row = (y * width + x0) * 4;
                    for (int x = x0; x < x1; x += stepX, row += stepX * 4)
                    {
                        b += bgra[row];
                        g += bgra[row + 1];
                        r += bgra[row + 2];
                        n++;
                    }
                }
                float k = scale / n;
                int i = my * mw + mx;
                if (_channelsLast)
                {
                    _input[i * 3] = r * k;
                    _input[i * 3 + 1] = g * k;
                    _input[i * 3 + 2] = b * k;
                }
                else
                {
                    _input[i] = r * k;
                    _input[plane + i] = g * k;
                    _input[plane * 2 + i] = b * k;
                }
            }
        }
    }

    public void Dispose()
    {
        _inputValue.Dispose();
        _run.Dispose();
        _session.Dispose();
    }
}
