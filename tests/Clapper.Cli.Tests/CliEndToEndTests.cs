using System.Diagnostics;
using System.Runtime.InteropServices;
using Xunit;

namespace Clapper.Cli.Tests;

/// <summary>
/// End-to-end tests that run the real CLI, including the demo pipeline with real ffmpeg.
/// Skipped automatically when ffmpeg is not installed.
/// </summary>
public class CliEndToEndTests : IDisposable
{
    private readonly string _root;

    public CliEndToEndTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "clapper-cli-tests-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static bool FfmpegAvailable
    {
        get
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ffmpeg.exe" : "ffmpeg",
                    Arguments = "-version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                },
            };

            try
            {
                process.Start();
                process.WaitForExit(5000);
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    private (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = CliApp.Run([.. args, "--root", _root], stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void New_then_list_then_info_tells_the_story()
    {
        var created = RunCli("new", "My First Video");
        Assert.Equal(0, created.ExitCode);
        Assert.Contains("Created project", created.StdOut);

        var projectId = ProjectIdFrom(created.StdOut);

        var listed = RunCli("list");
        Assert.Equal(0, listed.ExitCode);
        Assert.Contains("My First Video", listed.StdOut);

        var info = RunCli("info", projectId);
        Assert.Equal(0, info.ExitCode);
        Assert.Contains("My First Video", info.StdOut);
        Assert.Contains("Takes:   0", info.StdOut);
    }

    /// <summary>Extracts the project id from "Created project &lt;id&gt;" output.</summary>
    private static string ProjectIdFrom(string stdout) =>
        stdout.Split('\n')[0].Split(' ', 3)[2].Trim();

    [Fact]
    public void Log_masks_secrets_before_they_reach_disk()
    {
        var created = RunCli("new", "Secret Check");
        var projectId = ProjectIdFrom(created.StdOut);

        // A take is needed to log events; create one through the store-level API via a second command path.
        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = store.CreateTake(project.Id, "Take 1");

        var logged = RunCli("log", projectId, "--take", take.Id, "--kind", "command",
            "--command", "deploy --token=" + "ghp_" + "abcdefghij1234567890abcdefghij", "--exit", "0");
        Assert.Equal(0, logged.ExitCode);

        var events = store.LoadEvents(project.Id, take.Id);
        var record = Assert.Single(events);
        Assert.DoesNotContain("abcdefghij1234567890", record.Command!);
        Assert.Contains("[redacted]", record.Command!);
    }

    [Fact]
    public void Demo_runs_the_whole_pipeline_and_produces_a_real_mp4()
    {
        if (!FfmpegAvailable)
        {
            // Nothing to do without ffmpeg; the unit tests still cover the logic.
            return;
        }

        var result = RunCli("demo");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Rough cut proposed 4 edits", result.StdOut);
        Assert.Contains("restart", result.StdOut);
        Assert.Contains("filler word", result.StdOut);
        Assert.Contains("sped up", result.StdOut);
        Assert.Contains("dead air", result.StdOut);

        // The 40s synthetic take must have become ~14.3s after the accepted edits.
        Assert.Contains("became 14.3s", result.StdOut);

        var exportPath = Directory
            .EnumerateFiles(Path.Combine(_root, "projects"), "demo-rough-cut.mp4", SearchOption.AllDirectories)
            .Single();
        Assert.True(new FileInfo(exportPath).Length > 10_000, "exported file should have real content");

        // The secret in the demo event log must be masked on disk.
        var eventsPath = Directory
            .EnumerateFiles(Path.Combine(_root, "projects"), "events.jsonl", SearchOption.AllDirectories)
            .Single();
        var raw = File.ReadAllText(eventsPath);
        Assert.DoesNotContain("sk-demo-", raw);
        Assert.Contains("[redacted]", raw);
    }

    [Fact]
    public void Unknown_command_explains_itself()
    {
        var result = RunCli("frobnicate");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Unknown command 'frobnicate'", result.StdErr);
        Assert.Contains("Usage: clapper", result.StdErr);
    }

    [Fact]
    public void Options_parses_values_flags_and_equals()
    {
        var options = Options.Parse(["positional", "--key", "value", "--flag", "--other=42"]);

        Assert.Equal(["positional"], options.Positional);
        Assert.Equal("value", options.Value("key"));
        Assert.True(options.Has("flag"));
        Assert.Null(options.Value("flag"));
        Assert.Equal("42", options.Value("other"));
    }
}