namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>Where the camera bubble sits when a take was recorded with a camera.</summary>
public enum CameraPosition
{
    /// <summary>Leave the camera out of the video.</summary>
    Off,
    BottomRight,
    BottomLeft,
    TopRight,
    TopLeft,
}

/// <summary>What happens with the words of a transcribed take.</summary>
public enum CaptionMode
{
    Off,

    /// <summary>A .srt file next to the video, for YouTube and players.</summary>
    Srt,

    /// <summary>A .vtt file next to the video, for web pages.</summary>
    Vtt,

    /// <summary>Rendered into the picture, for feeds that play without sound.</summary>
    Burn,
}

/// <summary>What fills the frame around a video that has another shape than the export profile.</summary>
public enum FrameBackground
{
    /// <summary>The brand color, or black without a brand kit.</summary>
    Solid,

    /// <summary>A soft, blurred copy of the video itself.</summary>
    Blur,
}

/// <summary>How to finish an export, beyond the accepted edits and the profile.</summary>
public sealed record ExportOptions
{
    public static ExportOptions Default { get; } = new();

    /// <summary>Position of the camera bubble; ignored for takes without a camera.</summary>
    public CameraPosition Camera { get; init; } = CameraPosition.BottomRight;

    /// <summary>Captions; ignored for takes without a transcript.</summary>
    public CaptionMode Captions { get; init; }

    public FrameBackground Background { get; init; }

    /// <summary>Remove steady background noise and level the voice to a loudness that suits the web.</summary>
    public bool CleanVoice { get; init; }
}
