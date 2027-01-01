using System.Diagnostics;
using System.IO;
using PatBaumgartner.Clapper.App.ViewModels;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Recording;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Setup;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.App.Tests;

/// <summary>Drives the app without a window: real store, real ffmpeg, a synthetic picture instead of the screen.</summary>
public sealed class MainViewModelTests : IDisposable
{
    private static readonly RecordingSpec TestPattern = new() { TestPattern = true, RecordMic = true, Width = 640, Height = 360 };

    private readonly string _root = Directory.CreateTempSubdirectory("clapper-app-").FullName;
    private readonly FakeShell _shell = new();
    private readonly ProjectStore _store;
    private readonly MainViewModel _main;

    public MainViewModelTests()
    {
        Environment.SetEnvironmentVariable("CLAPPER_STAGING_DIR", _root);
        _store = new ProjectStore(Path.Combine(_root, "store"));
        _main = new MainViewModel(_shell, _store, Path.Combine(_root, "settings.json"));
    }

    public void Dispose()
    {
        _main.Dispose();
        Environment.SetEnvironmentVariable("CLAPPER_STAGING_DIR", null);
        Directory.Delete(_root, recursive: true);
    }

    private void CreateProject(string name)
    {
        _main.NewProjectName = name;
        _main.CreateProjectCommand.Execute(null);
    }

