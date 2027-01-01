using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class EventIngestTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clapper-ingest-").FullName;
    private readonly ProjectStore _store;
    private readonly string _projectId;
    private readonly TakeMeta _take;
    private readonly string _staging;

    public EventIngestTests()
    {
        _store = new ProjectStore(_root);
        _projectId = _store.CreateProject("Ingest").Id;
        _take = _store.CreateTake(_projectId, "Take");
        _take.DurationSeconds = 60;
        _staging = Path.Combine(_root, "clapper-events.jsonl");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Line(double secondsIntoTake, string rest) =>
        $"{{\"at\":\"{_take.StartedAt.AddSeconds(secondsIntoTake):yyyy-MM-ddTHH:mm:ss.fffZ}\",{rest}}}";

    private IngestResult Ingest(params string[] lines)
    {
        File.WriteAllLines(_staging, lines);
        return EventIngest.Run(_store, _projectId, _take, _staging);
    }

    [Fact]
    public void Commands_focus_and_markers_all_arrive_once()
    {
        string[] lines =
        [
            Line(3, "\"kind\":\"command\",\"command\":\"make API_TOKEN=hunter2\",\"durationMs\":2000,\"exitCode\":1"),
            Line(8, "\"kind\":\"focus\",\"app\":\"Code\",\"file\":\"src/A.cs\",\"line\":44"),
            Line(9, "\"kind\":\"marker\",\"label\":\"chapter\",\"text\":\"The build\""),
        ];

        Assert.Equal(3, Ingest(lines).Added);
        Assert.Equal(0, Ingest(lines).Added);

        var events = _store.LoadEvents(_projectId, _take.Id);
        Assert.Equal([EventKind.Command, EventKind.Focus, EventKind.Marker], events.Select(e => e.Kind));
        Assert.Equal(3, events[0].T, 0.01);
        Assert.Equal(1, events[0].ExitCode);
        Assert.Equal(44, events[1].Line);
        Assert.DoesNotContain("hunter2", File.ReadAllText(_store.EventsPath(_projectId, _take.Id)));
    }

    [Fact]
    public void What_happened_outside_the_take_stays_outside()
    {
        var result = Ingest(
            Line(-3600, "\"kind\":\"command\",\"command\":\"yesterday\""),
            Line(-5, "\"kind\":\"command\",\"command\":\"still running\",\"durationMs\":15000"),
            Line(61, "\"kind\":\"command\",\"command\":\"later\""),
            "not json");

        Assert.Equal(new IngestResult(1, 2, 1), result);
        var running = Assert.Single(_store.LoadEvents(_projectId, _take.Id));
        Assert.Equal(0, running.T);
        Assert.InRange(running.DurationMs!.Value, 9_998, 10_002);
    }

    [Fact]
    public void Events_older_than_two_weeks_are_forgotten()
    {
        Ingest(Line(-30 * 86400, "\"kind\":\"command\",\"command\":\"ancient\""), Line(1, "\"kind\":\"command\",\"command\":\"fresh\""));

        Assert.DoesNotContain("ancient", File.ReadAllText(_staging));
        Assert.Contains("fresh", File.ReadAllText(_staging));
    }
}
