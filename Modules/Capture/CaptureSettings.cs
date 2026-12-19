using System.IO;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>Area relative to a display, physical pixels.</summary>
internal sealed class SavedArea
{
    public string Display { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>Capture module settings (config.json, "capture").</summary>
internal sealed class CaptureSettings
{
    /// <summary>Output folder; empty = Videos\MultiKey Captures.</summary>
    public string Folder { get; set; } = "";
    /// <summary>auto, h264_qsv, h264_nvenc, h264_amf or libx264.</summary>
    public string Encoder { get; set; } = "auto";
    public List<string> WorkingEncoders { get; set; } = new();
    public List<string> ZeroCopyEncoders { get; set; } = new();
    /// <summary>The ffmpeg build the encoder test ran with (re-test after an update).</summary>
    public string EncodersTestedWith { get; set; } = "";

    public string MicId { get; set; } = "";

    // Instant replay
    public bool ReplayEnabled { get; set; }
    public int ReplaySeconds { get; set; } = 30;
    public string ReplayDisplay { get; set; } = "";
    public SavedArea? ReplayArea { get; set; }
    public int ReplayFps { get; set; } = 60;
    public int ReplayQuality { get; set; } = 1;
    public bool ReplaySystemAudio { get; set; } = true;
    public bool ReplayMic { get; set; }

    // Screen recorder
    public string RecMode { get; set; } = "display";
    public string RecDisplay { get; set; } = "";
    public int RecFps { get; set; } = 30;
    public int RecQuality { get; set; } = 1;
    public bool RecSystemAudio { get; set; } = true;
    public bool RecMic { get; set; }
    public bool RecCursor { get; set; } = true;
    public int Countdown { get; set; } = 3;
    public bool Webcam { get; set; }
    public string WebcamName { get; set; } = "";
    public int WebcamSize { get; set; } = 220;
    public string WebcamPosition { get; set; } = "bottom-right";

    // GIF maker
    public int GifFps { get; set; } = 15;
    public int GifWidth { get; set; } = 640;
    public int GifMaxSeconds { get; set; } = 10;

    // Key overlay
    public bool OverlayOn { get; set; }
    public string OverlayPosition { get; set; } = "bottom-center";
    public string OverlayDisplay { get; set; } = "";
    public int OverlayScale { get; set; } = 100;
    public bool OverlayHideTyping { get; set; }
    public bool OverlayMouse { get; set; } = true;

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MultiKey Captures");

    public string EffectiveFolder => string.IsNullOrWhiteSpace(Folder) ? DefaultFolder : Folder;

    public void Clamp()
    {
        ReplaySeconds = Math.Clamp(ReplaySeconds, 15, 120);
        ReplayFps = ReplayFps >= 45 ? 60 : 30;
        RecFps = RecFps >= 45 ? 60 : 30;
        ReplayQuality = Math.Clamp(ReplayQuality, 0, 2);
        RecQuality = Math.Clamp(RecQuality, 0, 2);
        Countdown = Countdown is 0 or 3 or 5 or 10 ? Countdown : 3;
        WebcamSize = Math.Clamp(WebcamSize, 120, 480);
        GifFps = Math.Clamp(GifFps, 5, 30);
        GifWidth = GifWidth == 0 ? 0 : Math.Clamp(GifWidth, 160, 1920);
        GifMaxSeconds = Math.Clamp(GifMaxSeconds, 3, 30);
        OverlayScale = Math.Clamp(OverlayScale, 70, 200);
        if (RecMode is not ("display" or "window" or "region")) RecMode = "display";
        string[] positions = { "bottom-center", "bottom-left", "bottom-right", "top-left", "top-right" };
        if (!positions.Contains(OverlayPosition)) OverlayPosition = "bottom-center";
        if (!positions.Contains(WebcamPosition) || WebcamPosition == "bottom-center") WebcamPosition = "bottom-right";
        WorkingEncoders ??= new();
        ZeroCopyEncoders ??= new();
    }
}
