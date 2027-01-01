using PatBaumgartner.Clapper.Core.Setup;

namespace PatBaumgartner.Clapper.Cli;

/// <summary>`clapper setup`: downloads what is missing. The Windows installer runs this too and reads its output.</summary>
public static class Setup
{
    /// <summary>Returns 0 when everything asked for is there afterwards.</summary>
    public static int Run(Options options, TextWriter stdout)
    {
        var parts = new List<SetupPart>();
        foreach (var name in options.Positional.Count > 0 ? options.Positional : ["ffmpeg", "whisper"])
        {
            parts.AddRange(name.ToLowerInvariant() switch
            {
                "ffmpeg" => [SetupPart.Ffmpeg],
                "whisper" => [SetupPart.Whisper, SetupPart.Model],
                _ => throw new InvalidOperationException($"'{name}' is not something setup knows. Usage: clapper setup [ffmpeg] [whisper]"),
            });
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        // The installer cannot press Ctrl+C or read our output while its window stays usable. It names a folder: we write
        // what happens to "progress" and stop when "stop" appears. The open file tells it that we are still running.
        var folder = options.Value("installer");
        using var file = folder is null ? null : new StreamWriter(
            new FileStream(Path.Combine(folder, "progress"), FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        using var stop = folder is null ? null : new Timer(
            _ =>
            {
                if (File.Exists(Path.Combine(folder, "stop")))
                {
                    cancellation.Cancel();
                }
            },
            null, 0, 200);
        var output = file ?? stdout;

        var complete = true;
        try
        {
            foreach (var part in parts.Distinct())
            {
                if (ToolInstaller.IsInstalled(part))
                {
                    output.WriteLine($"✓ {Title(part)} is already there");
                    continue;
                }

                try
                {
                    new ToolInstaller().Install(part, new Printer(output), cancellation.Token);
                    output.WriteLine($"✓ {Title(part)} installed");
                }
                catch (InvalidOperationException ex)
                {
                    complete = false;
                    output.WriteLine($"✗ {Title(part)}: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            output.WriteLine("Canceled. Run clapper setup to continue.");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }

        file?.Write(complete ? "done" : "failed");
        return complete ? 0 : 1;
    }

    private static string Title(SetupPart part) => part switch
    {
        SetupPart.Ffmpeg => "ffmpeg",
        SetupPart.Whisper => "whisper.cpp",
        _ => "speech model",
    };

    /// <summary>One line per percent, in order. <see cref="Progress{T}"/> would report from other threads.</summary>
    private sealed class Printer(TextWriter stdout) : IProgress<SetupProgress>
    {
        private int _last = -1;

        public void Report(SetupProgress value)
        {
            var percent = (int)(value.Share * 100);
            if (percent == _last)
            {
                return;
            }

            _last = percent;
            var line = $"Downloading {value.Title}, {value.Bytes / 1_000_000} MB: {percent}%";
            if (Console.IsOutputRedirected || stdout is StreamWriter)
            {
                stdout.WriteLine(line);
            }
            else
            {
                stdout.Write(percent >= 100 ? $"\r{line}\n" : $"\r{line}");
            }
        }
    }
}
