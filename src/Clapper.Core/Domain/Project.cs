namespace PatBaumgartner.Clapper.Core.Domain;

/// <summary>Status of a single take in the project lifecycle.</summary>
public enum TakeStatus
{
    /// <summary>File exists, nothing processed yet.</summary>
    Recorded,

    /// <summary>A transcript has been produced.</summary>
    Transcribed,

    /// <summary>At least one edit was accepted for this take.</summary>
    Edited,

    /// <summary>An export has been produced from this take.</summary>
    Exported,
}

/// <summary>A recording session: one screen+camera+mic capture with its own transcript and event log.</summary>
public sealed class TakeMeta
{
    public string Id { get; init; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Duration of the recording in seconds, from the first frame to the last.</summary>
    public double DurationSeconds { get; set; }

    /// <summary>Path of the recorded video, relative to the take directory. Null until a take is finalized.</summary>
    public string? VideoFile { get; set; }

    /// <summary>Path of a separate camera video, relative to the take directory, if recorded as its own file.</summary>
    public string? CameraFile { get; set; }

    /// <summary>Source video width in pixels, if known (filled in after recording or probing).</summary>
    public int SourceWidth { get; set; }

    /// <summary>Source video height in pixels, if known.</summary>
    public int SourceHeight { get; set; }

    /// <summary>True when the take has an audio stream.</summary>
    public bool HasAudio { get; set; } = true;

    public TakeStatus Status { get; set; } = TakeStatus.Recorded;

    /// <summary>Takes over what ffprobe found out about the take's video.</summary>
    public void ApplyVideo(string fileName, Export.VideoInfo video)
    {
        VideoFile = fileName;
        DurationSeconds = video.DurationSeconds ?? 0;
        SourceWidth = video.Width;
        SourceHeight = video.Height;
        HasAudio = video.HasAudio;
    }

    public static TakeMeta FromJson(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<TakeMeta>(json, ClapperJson.Options)
            ?? throw new InvalidDataException("Take meta could not be parsed.");

    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, ClapperJson.Options);
}

/// <summary>Top-level unit of work: a video with one or more takes, chapters and an edit plan.</summary>
public sealed class Project
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Optional brand kit applied at export time (colors, logo, lower thirds).</summary>
    public string? BrandKitId { get; set; }

    /// <summary>Names and terms that come up, so that speech to text hears them right.</summary>
    public List<string>? Words { get; set; }

    public static Project FromJson(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<Project>(json, ClapperJson.Options)
            ?? throw new InvalidDataException("Project could not be parsed.");

    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, ClapperJson.Options);
}

/// <summary>Lightweight project information for listings that do not need the full project.</summary>
public sealed record ProjectSummary(string Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int TakeCount);
