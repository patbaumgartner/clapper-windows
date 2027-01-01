using System.Text.Json.Serialization;

namespace PatBaumgartner.Clapper.Core.Domain;

/// <summary>What kind of change an edit proposal describes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EditKind
{
    /// <summary>Remove a time range from the take.</summary>
    Cut,

    /// <summary>Play a time range faster (or slower) instead of cutting it, so viewers still see a build finish.</summary>
    SpeedUp,

    /// <summary>Zoom into a region of the frame while a time range plays.</summary>
    Zoom,

    /// <summary>Blur a region of the frame (for example a secret visible on screen).</summary>
    Blur,

    /// <summary>A chapter marker at a point in time.</summary>
    Chapter,

    /// <summary>A title card or lower third with text.</summary>
    Title,

    /// <summary>Put the camera somewhere else for a time range: another place and size, the whole frame, or away.</summary>
    Camera,
}

/// <summary>How the person in front of the camera appears while a <see cref="EditKind.Camera"/> edit plays.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CameraLook
{
    /// <summary>A round picture on top of the screen, where <see cref="EditProposal.Region"/> says.</summary>
    Bubble,

    /// <summary>The camera fills the whole frame.</summary>
    Full,

    /// <summary>Only the screen.</summary>
    Hidden,
}

/// <summary>Whether an edit is waiting for review, approved, or refused.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EditStatus
{
    /// <summary>Waiting for the user to accept or reject it. Nothing happens until then.</summary>
    Proposed,

    /// <summary>The user approved it; it is part of the render plan.</summary>
    Accepted,

    /// <summary>The user refused it; kept for audit, never rendered.</summary>
    Rejected,
}

/// <summary>A region of the video frame in normalized coordinates: all values in [0,1].</summary>
/// <param name="X">Left edge as a fraction of the frame width.</param>
/// <param name="Y">Top edge as a fraction of the frame height.</param>
/// <param name="Width">Width as a fraction of the frame width.</param>
/// <param name="Height">Height as a fraction of the frame height.</param>
public readonly record struct EditRegion(double X, double Y, double Width, double Height)
{
    public EditRegion Clamped()
    {
        var x = Math.Clamp(X, 0, 1);
        var y = Math.Clamp(Y, 0, 1);
        var w = Math.Clamp(Width, 0, 1 - x);
        var h = Math.Clamp(Height, 0, 1 - y);
        return new EditRegion(x, y, w, h);
    }
}

/// <summary>
/// One proposed change to one take. Proposals are the currency of trust in Clapper:
/// agents and the rough-cut engine write proposals, the user turns them into accepted edits.
/// </summary>
public sealed record EditProposal
{
    public string Id { get; init; } = string.Empty;

    public string TakeId { get; set; } = string.Empty;

    public EditKind Kind { get; set; }

    /// <summary>Start of the affected range in seconds from the start of the take. Chapters use it as the chapter time.</summary>
    public double Start { get; set; }

    /// <summary>
    /// End of the affected range in seconds from the start of the take. A chapter goes on until the next one; here it
    /// can say until when its slide was shown, or the same as <see cref="Start"/>.
    /// </summary>
    public double End { get; set; }

    /// <summary>Human readable explanation shown in the review screen, e.g. "filler word: um".</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Who proposed it: "rough-cut", an agent name like "claude-code", or "user".</summary>
    public string ProposedBy { get; set; } = "user";

    public EditStatus Status { get; set; } = EditStatus.Proposed;

    /// <summary>Playback speed for <see cref="EditKind.SpeedUp"/>, e.g. 4 means 4x faster.</summary>
    public double? Speed { get; set; }

    /// <summary>
    /// Frame region for <see cref="EditKind.Zoom"/> and <see cref="EditKind.Blur"/>, and the box around the
    /// round camera for <see cref="EditKind.Camera"/>; there, none means the corner the export picks.
    /// </summary>
    public EditRegion? Region { get; set; }

    /// <summary>What a <see cref="EditKind.Camera"/> edit does; none counts as <see cref="CameraLook.Bubble"/>.</summary>
    public CameraLook? Camera { get; set; }

    /// <summary>Text for chapters and titles.</summary>
    public string? Text { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public static EditProposal FromJson(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<EditProposal>(json, ClapperJson.Options)
            ?? throw new InvalidDataException("Edit proposal could not be parsed.");

    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, ClapperJson.Options);
}