    private async Task RecordAsync(double seconds)
    {
        await _main.Recording.StartAsync(TestPattern);
        Assert.True(_main.Recording.IsRecording, _main.Notice);
        await Task.Delay(TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public async Task A_recording_goes_to_the_project_it_was_started_in()
    {
        CreateProject("Other");
        CreateProject("Mine");
        var mine = _main.SelectedProject!;
        await RecordAsync(3);

        _main.SelectedProject = _main.Projects.Single(p => p.Name == "Other"); // clicked away in the middle
        await _main.Recording.StopAsync();

        Assert.Equal(mine.Id, _main.SelectedProject!.Id);
        var take = Assert.Single(_store.ListTakes(mine.Id));
        Assert.Equal("video.mp4", take.VideoFile);
        Assert.True(take.DurationSeconds > 2);
        Assert.Equal(take.Id, _main.SelectedTake!.Id);
    }

    [Fact]
    public async Task Marks_made_while_recording_become_suggestions_at_the_right_moment()
    {
        CreateProject("Marks");
        await RecordAsync(1.5);
        _main.Recording.ChapterCommand.Execute(null);
        var outer = Stopwatch.StartNew(); // a busy build server can take much longer than the delay asks for
        _main.Recording.RetakeCommand.Execute(null);
        var inner = Stopwatch.StartNew();
        Assert.True(_main.Recording.IsRetake);
        await Task.Delay(1500);
        inner.Stop();
        _main.Recording.RetakeCommand.Execute(null);
        outer.Stop();
        await Task.Delay(500);
        await _main.Recording.StopAsync();

        await _main.Review.FindEditsAsync();

        var cut = Assert.Single(_main.Review.Items, i => i.Kind == EditKind.Cut);
        Assert.InRange(cut.Proposal.End - cut.Proposal.Start, inner.Elapsed.TotalSeconds - 0.4, outer.Elapsed.TotalSeconds + 0.4);
        Assert.Equal("Chapter 1", Assert.Single(_main.Review.Items, i => i.Kind == EditKind.Chapter).Text);
        Assert.Equal(2, _main.Review.WaitingCount);
    }

    [Fact]
    public async Task A_recording_that_ends_on_its_own_is_saved_and_explained()
    {
        CreateProject("Ends");
        await _main.Recording.StartAsync(TestPattern with { MaxDurationSeconds = 2 });

        for (var i = 0; i < 40 && (_main.Recording.IsRecording || _main.IsBusy || _main.Notice is null); i++)
        {
            await Task.Delay(250);
            _main.Recording.Tick();
        }

        Assert.Contains("stopped on its own", _main.Notice);
        Assert.True(_main.HasVideo);
    }

    [Fact]
    public async Task Verdicts_change_the_length_of_the_video_and_can_be_undone()
    {
        CreateProject("Verdicts");
        await RecordAsync(3);
        await _main.Recording.StopAsync();
        var full = _main.Review.OutputDuration;

        _main.Review.Add(EditKind.Cut, 1, 2, null, null);
        Assert.Equal(full - 1, _main.Review.OutputDuration, 0.01);

        _main.Review.UndoCommand.Execute(_main.Review.Items[0]);
        Assert.Equal(full, _main.Review.OutputDuration, 0.01);

        _main.Review.AcceptAllCommand.Execute(null);
        Assert.Equal(full - 1, _main.Review.OutputDuration, 0.01);
        Assert.False(_main.Review.HasWaiting);
    }

    [Fact]
    public async Task Every_change_can_be_taken_back_and_done_again()
    {
        CreateProject("Undo");
        await RecordAsync(3);
        await _main.Recording.StopAsync();
        var review = _main.Review;

        review.Add(EditKind.Cut, 1, 2, null, null);
        review.Move(review.Items[0], 0.5, 2);
        Assert.Equal((0.5, 2), (review.Items[0].Proposal.Start, review.Items[0].Proposal.End));
        Assert.True(review.Items[0].IsAccepted);
        review.RemoveCommand.Execute(review.Items[0]);
        Assert.Empty(review.Items);

        review.StepBackCommand.Execute(null);
        Assert.Equal(0.5, review.Items[0].Start);
        review.StepBackCommand.Execute(null);
        Assert.Equal(1, review.Items[0].Start);
        review.StepBackCommand.Execute(null);
        Assert.Empty(review.Items);
        Assert.False(review.StepBackCommand.CanExecute(null));

        review.StepForwardCommand.Execute(null);
        review.StepForwardCommand.Execute(null);
        Assert.Equal(0.5, review.Items[0].Start);
        Assert.Equal(_main.SelectedTake!.DurationSeconds - 1.5, review.OutputDuration, 0.01);
    }

    [Fact]
    public async Task An_edit_cannot_be_moved_out_of_the_take_or_to_nothing()
    {
        CreateProject("Bounds");
        await RecordAsync(3);
        await _main.Recording.StopAsync();
        var review = _main.Review;
        var length = _main.SelectedTake!.DurationSeconds;

        review.Add(EditKind.Cut, 1, 2, null, null);
        review.Move(review.Items[0], -5, 99);
        Assert.Equal(0, review.Items[0].Start);
        Assert.Equal(length, review.Items[0].Proposal.End, 0.01);

        review.Move(review.Items[0], 1, 1);
        Assert.Equal(1.1, review.Items[0].Proposal.End, 0.001);
    }

    [Fact]
    public async Task Deciding_by_keyboard_goes_on_to_the_next_suggestion()
    {
        CreateProject("Keys");
        await RecordAsync(3);
        await _main.Recording.StopAsync();
        foreach (var n in new[] { 1, 2 })
        {
            _store.SaveProposal(_main.SelectedProject!.Id, new EditProposal
            {
                Id = $"s-{n}", TakeId = _main.SelectedTake!.Id, Kind = EditKind.Cut, Start = n, End = n + 0.5, ProposedBy = "rough-cut",
            });
        }

        _main.RefreshFromDisk();
        _main.Review.Selected = _main.Review.Items[0];

        _main.Review.DecideSelected(accept: true);
        Assert.Equal("s-2", _main.Review.Selected!.Id);
        _main.Review.DecideSelected(accept: false);
        Assert.True(_main.Review.Items[0].IsAccepted);
        Assert.True(_main.Review.Items[1].IsRejected);
    }

    [Fact]
    public async Task Export_reports_progress_and_offers_the_folder()
    {
        CreateProject("Export");
        await RecordAsync(2);
        await _main.Recording.StopAsync();
        _main.Export.Profiles.Single(p => p.Profile == ExportProfile.X).IsSelected = true;

        await _main.Export.ExportAsync();
        Assert.Equal("2 videos are ready.", _main.Notice);
        Assert.True(_main.HasProgress);

        _main.NoticeActionCommand.Execute(null);
        Assert.True(File.Exists(_shell.Shown));
        Assert.Equal(TakeStatus.Exported, _main.SelectedTake!.Status);
    }

    [Fact]
    public async Task A_handout_needs_the_text_and_no_video()
    {
        CreateProject("Handout");
        await RecordAsync(2);
        await _main.Recording.StopAsync();
        var export = _main.Export;
        export.Handout = true;
        export.Profiles.ToList().ForEach(p => p.IsSelected = false);
        Assert.False(export.CanWriteHandout);
        Assert.False(export.ExportCommand.CanExecute(null));

        _store.SaveTranscript(_main.SelectedProject!.Id, _main.SelectedTake!.Id, new Transcript { Words = [new() { Start = 0, End = 1, Text = "Ports." }] });
        _main.RefreshFromDisk();
        Assert.True(export.CanWriteHandout);
        Assert.True(export.ExportCommand.CanExecute(null));
        await export.ExportAsync();

        Assert.Equal("Your handout is ready.", _main.Notice);
        _main.NoticeActionCommand.Execute(null);
        Assert.Contains("-handout.", _shell.Shown); // a PDF where a browser can print one
        Assert.True(new FileInfo(_shell.Shown!).Length > 1000);
        Assert.NotEqual(TakeStatus.Exported, _main.SelectedTake!.Status);
    }

    [Fact]
    public async Task Several_takes_can_be_exported_as_one_video()
    {
        CreateProject("Join");
        await RecordAsync(2);
        await _main.Recording.StopAsync();
        Assert.False(_main.Export.HasSeveralTakes);
        _main.Export.Video = _main.Export.VideoChoices[1];
        Assert.False(_main.Export.JoinsTakes, "one take is nothing to join");
        _main.Export.Video = _main.Export.VideoChoices[0];

        await RecordAsync(2);
        await _main.Recording.StopAsync();
        Assert.True(_main.Export.HasSeveralTakes);
        Assert.False(_main.Export.JoinsTakes, "exporting this take stays the default");
        Assert.Equal(_main.Review.Summary, _main.Export.Summary);

        _main.Export.Video = _main.Export.VideoChoices.Single(c => c.Name == "All takes, in order");
        Assert.StartsWith("2 takes", _main.Export.Summary);
        await _main.Export.ExportAsync();

        Assert.Equal("Your video is ready.", _main.Notice);
        Assert.All(_main.Takes, t => Assert.Equal(TakeStatus.Exported, t.Status));
        _main.NoticeActionCommand.Execute(null);
        var length = new FfmpegExporter(new ProcessRunner()).Probe(_shell.Shown!).DurationSeconds!.Value;
        Assert.Equal(_main.Takes.Sum(t => t.DurationSeconds), length, 0.15);
    }

    [Fact]
    public async Task What_an_agent_changes_on_disk_shows_up()
    {
        CreateProject("Agent");
        await RecordAsync(2);
        await _main.Recording.StopAsync();

        _store.SaveProposal(_main.SelectedProject!.Id, new EditProposal
        {
            Id = "agent-1", TakeId = _main.SelectedTake!.Id, Kind = EditKind.Zoom, Start = 0.5, End = 1.5,
            Region = new EditRegion(0, 0, 0.5, 0.5), Reason = "look here",
        });
        _main.RefreshFromDisk();

        Assert.Equal("Look here", Assert.Single(_main.Review.Items).Reason);
    }

    [Fact]
    public async Task A_file_that_is_no_video_leaves_a_message_and_no_take()
    {
        CreateProject("Import");
        var notes = Path.Combine(_root, "notes.txt");
        await File.WriteAllTextAsync(notes, "not a video");

        await _main.ImportAsync(notes);

        Assert.True(_main.HasNotice);
        Assert.Empty(_main.Takes);
    }

    [Fact]
    public void Deleting_asks_first()
    {
        CreateProject("Keep me");
        _shell.Answer = false;
        _main.DeleteProjectCommand.Execute(null);
        Assert.Single(_main.Projects);

        _shell.Answer = true;
        _main.DeleteProjectCommand.Execute(null);
        Assert.Empty(_main.Projects);
        Assert.False(_main.HasProjects);
    }

    [Fact]
    public void A_new_edit_stays_inside_the_take_and_needs_what_it_needs()
    {
        var edit = _main.Review.NewEdit;
        edit.Open(playhead: 9, takeDuration: 10);
        Assert.Equal((9, 10), (edit.Start, edit.End));

        edit.EndHere(4);
        Assert.Equal((1, 4), (edit.Start, edit.End));

        edit.Choice = edit.Choices.Single(c => c.Kind == EditKind.Title);
        Assert.False(edit.CanAdd);
        edit.Text = "Hello";
        Assert.True(edit.CanAdd);
        Assert.False(edit.ShowsRegion);

        edit.Choice = edit.Choices.Single(c => c.Kind == EditKind.Blur);
        Assert.True(edit.ShowsRegion);
    }

    [Theory]
    [InlineData(7, "0:07", "7 s")]
    [InlineData(90, "1:30", "1 min 30 s")]
    [InlineData(3723, "1:02:03", "1 h 2 min")]
    public void Times_read_the_way_people_say_them(double seconds, string clock, string length)
    {
        Assert.Equal(clock, Format.Clock(seconds));
        Assert.Equal(length, Format.Length(seconds));
    }

    [Fact]
    public async Task The_sound_of_the_PC_is_off_until_switched_on_and_then_remembered()
    {
        CreateProject("Sound");
        Assert.False(_main.Recording.SystemSound);

        _main.Recording.SystemSound = true;
        await RecordAsync(1);
        await _main.Recording.StopAsync();

        using var next = new MainViewModel(_shell, _store, Path.Combine(_root, "settings.json"));
        Assert.True(next.Recording.SystemSound);
    }

    [Fact]
    public void Damaged_settings_do_not_stop_the_app()
    {
        var path = Path.Combine(_root, "broken.json");
        File.WriteAllText(path, "{ \"Display\": ");

        Assert.Equal(new AppSettings(), AppSettings.Load(path));
    }

    private MainViewModel WithTools(HashSet<SetupPart> installed, List<SetupPart> asked, Exception? failure = null) => new(
        _shell, _store, Path.Combine(_root, "setup.json"), createSetup: main => new SetupViewModel(main, installed.Contains, (part, progress, _) =>
        {
            asked.Add(part);
            progress.Report(new SetupProgress("tool", 0.5, 1_000_000));
            if (failure is not null)
            {
                throw failure;
            }

            installed.Add(part);
        }));

    [Fact]
    public async Task Missing_tools_are_offered_one_after_the_other_and_installed_with_a_click()
    {
        List<SetupPart> asked = [];
        using var main = WithTools([], asked);

        main.Setup.Check();
        Assert.True(main.Setup.IsVisible);
        Assert.False(main.Setup.CanWait);
        Assert.Contains("ffmpeg", main.Setup.Title);

        Assert.True(await main.Setup.InstallAsync());
        Assert.Equal([SetupPart.Ffmpeg], asked);
        Assert.True(main.Setup.IsVisible); // now speech to text, which can wait
        Assert.True(main.Setup.CanWait);

        Assert.True(await main.Setup.InstallAsync());
        Assert.Equal([SetupPart.Ffmpeg, SetupPart.Whisper, SetupPart.Model], asked);
        Assert.False(main.Setup.IsVisible);
    }

    [Fact]
    public void Not_now_is_remembered_after_a_restart()
    {
        using (var main = WithTools([SetupPart.Ffmpeg], []))
        {
            main.Setup.Check();
            Assert.True(main.Setup.IsVisible);
            main.Setup.NotNowCommand.Execute(null);
            Assert.False(main.Setup.IsVisible);
        }

        using var next = WithTools([SetupPart.Ffmpeg], []);
        next.Setup.Check();
        Assert.False(next.Setup.IsVisible);
        Assert.True(next.Setup.IsSpeechMissing);
    }

    [Fact]
    public async Task A_failed_download_is_explained_and_can_be_tried_again()
    {
        using var main = WithTools([SetupPart.Ffmpeg, SetupPart.Whisper], [], new InvalidOperationException("No connection."));
        main.Setup.Check();

        Assert.False(await main.Setup.InstallAsync());

        Assert.Equal("No connection.", main.Notice);
        Assert.True(main.Setup.IsVisible);
        Assert.True(main.Setup.InstallCommand.CanExecute(null));
    }

    /// <summary>A take with a camera and three sentences. The files only have to exist; nothing plays them here.</summary>
    private ReviewViewModel OpenLecture()
    {
        var project = _store.CreateProject("Lecture");
        var take = _store.CreateTake(project.Id, "Week 1");
        (take.DurationSeconds, take.SourceWidth, take.SourceHeight, take.HasAudio) = (60, 1920, 1080, true);
        (take.VideoFile, take.CameraFile) = ("video.mp4", "camera.mp4");
        foreach (var file in new[] { take.VideoFile, take.CameraFile })
        {
            File.WriteAllText(Path.Combine(_store.TakeDirectory(project.Id, take.Id), file), string.Empty);
        }

        _store.SaveTake(project.Id, take);
        _store.SaveTranscript(project.Id, take.Id, new Transcript
        {
            Words = "Welcome. um, Sorry wrong slide. Scrum works.".Split(' ')
                .Select((word, i) => new TranscriptWord { Start = i, End = i + 0.8, Text = word }).ToList(),
        });
        _main.SelectTake(project.Id, take.Id);
        return _main.Review;
    }

    [Fact]
    public void A_change_on_disk_never_lets_go_of_the_selected_take()
    {
        var review = OpenLecture();
        var seen = new List<string?>();
        _main.PropertyChanged += (_, e) => seen.Add(e.PropertyName == nameof(MainViewModel.SelectedTake) ? _main.SelectedTake?.Id : "other");
        _main.Takes.CollectionChanged += (_, _) => _main.SelectedTake = null; // what a list box does when its row changes
        _main.Projects.CollectionChanged += (_, _) => _main.SelectedProject = null;

        review.PlaceCamera(0, CameraLook.Full, null); // the take is "edited" now
        _main.RefreshFromDisk();

        Assert.NotEmpty(seen);
        Assert.DoesNotContain(null, seen);
        Assert.NotNull(_main.SelectedProject);
    }

    [Fact]
    public void Sentences_are_cut_and_come_back()
    {
        var review = OpenLecture();
        Assert.False(review.ShowsText);
        review.ShowsText = true;
        Assert.True(review.ShowsSentences);
        Assert.Equal(["Welcome.", "um, Sorry wrong slide.", "Scrum works."], review.SpokenSentences.Select(s => s.Sentence.Text));

        review.SelectedSentences = [review.SpokenSentences[0], review.SpokenSentences[1]];
        Assert.Equal("Cut 2 sentences", review.SentenceAction);
        review.CutSentencesCommand.Execute(null);

        Assert.Equal([true, true, false], review.SpokenSentences.Select(s => s.IsCut));
        Assert.Single(review.Items);
        Assert.Equal(55.1, review.OutputDuration, 0.01);
        Assert.Equal("Bring 2 sentences back", review.SentenceAction);

        review.SelectedSentences = [review.SpokenSentences[1]];
        review.CutSentencesCommand.Execute(null);
        Assert.Equal([true, false, false], review.SpokenSentences.Select(s => s.IsCut));

        review.StepBackCommand.Execute(null);
        review.StepBackCommand.Execute(null);
        Assert.Empty(review.Items);
        Assert.Equal(60, review.OutputDuration, 0.001);
    }

    [Fact]
    public void A_misheard_word_is_corrected_here_and_on_request_everywhere()
    {
        var review = OpenLecture();
        _store.SaveTranscript(_main.SelectedProject!.Id, _main.SelectedTake!.Id, new Transcript
        {
            Words = "Scram is fun. We like scram. Bye now.".Split(' ')
                .Select((word, i) => new TranscriptWord { Start = i, End = i + 0.8, Text = word }).ToList(),
        });
        review.Refresh();
        var (first, last) = (review.SpokenSentences[0], review.SpokenSentences[2]);

        review.StartCorrecting(first);
        Assert.Equal("Scram is fun.", first.Draft);
        review.FinishCorrecting(first, save: false);
        Assert.False(first.IsCorrecting);
        Assert.False(review.StepBackCommand.CanExecute(null));

        review.StartCorrecting(first);
        first.Draft = "Scrum is fun.";
        review.FinishCorrecting(first, save: true);
        Assert.Equal(["Scrum is fun.", "We like scram.", "Bye now."], review.SpokenSentences.Select(s => s.Sentence.Text));
        Assert.Same(last, review.SpokenSentences[2]);
        Assert.Equal("“Scram” is in 1 more place.", _main.Notice);
        Assert.Equal("Scrum", review.Words);

        _main.NoticeActionCommand.Execute(null);
        Assert.Equal("We like Scrum.", review.SpokenSentences[1].Sentence.Text);

        review.StepBackCommand.Execute(null);
        Assert.Equal("We like scram.", review.SpokenSentences[1].Sentence.Text);
        review.StepBackCommand.Execute(null);
        Assert.Equal("Scram is fun.", review.SpokenSentences[0].Sentence.Text);
        review.StepForwardCommand.Execute(null);
        Assert.Equal("Scrum is fun.", review.SpokenSentences[0].Sentence.Text);

        for (var i = 0; i < 50; i++) // faster than the clock of the file system ticks
        {
            review.StepBackCommand.Execute(null);
            Assert.Equal("Scram is fun.", review.SpokenSentences[0].Sentence.Text);
            review.StepForwardCommand.Execute(null);
            Assert.Equal("Scrum is fun.", review.SpokenSentences[0].Sentence.Text);
        }
    }

    [Fact]
    public void Single_words_that_are_cut_show_inside_their_sentence()
    {
        var review = OpenLecture();

        review.Add(EditKind.Cut, 0.9, 1.9, null, null);

        var sentence = review.SpokenSentences[1];
        Assert.False(sentence.IsCut);
        Assert.Equal([new SpokenRun("um,", true), new SpokenRun(" Sorry wrong slide.", false)], sentence.Runs);
        Assert.Same(sentence, review.MarkCurrent(1.5));
        Assert.Null(review.MarkCurrent(1.6));
        Assert.True(sentence.IsCurrent);
    }

    [Fact]
    public void Moving_the_camera_later_keeps_where_it_was_before_and_is_one_step_back()
    {
        var review = OpenLecture();
        var left = new EditRegion(0.1, 0.3, 0.2, 0.3556);

        review.PlaceCamera(0, CameraLook.Full, null);
        review.PlaceCamera(20, CameraLook.Bubble, left);

        Assert.Equal(["Camera full screen", "Camera moved"], review.Items.Select(i => i.Title));
        Assert.Equal([(0, 20), (20, 60)], review.Items.Select(i => (i.Proposal.Start, i.Proposal.End)));

        review.StepBackCommand.Execute(null);
        Assert.Equal((0, 60), (Assert.Single(review.Items).Proposal.Start, review.Items[0].Proposal.End));
        review.StepForwardCommand.Execute(null);
        Assert.Equal(left, review.Items[1].Proposal.Region);
    }

    private sealed class FakeShell : IShell
    {
        public bool Answer { get; set; } = true;

        public string? Shown { get; private set; }

        public bool Confirm(string question, string details, string action) => Answer;

        public string? PickVideo() => null;

        public string? PickImage() => null;

        public void ShowInFolder(string path) => Shown = path;

        public void CopyText(string text)
        {
        }

        public void OnUi(Action action) => action();
    }
}
