namespace Clapper.Core.Domain;

/// <summary>Your colors, fonts and logo, applied to link cards, lower thirds and captions at export time.</summary>
public sealed class BrandKit
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Primary brand color as "#RRGGBB".</summary>
    public string PrimaryColor { get; set; } = "#1E5AA8";

    /// <summary>Accent brand color as "#RRGGBB".</summary>
    public string AccentColor { get; set; } = "#E91E63";

    /// <summary>Font family used for titles and captions, if installed on the machine.</summary>
    public string? FontFamily { get; set; }

    /// <summary>Absolutely or relative path to a logo image used on link cards and lower thirds.</summary>
    public string? LogoPath { get; set; }

    /// <summary>Display name shown on link cards, e.g. your channel name.</summary>
    public string? DisplayName { get; set; }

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
    public static readonly ExportProfile YouTube = new("youtube", "YouTube (16:9 1080p)", 1920, 1080, "Standard landscape video for YouTube.");

    public static readonly ExportProfile Shorts = new("shorts", "Shorts / TikTok / Reels (9:16)", 1080, 1920, "Vertical video for Shorts, TikTok and Reels.");

    public static readonly ExportProfile LinkedIn = new("linkedin", "LinkedIn (16:9 1080p)", 1920, 1080, "Landscape video for the LinkedIn feed.");

    public static readonly ExportProfile X = new("x", "X / Twitter (16:9 720p)", 1280, 720, "Lighter landscape video for X.");

    public static IReadOnlyList<ExportProfile> All { get; } = [YouTube, Shorts, LinkedIn, X];

    public static ExportProfile FromId(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown export profile '{id}'. Known profiles: {string.Join(", ", All.Select(p => p.Id))}.", nameof(id));
}
