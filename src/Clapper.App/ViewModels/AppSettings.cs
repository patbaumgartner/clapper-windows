using System.IO;
using System.Text.Json;
using PatBaumgartner.Clapper.Core.Transcription;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>Choices worth remembering between two starts. A plain file, like everything else.</summary>
public sealed record AppSettings
{
    public string? Microphone { get; init; }

    public string? Camera { get; init; }

    public int Display { get; init; } = 1;

    public bool UseMicrophone { get; init; } = true;

    public bool UseSystemSound { get; init; }

    /// <summary>The language that is spoken, or "auto".</summary>
    public string SpokenLanguage { get; init; } = SpokenLanguages.Detect;

    public bool FollowClicks { get; init; }

    public bool LogActivity { get; init; } = true;

    /// <summary>"Not now" on the card that offers speech to text.</summary>
    public bool SkipSpeechSetup { get; init; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Clapper", "settings.json");

    public static AppSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new(); // Defaults are better than an app that does not start.
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not remembering a choice is no reason to interrupt a recording.
        }
    }
}
