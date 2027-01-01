namespace PatBaumgartner.Clapper.Core.Domain;

/// <summary>Your colors, font and logo, applied to every export of a project.</summary>
public sealed class BrandKit
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Primary brand color as "#RRGGBB": title boxes and the frame around the video.</summary>
    public string PrimaryColor { get; set; } = "#1E5AA8";

    /// <summary>Accent brand color as "#RRGGBB": the ring around the camera bubble.</summary>
    public string AccentColor { get; set; } = "#E91E63";

    /// <summary>Font family used for titles and captions, if installed on the machine.</summary>
    public string? FontFamily { get; set; }

    /// <summary>Path to a logo image (PNG with transparency works best), shown in the top right corner.</summary>
    public string? LogoPath { get; set; }

    /// <summary>True for "#RRGGBB".</summary>
    public static bool IsHexColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit);

    public static BrandKit FromJson(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<BrandKit>(json, ClapperJson.Options)
            ?? throw new InvalidDataException("Brand kit could not be parsed.");

    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, ClapperJson.Options);
}

/// <summary>A ready-made export target: resolution and framing for one destination.</summary>
/// <param name="Id">Stable id used on the command line and over MCP.</param>
/// <param name="DisplayName">Human readable name.</param>
/// <param name="Width">Output width in pixels.</param>
/// <param name="Height">Output height in pixels.</param>
/// <param name="Description">What this profile is for.</param>
public sealed record ExportProfile(string Id, string DisplayName, int Width, int Height, string Description)
{
    /// <summary>Frames per second of the finished file.</summary>
    public int Framerate { get; init; } = 30;

    /// <summary>File extension without the dot; "gif" renders a silent, looping image.</summary>
    public string Format { get; init; } = "mp4";

    public bool IsGif => Format == "gif";

    public static readonly ExportProfile YouTube = new("youtube", "YouTube (16:9 1080p)", 1920, 1080, "Standard landscape video for YouTube.");

    public static readonly ExportProfile Shorts = new("shorts", "Shorts / TikTok / Reels (9:16)", 1080, 1920, "Vertical video for Shorts, TikTok and Reels.");

    public static readonly ExportProfile LinkedIn = new("linkedin", "LinkedIn (16:9 1080p)", 1920, 1080, "Landscape video for the LinkedIn feed.");

    public static readonly ExportProfile X = new("x", "X / Twitter (16:9 720p)", 1280, 720, "Lighter landscape video for X.");

    public static readonly ExportProfile Gif = new("gif", "GIF (for issues and READMEs)", 960, 540, "Short, silent, looping clip for a pull request, an issue or a README.")
    {
        Framerate = 12,
        Format = "gif",
    };

    public static IReadOnlyList<ExportProfile> All { get; } = [YouTube, Shorts, LinkedIn, X, Gif];

    /// <summary>Every video profile: what "all profiles" means. A GIF of a whole tutorial would be gigantic.</summary>
    public static IReadOnlyList<ExportProfile> Videos { get; } = [YouTube, Shorts, LinkedIn, X];

    public static ExportProfile FromId(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown export profile '{id}'. Known profiles: {string.Join(", ", All.Select(p => p.Id))}.", nameof(id));
}
