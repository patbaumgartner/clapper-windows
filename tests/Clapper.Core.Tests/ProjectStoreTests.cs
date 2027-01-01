using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Stats;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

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

    private static EditProposal Proposal(string id, string takeId, double start, double end) =>
        new() { Id = id, TakeId = takeId, Kind = EditKind.Cut, Start = start, End = end };

    [Fact]
    public void A_new_rough_cut_replaces_only_its_own_waiting_proposals()
    {
        var project = _store.CreateProject("Replace");
        var take = _store.CreateTake(project.Id, "Take");
        _store.ReplaceProposals(project.Id, take.Id, [Proposal("", take.Id, 0, 1), Proposal("", take.Id, 2, 3), Proposal("", take.Id, 4, 5)]);
        _store.SaveProposal(project.Id, Proposal("agent-1", take.Id, 8, 9));
        _store.SetProposalStatus(project.Id, "rc-001", EditStatus.Accepted);
        _store.SetProposalStatus(project.Id, "rc-002", EditStatus.Rejected);

        var saved = _store.ReplaceProposals(project.Id, take.Id,
            [Proposal("", take.Id, 0, 1), Proposal("", take.Id, 2, 3), Proposal("", take.Id, 6, 7)]);

        // The two decided edits are not proposed again, and their verdicts survive.
        Assert.Equal((6.0, 7.0), (Assert.Single(saved).Start, saved[0].End));
        Assert.Equal(EditStatus.Accepted, _store.LoadProposal(project.Id, "rc-001")!.Status);
        Assert.Equal(EditStatus.Rejected, _store.LoadProposal(project.Id, "rc-002")!.Status);
        Assert.NotNull(_store.LoadProposal(project.Id, "agent-1"));
        Assert.Equal("rc-001", Assert.Single(_store.LoadPlan(project.Id)).Id);
        Assert.Equal(4, _store.ListProposals(project.Id).Count);
    }

    [Fact]
    public void Rough_cuts_of_two_takes_do_not_overwrite_each_other()
    {
        var project = _store.CreateProject("Two takes");
        var first = _store.CreateTake(project.Id, "First");
        var second = _store.CreateTake(project.Id, "Second");
        _store.ReplaceProposals(project.Id, first.Id, [Proposal("", first.Id, 0, 1)]);
        _store.SetProposalStatus(project.Id, "rc-001", EditStatus.Accepted);

        _store.ReplaceProposals(project.Id, second.Id, [Proposal("", second.Id, 0, 1)]);

        Assert.Equal([first.Id, second.Id], _store.ListProposals(project.Id).Select(p => p.TakeId));
        Assert.Equal(first.Id, Assert.Single(_store.LoadPlan(project.Id)).TakeId);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../../etc")]
    [InlineData(@"..\..\Windows")]
    [InlineData("C:evil")]
    [InlineData("")]
    public void Ids_that_point_outside_the_store_are_refused(string id)
    {
        var project = _store.CreateProject("Safe");

        Assert.Throws<ArgumentException>(() => _store.LoadProject(id));
        Assert.Throws<ArgumentException>(() => _store.DeleteProject(id));
        Assert.Throws<ArgumentException>(() => _store.DeleteTake(project.Id, id));
        Assert.Throws<ArgumentException>(() => _store.LoadProposal(project.Id, id));
    }

    [Fact]
    public void One_damaged_file_does_not_hide_the_others()
    {
        var project = _store.CreateProject("Damaged");
        var broken = _store.CreateTake(project.Id, "Broken");
        var fine = _store.CreateTake(project.Id, "Fine");
        File.WriteAllText(_store.TakeMetaPath(project.Id, broken.Id), "{ half a fi");
        _store.OpenEventLog(project.Id, fine.Id).Append(new EventRecord { T = 1, Kind = EventKind.Note, Text = "kept" });
        File.AppendAllText(_store.EventsPath(project.Id, fine.Id), "{\"t\":2,\"kind\":\"no");

        Assert.Equal(fine.Id, Assert.Single(_store.ListTakes(project.Id)).Id);
        Assert.Equal("kept", Assert.Single(_store.LoadEvents(project.Id, fine.Id)).Text);
    }

    [Fact]
    public void Deleting_a_take_takes_its_accepted_edits_out_of_the_plan()
    {
        var project = _store.CreateProject("Delete");
        var take = _store.CreateTake(project.Id, "Take");
        _store.SaveProposal(project.Id, Proposal("edit-1", take.Id, 0, 1));
        _store.SetProposalStatus(project.Id, "edit-1", EditStatus.Accepted);

        _store.DeleteTake(project.Id, take.Id);

        Assert.Empty(_store.LoadPlan(project.Id));
        Assert.False(Directory.Exists(_store.TakeDirectory(project.Id, take.Id)));
    }

    [Fact]
    public void Aligning_the_start_moves_wall_clock_events_and_leaves_manual_ones()
    {
        var project = _store.CreateProject("Align");
        var take = _store.CreateTake(project.Id, "Take");
        var log = _store.OpenEventLog(project.Id, take.Id);
        log.Append(new EventRecord { T = 5, At = take.StartedAt.AddSeconds(5), Kind = EventKind.Command, Command = "make" });
        log.Append(new EventRecord { T = 9, Kind = EventKind.Note, Text = "by hand" });

        _store.AlignStart(project.Id, take, take.StartedAt.AddSeconds(1.5));

        Assert.Equal([3.5, 9], _store.LoadEvents(project.Id, take.Id).Select(e => e.T));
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