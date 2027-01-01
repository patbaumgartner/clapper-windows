using System.Text.Json.Serialization;

namespace PatBaumgartner.Clapper.Core.Domain;

/// <summary>Writes event kinds in lower case, like the hooks do and the docs show. Reading ignores case.</summary>
public sealed class EventKindConverter() : JsonStringEnumConverter<EventKind>(System.Text.Json.JsonNamingPolicy.CamelCase);

/// <summary>What happened on the machine while the take was recorded.</summary>
[JsonConverter(typeof(EventKindConverter))]
public enum EventKind
{
    /// <summary>A terminal command started (and optionally finished) with an exit code.</summary>
    Command,

    /// <summary>The focused application or window changed, optionally with a file and line.</summary>
    Focus,

    /// <summary>The user typed; only the character count is kept, never the content.</summary>
    Typing,

    /// <summary>The user clicked; only the count is kept.</summary>
    Click,

    /// <summary>A marker the user or an agent set (for example "retake" or a chapter title).</summary>
    Marker,

    /// <summary>A free-form note.</summary>
    Note,
}

/// <summary>
/// One entry of the event log: something that happened at time <see cref="T"/> seconds into the take.
/// The log is the differentiator of Clapper: it knows a test failed or which line was typed,
/// so edits can be reasoned about instead of guessed from the transcript alone.
/// </summary>
public sealed record EventRecord
{
    /// <summary>Seconds since the take started.</summary>
    public double T { get; init; }

    /// <summary>
    /// Absolute wall-clock time of the event, when known. External loggers (for example the PowerShell
    /// shell hook) record absolute time; Clapper converts it to <see cref="T"/> against the take's start
    /// when ingesting. Agents can use it to correlate events with other tools.
    /// </summary>
    public DateTimeOffset? At { get; init; }

    public EventKind Kind { get; init; }

    // --- Command ---

    /// <summary>The command line that ran, already passed through the secret masker.</summary>
    public string? Command { get; init; }

    /// <summary>Process exit code, null while the command is still running.</summary>
    public int? ExitCode { get; init; }

    /// <summary>How long the command ran, in milliseconds.</summary>
    public long? DurationMs { get; init; }

    // --- Focus ---

    /// <summary>Process name of the focused app, e.g. "idea64" or "Code".</summary>
    public string? App { get; init; }

    /// <summary>Title of the focused window.</summary>
    public string? WindowTitle { get; init; }

    /// <summary>File in focus, e.g. "OrderService.java", when the app reports it.</summary>
    public string? File { get; init; }

    /// <summary>Line in focus, when the app reports it.</summary>
    public int? Line { get; init; }

    // --- Typing / Click ---

    /// <summary>Number of characters typed in this bucket. Never the characters themselves.</summary>
    public int? CharCount { get; init; }

    /// <summary>Number of clicks in this bucket.</summary>
    public int? Count { get; init; }

    /// <summary>
    /// Where the click landed, as a fraction of the recorded frame. Only present when the user
    /// switched on click tracking for the recording; it is what auto-zoom proposals are made from.
    /// </summary>
    public double? X { get; init; }

    /// <summary>Vertical counterpart of <see cref="X"/>.</summary>
    public double? Y { get; init; }

    // --- Marker / Note ---

    /// <summary>Marker label, e.g. "retake" or a chapter title.</summary>
    public string? Label { get; init; }

    /// <summary>Free text of a note.</summary>
    public string? Text { get; init; }

    public string ToJsonLine() => System.Text.Json.JsonSerializer.Serialize(this, ClapperJson.LineOptions);

    public static EventRecord? FromJsonLine(string line) =>
        System.Text.Json.JsonSerializer.Deserialize<EventRecord>(line, ClapperJson.LineOptions);
}
