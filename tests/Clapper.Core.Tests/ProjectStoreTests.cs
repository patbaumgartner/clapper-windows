using Clapper.Core.Domain;
using Clapper.Core.Stats;
using Clapper.Core.Storage;
using Xunit;

namespace Clapper.Core.Tests;

public class ProjectStoreTests : IDisposable
{
    private readonly string _root;
    private readonly ProjectStore _store;

    public ProjectStoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "clapper-tests-" + Guid.NewGuid().ToString("N"));
        _store = new ProjectStore(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Creates_and_loads_a_project()
    {
        var project = _store.CreateProject("My First Video");

        Assert.StartsWith("prj-", project.Id);
        Assert.Contains("my-first-video", project.Id);
        Assert.Equal("My First Video", project.Name);

        var loaded = _store.LoadProject(project.Id);
        Assert.NotNull(loaded);
        Assert.Equal(project.Id, loaded.Id);
        Assert.Equal("My First Video", loaded.Name);
        Assert.True(File.Exists(_store.ProjectFilePath(project.Id)));
    }

    [Fact]
    public void Lists_projects_with_take_counts()
    {
        var project = _store.CreateProject("Listed");
        _store.CreateTake(project.Id, "Take 1");
        _store.CreateTake(project.Id, "Take 2");
        _store.CreateProject("Other");

        var summaries = _store.ListProjects();

        Assert.Equal(2, summaries.Count);
        var listed = Assert.Single(summaries, s => s.Id == project.Id);
        Assert.Equal(2, listed.TakeCount);
    }

    [Fact]
    public void Delete_project_removes_everything()
    {
        var project = _store.CreateProject("Doomed");
        _store.CreateTake(project.Id, "Take");

        _store.DeleteProject(project.Id);

        Assert.Null(_store.LoadProject(project.Id));
        Assert.Empty(_store.ListProjects());
    }

    [Fact]
    public void Takes_round_trip()
    {
        var project = _store.CreateProject("Takes");
        var take = _store.CreateTake(project.Id, "Intro");
        take.DurationSeconds = 42.5;
        take.VideoFile = "video.mp4";
        take.SourceWidth = 1920;
        take.SourceHeight = 1080;
        _store.SaveTake(project.Id, take);

        var loaded = _store.LoadTake(project.Id, take.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Intro", loaded.Title);
        Assert.Equal(42.5, loaded.DurationSeconds);
        Assert.Equal("video.mp4", loaded.VideoFile);
        Assert.Equal(1920, loaded.SourceWidth);

        var takes = _store.ListTakes(project.Id);
        Assert.Single(takes);
    }

    [Fact]
    public void Transcript_round_trips()
    {
        var project = _store.CreateProject("Transcript");
        var take = _store.CreateTake(project.Id, "Take");

        var transcript = new Transcript { Language = "de-CH" };
        transcript.Words.Add(new TranscriptWord { Start = 0, End = 0.5, Text = "Hallo" });
        transcript.Segments.Add(new TranscriptSegment { Start = 0, End = 0.5, Text = "Hallo" });
        _store.SaveTranscript(project.Id, take.Id, transcript);

        var loaded = _store.LoadTranscript(project.Id, take.Id);
        Assert.NotNull(loaded);
        Assert.Equal("de-CH", loaded.Language);
        Assert.Single(loaded.Words);
        Assert.Equal("Hallo", loaded.Words[0].Text);
    }

    [Fact]
    public void Events_append_and_read_back_in_order()
    {
        var project = _store.CreateProject("Events");
        var take = _store.CreateTake(project.Id, "Take");

        var writer = _store.OpenEventLog(project.Id, take.Id);
        writer.Append(new EventRecord { T = 1, Kind = EventKind.Command, Command = "./mvnw test", DurationMs = 1000, ExitCode = 0 });
        writer.Append(new EventRecord { T = 2, Kind = EventKind.Focus, App = "code", WindowTitle = "Program.cs" });
        writer.Append(new EventRecord { T = 3, Kind = EventKind.Typing, CharCount = 42 });

        var events = _store.LoadEvents(project.Id, take.Id);

        Assert.Equal(3, events.Count);
        Assert.Equal(EventKind.Command, events[0].Kind);
        Assert.Equal("./mvnw test", events[0].Command);
        Assert.Equal("code", events[1].App);
        Assert.Equal(42, events[2].CharCount);
    }

    [Fact]
    public void Secrets_never_reach_the_event_log_on_disk()
    {
        var project = _store.CreateProject("Secrets");
        var take = _store.CreateTake(project.Id, "Take");

        var writer = _store.OpenEventLog(project.Id, take.Id);
        writer.Append(new EventRecord { T = 1, Kind = EventKind.Command, Command = "export KEY=sk-abcdefghijklmnop1234567890" });

        var raw = File.ReadAllText(_store.EventsPath(project.Id, take.Id));
        Assert.DoesNotContain("sk-abcdefghijklmnop", raw);
        Assert.Contains("[redacted]", raw);

        var events = _store.LoadEvents(project.Id, take.Id);
        Assert.Contains("[redacted]", events[0].Command!);
    }

    [Fact]
    public void Proposal_lifecycle_keeps_plan_in_sync()
    {
        var project = _store.CreateProject("Plan");
        var take = _store.CreateTake(project.Id, "Take");

        var proposal = new EditProposal
        {
            Id = "edit-1",
            TakeId = take.Id,
            Kind = EditKind.Cut,
            Start = 1,
            End = 2,
            Reason = "filler",
        };
        _store.SaveProposal(project.Id, proposal);

        Assert.Single(_store.ListProposals(project.Id, EditStatus.Proposed));
        Assert.Empty(_store.LoadPlan(project.Id));

        _store.SetProposalStatus(project.Id, "edit-1", EditStatus.Accepted);
        Assert.Single(_store.ListProposals(project.Id, EditStatus.Accepted));
        var plan = _store.LoadPlan(project.Id);
        Assert.Single(plan);
        Assert.Equal(EditStatus.Accepted, plan[0].Status);

        _store.SetProposalStatus(project.Id, "edit-1", EditStatus.Rejected);
        Assert.Empty(_store.LoadPlan(project.Id));

        _store.SetProposalStatus(project.Id, "edit-1", EditStatus.Proposed); // undo
        Assert.Empty(_store.LoadPlan(project.Id));
        Assert.Single(_store.ListProposals(project.Id, EditStatus.Proposed));
    }

    [Fact]
    public void Plan_is_ordered_by_take_then_time()
    {
        var project = _store.CreateProject("Order");
        var takeA = _store.CreateTake(project.Id, "A");
        var takeB = _store.CreateTake(project.Id, "B");

        foreach (var (takeId, start) in new[] { (takeB.Id, 5.0), (takeA.Id, 9.0), (takeA.Id, 1.0) })
        {
            _store.SaveProposal(project.Id, new EditProposal
            {
                Id = $"edit-{takeId}-{start:0}",
                TakeId = takeId,
                Kind = EditKind.Cut,
                Start = start,
                End = start + 1,
            });
            _store.SetProposalStatus(project.Id, $"edit-{takeId}-{start:0}", EditStatus.Accepted);
        }

        var plan = _store.LoadPlan(project.Id);
        Assert.Equal(3, plan.Count);
        Assert.Equal(takeA.Id, plan[0].TakeId); // take A sorts before take B
        Assert.Equal(1.0, plan[0].Start);
        Assert.Equal(9.0, plan[1].Start);
        Assert.Equal(takeB.Id, plan[2].TakeId);
    }

    [Fact]
    public void ReplaceProposals_clears_old_proposals_for_the_take()
    {
        var project = _store.CreateProject("Replace");
        var take = _store.CreateTake(project.Id, "Take");

        _store.SaveProposal(project.Id, new EditProposal { Id = "old-1", TakeId = take.Id, Kind = EditKind.Cut, Start = 0, End = 1 });
        _store.SaveProposal(project.Id, new EditProposal { Id = "old-2", TakeId = take.Id, Kind = EditKind.Cut, Start = 2, End = 3 });

        var replacement = new EditProposal { Id = "new-1", TakeId = take.Id, Kind = EditKind.SpeedUp, Start = 0, End = 5, Speed = 4 };
        _store.ReplaceProposals(project.Id, take.Id, [replacement]);

        var proposals = _store.ListProposals(project.Id);
        Assert.Single(proposals);
        Assert.Equal("new-1", proposals[0].Id);
    }

    [Fact]
    public void Unknown_proposal_status_change_fails_loudly()
    {
        var project = _store.CreateProject("Missing");
        Assert.Throws<InvalidOperationException>(() => _store.SetProposalStatus(project.Id, "nope", EditStatus.Accepted));
    }

    [Fact]
    public void Brand_kits_round_trip()
    {
        var project = _store.CreateProject("Brand");
        var kit = new BrandKit { Id = "kit-1", Name = "Personal", PrimaryColor = "#FF0000" };
        _store.SaveBrandKit(project.Id, kit);

        var loaded = _store.LoadBrandKit(project.Id, "kit-1");
        Assert.NotNull(loaded);
        Assert.Equal("#FF0000", loaded.PrimaryColor);
        Assert.Single(_store.ListBrandKits(project.Id));
    }

    [Fact]
    public void Slug_makes_file_safe_names()
    {
        Assert.Equal("hello-world", ProjectStore.Slug("Hello, World!"));
        Assert.Equal("project", ProjectStore.Slug("   "));
        Assert.True(ProjectStore.Slug(new string('x', 100)).Length <= 32);
    }

    [Fact]
    public void Stats_summarize_recorded_and_saved_time()
    {
        var takes = new[]
        {
            new TakeMeta { Id = "t1", DurationSeconds = 100 },
            new TakeMeta { Id = "t2", DurationSeconds = 200 },
        };

        var proposals = new[]
        {
            new EditProposal { Id = "e1", Kind = EditKind.Cut, Start = 0, End = 10, Status = EditStatus.Accepted },
            new EditProposal { Id = "e2", Kind = EditKind.SpeedUp, Start = 20, End = 40, Speed = 4, Status = EditStatus.Accepted },
            new EditProposal { Id = "e3", Kind = EditKind.Cut, Start = 0, End = 5, Status = EditStatus.Proposed },
            new EditProposal { Id = "e4", Kind = EditKind.Cut, Start = 0, End = 5, Status = EditStatus.Rejected },
        };

        var stats = ProjectStats.Compute(takes, proposals);

        Assert.Equal(2, stats.TakeCount);
        Assert.Equal(300, stats.RecordedSeconds);
        Assert.Equal(1, stats.ProposedCount);
        Assert.Equal(2, stats.AcceptedCount);
        Assert.Equal(1, stats.RejectedCount);
        Assert.Equal(10, stats.CutSeconds);
        Assert.Equal(15, stats.SpeedUpSavingsSeconds); // 20s source at 4x saves 15s
        Assert.Equal(25, stats.EstimatedSavedSeconds);
    }
}