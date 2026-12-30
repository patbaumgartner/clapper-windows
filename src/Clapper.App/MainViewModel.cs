using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Export;
using Clapper.Core.Recording;
using Clapper.Core.Runtime;
using Clapper.Core.Storage;

namespace Clapper.App;

/// <summary>
/// The state and behavior of the main window: projects, takes, proposals, recording and export.
/// Everything goes through Clapper.Core — the same engines the CLI and the MCP server use — so
/// what works here works everywhere. Fast file operations run inline; recording and export run
/// on background threads and report through <see cref="StatusMessage"/>.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ProjectStore _store;
    private readonly ExportService _exportService;
    private readonly DispatcherTimer _elapsedTimer;
    private readonly Dispatcher _dispatcher;
    private RecordingService? _recording;
    private string? _recordingTakeId;
    private DateTime _recordingStartedUtc;

    public MainViewModel()
    {
        var root = Environment.GetEnvironmentVariable("CLAPPER_ROOT");
        _store = new ProjectStore(string.IsNullOrEmpty(root) ? DefaultRoot() : root);
        _exportService = new ExportService(new FfmpegExporter(new ProcessRunner()));
        _dispatcher = Dispatcher.CurrentDispatcher;

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _elapsedTimer.Tick += (_, _) => RecordingElapsed = DateTime.UtcNow - _recordingStartedUtc;

        NewProjectCommand = new RelayCommand(NewProject, () => !string.IsNullOrWhiteSpace(NewProjectName) && !IsBusy);
        RefreshCommand = new RelayCommand(RefreshAll, () => !IsBusy);
        RecordCommand = new RelayCommand(StartRecording, () => SelectedProject is not null && !IsRecording && !IsBusy);
        StopRecordingCommand = new RelayCommand(StopRecording, () => IsRecording);
        RoughCutCommand = new RelayCommand(RunRoughCut, () => SelectedTake is not null && !IsBusy);
        AcceptCommand = new RelayCommand(() => DecideSelected(EditStatus.Accepted), () => SelectedProposal is not null && !IsBusy);
        RejectCommand = new RelayCommand(() => DecideSelected(EditStatus.Rejected), () => SelectedProposal is not null && !IsBusy);
        UndoCommand = new RelayCommand(() => DecideSelected(EditStatus.Proposed), () => SelectedProposal is not null && !IsBusy);
        ExportCommand = new RelayCommand(ExportSelected, () => SelectedTake?.HasVideo == true && !IsBusy);
        DeleteProjectCommand = new RelayCommand(DeleteProject, () => SelectedProject is not null && !IsBusy);
    }

    // ---------------------------------------------------------------- collections and selections

    public ObservableCollection<ProjectItem> Projects { get; } = [];

    private ProjectItem? _selectedProject;
    public ProjectItem? SelectedProject
    {
        get => _selectedProject;
        set { if (Set(ref _selectedProject, value)) { RefreshTakes(); RefreshProposals(); } }
    }

    public ObservableCollection<TakeItem> Takes { get; } = [];

    private TakeItem? _selectedTake;
    public TakeItem? SelectedTake
    {
        get => _selectedTake;
        set { if (Set(ref _selectedTake, value)) { RefreshProposals(); RefreshChapters(); } }
    }

    public ObservableCollection<ProposalItem> Proposals { get; } = [];

    private ProposalItem? _selectedProposal;
    public ProposalItem? SelectedProposal
    {
        get => _selectedProposal;
        set => Set(ref _selectedProposal, value);
    }

    // ---------------------------------------------------------------- form state

    private string _newProjectName = string.Empty;
    public string NewProjectName
    {
        get => _newProjectName;
        set
        {
            if (Set(ref _newProjectName, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    private string _newTakeTitle = string.Empty;
    public string NewTakeTitle { get => _newTakeTitle; set => Set(ref _newTakeTitle, value); }

    private bool _recordMic = true;
    public bool RecordMic { get => _recordMic; set => Set(ref _recordMic, value); }

    private bool _recordCamera;
    public bool RecordCamera { get => _recordCamera; set => Set(ref _recordCamera, value); }

    private ExportProfile _exportProfile = ExportProfile.YouTube;
    public ExportProfile ExportProfile
    {
        get => _exportProfile;
        set => Set(ref _exportProfile, value);
    }

    public IReadOnlyList<ExportProfile> ExportProfiles { get; } = ExportProfile.All;

    private bool _exportAllProfiles;
    public bool ExportAllProfiles { get => _exportAllProfiles; set => Set(ref _exportAllProfiles, value); }

    // ---------------------------------------------------------------- status and recording state

    private string _statusMessage = "Ready. Projects live in your Videos folder — nothing is uploaded, ever.";
    public string StatusMessage { get => _statusMessage; private set { if (Set(ref _statusMessage, value)) { OnPropertyChanged(nameof(HasStatus)); } } }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    private bool _isRecording;
    public bool IsRecording
    {
        get => _isRecording;
        private set
        {
            if (Set(ref _isRecording, value))
            {
                if (value)
                {
                    _recordingStartedUtc = DateTime.UtcNow;
                    _elapsedTimer.Start();
                }
                else
                {
                    _elapsedTimer.Stop();
                    RecordingElapsed = TimeSpan.Zero;
                }

                RaiseRecordingCommandsChanged();
            }
        }
    }

    private TimeSpan _recordingElapsed;
    public TimeSpan RecordingElapsed { get => _recordingElapsed; private set => Set(ref _recordingElapsed, value); }

    public string RecordingElapsedDisplay => $"{(int)RecordingElapsed.TotalMinutes:00}:{RecordingElapsed.Seconds:00}";

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    private string _chaptersText = string.Empty;
    public string ChaptersText { get => _chaptersText; private set { if (Set(ref _chaptersText, value)) { OnPropertyChanged(nameof(HasChapters)); } } }

    public bool HasChapters => !string.IsNullOrEmpty(ChaptersText);

    public string StoreRoot => _store.RootDirectory;

    // ---------------------------------------------------------------- commands

    public ICommand NewProjectCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand RecordCommand { get; }
    public ICommand StopRecordingCommand { get; }
    public ICommand RoughCutCommand { get; }
    public ICommand AcceptCommand { get; }
    public ICommand RejectCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand DeleteProjectCommand { get; }

    private void NewProject()
    {
        try
        {
            var project = _store.CreateProject(NewProjectName.Trim());
            NewProjectName = string.Empty;
            RefreshProjects();
            SelectedProject = Projects.FirstOrDefault(p => p.Id == project.Id);
            SetStatus($"Created project '{project.Name}'.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not create the project: {ex.Message}");
        }
    }

    private void DeleteProject()
    {
        if (SelectedProject is not { } project)
        {
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"Delete project '{project.Name}' and all of its takes, proposals and exports?\nThis cannot be undone.",
            "Clapper", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

        if (!confirm)
        {
            return;
        }

        try
        {
            _store.DeleteProject(project.Id);
            SelectedProject = null;
            RefreshProjects();
            SetStatus($"Deleted project '{project.Name}'.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not delete the project: {ex.Message}");
        }
    }

    private void RefreshAll()
    {
        RefreshProjects();
        SetStatus($"Refreshed from {_store.RootDirectory}.");
    }

    // ---------------------------------------------------------------- recording

    private void StartRecording()
    {
        if (SelectedProject is not { } project)
        {
            return;
        }

        var spec = new RecordingSpec
        {
            RecordScreen = true,
            RecordMic = RecordMic,
            RecordCamera = RecordCamera,
        };

        var title = string.IsNullOrWhiteSpace(NewTakeTitle)
            ? $"Take {DateTime.Now:yyyy-MM-dd HH:mm}"
            : NewTakeTitle.Trim();
        NewTakeTitle = string.Empty;

        try
        {
            _recording = new RecordingService(_store);
            var takeId = _recording.Start(spec, project.Id, title);
            _recordingTakeId = takeId;
            IsRecording = true;
            SetStatus($"Recording \"{title}\"… press Stop when you are done. (Screen{((RecordMic || RecordCamera) ? " + camera/mic" : string.Empty)})");
            RefreshTakes();
        }
        catch (Exception ex)
        {
            _recording = null;
            SetStatus($"Recording could not start: {ex.Message}");
        }
    }

    private void StopRecording()
    {
        if (!IsRecording || _recording is null)
        {
            return;
        }

        SetStatus("Stopping — closing the last chunk…");
        IsBusy = true;

        var recording = _recording;
        var takeId = _recordingTakeId;
        var projectId = SelectedProject?.Id;

        Task.Run(() =>
        {
            try
            {
                recording.Stop(); // graceful: the current chunk is closed properly
                var outcome = takeId is not null && projectId is not null
                    ? recording.Finish(projectId, takeId)
                    : null;

                _dispatcher.Invoke(() =>
                {
                    IsRecording = false;
                    IsBusy = false;
                    _recording = null;
                    _recordingTakeId = null;

                    if (outcome is { Success: true })
                    {
                        SetStatus($"Recorded {outcome.DurationSeconds:0.0}s at {outcome.Width}x{outcome.Height}. Take ready for review.");
                        RefreshTakes();
                        var created = Takes.FirstOrDefault(t => t.Id == outcome.TakeId);
                        if (created is not null)
                        {
                            SelectedTake = created;
                        }
                    }
                    else
                    {
                        SetStatus($"Recording failed: {outcome?.Error ?? "unknown error"}");
                    }
                });
            }
            catch (Exception ex)
            {
                _dispatcher.Invoke(() =>
                {
                    IsRecording = false;
                    IsBusy = false;
                    _recording = null;
                    SetStatus($"Stopping the recording went wrong: {ex.Message}");
                });
            }
        });
    }

    // ---------------------------------------------------------------- editing

    private void RunRoughCut()
    {
        if (SelectedProject is not { } project || SelectedTake is not { } take)
        {
            return;
        }

        try
        {
            // The transcript is optional: without one, proposals come from the event log only.
            var transcript = _store.LoadTranscript(project.Id, take.Id) ?? new Transcript();
            var events = _store.LoadEvents(project.Id, take.Id);
            var proposals = RoughCutEngine.Propose(take.Id, transcript, events, take.DurationSeconds);
            _store.ReplaceProposals(project.Id, take.Id, proposals);

            RefreshProposals();
            var cuts = proposals.Count(p => p.Kind == EditKind.Cut);
            SetStatus($"Rough cut found {proposals.Count} proposal(s) ({cuts} cut(s)). Review each one below — nothing changes until you accept.");
        }
        catch (Exception ex)
        {
            SetStatus($"Rough cut failed: {ex.Message}");
        }
    }

    private void DecideSelected(EditStatus status)
    {
        if (SelectedProject is not { } project || SelectedProposal is not { } item)
        {
            return;
        }

        try
        {
            _store.SetProposalStatus(project.Id, item.Proposal.Id, status);
            RefreshProposals();
            RefreshChapters();

            SetStatus(status switch
            {
                EditStatus.Accepted => $"Accepted {item.Proposal.Id} — it is now part of the render plan.",
                EditStatus.Rejected => $"Rejected {item.Proposal.Id} — it will never be rendered.",
                _ => $"Undid the decision on {item.Proposal.Id} — it is proposed again.",
            });
        }
        catch (Exception ex)
        {
            SetStatus($"Could not update the proposal: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- export and import

    private void ExportSelected()
    {
        if (SelectedProject is not { } project || SelectedTake is not { } take)
        {
            return;
        }

        var profiles = ExportAllProfiles ? ExportProfiles.ToList() : [ExportProfile];

        SetStatus($"Exporting as {string.Join(" + ", profiles.Select(p => p.Id))}… this can take a while for long takes.");
        IsBusy = true;

        Task.Run(() =>
        {
            var outputs = new List<string>();
            var warnings = new List<string>();
            string? error = null;

            foreach (var profile in profiles)
            {
                try
                {
                    var result = _exportService.Export(_store, project.Id, take.Id, profile);
                    foreach (var warning in result.Warnings)
                    {
                        warnings.Add(warning);
                    }

                    if (result.Success && result.OutputPath is not null)
                    {
                        outputs.Add(result.OutputPath);
                    }
                    else
                    {
                        error = result.Error;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    break;
                }
            }

            var capturedError = error;
            _dispatcher.Invoke(() =>
            {
                IsBusy = false;
                RefreshTakes();

                if (capturedError is not null)
                {
                    SetStatus($"Export failed: {capturedError}");
                }
                else
                {
                    foreach (var warning in warnings)
                    {
                        SetStatus($"warning: {warning}");
                    }

                    SetStatus($"Exported {outputs.Count} file(s):\n" + string.Join("\n", outputs));
                }
            });
        });
    }

    /// <summary>Imports an existing video file as a new take (called by the window after its file dialog).</summary>
    public void ImportVideo(string videoPath)
    {
        if (SelectedProject is not { } project)
        {
            SetStatus("Select a project first.");
            return;
        }

        try
        {
            if (!File.Exists(videoPath))
            {
                SetStatus($"Video file not found: {videoPath}");
                return;
            }

            var title = string.IsNullOrWhiteSpace(NewTakeTitle)
                ? Path.GetFileNameWithoutExtension(videoPath)
                : NewTakeTitle.Trim();
            NewTakeTitle = string.Empty;

            var take = _store.CreateTake(project.Id, title);
            var takeDirectory = _store.TakeDirectory(project.Id, take.Id);

            // Copy, never move: the original file stays where it is.
            File.Copy(videoPath, Path.Combine(takeDirectory, "video.mp4"), overwrite: true);

            var source = _exportService.Exporter.Probe(Path.Combine(takeDirectory, "video.mp4"));
            take.VideoFile = "video.mp4";
            take.DurationSeconds = source.DurationSeconds ?? 0;
            take.SourceWidth = source.Width;
            take.SourceHeight = source.Height;
            take.HasAudio = source.HasAudio;
            _store.SaveTake(project.Id, take);

            RefreshTakes();
            SelectedTake = Takes.FirstOrDefault(t => t.Id == take.Id);
            SetStatus($"Imported '{Path.GetFileName(videoPath)}' as take '{title}' ({take.DurationSeconds:0.0}s, {source.Width}x{source.Height}).");
        }
        catch (Exception ex)
        {
            SetStatus($"Import failed: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- refresh helpers

    private void RefreshProjects()
    {
        var selectedId = SelectedProject?.Id;
        Projects.Clear();
        foreach (var project in _store.ListProjects())
        {
            Projects.Add(new ProjectItem(project.Id, project.Name, project.TakeCount));
        }

        SelectedProject = selectedId is null
            ? null
            : Projects.FirstOrDefault(p => p.Id == selectedId) ?? Projects.FirstOrDefault();
    }

    private void RefreshTakes()
    {
        var selectedId = SelectedTake?.Id;
        Takes.Clear();

        if (SelectedProject is { } project)
        {
            foreach (var take in _store.ListTakes(project.Id))
            {
                Takes.Add(new TakeItem(take.Id, take.Title, take.DurationSeconds, take.Status, !string.IsNullOrEmpty(take.VideoFile)));
            }
        }

        SelectedTake = selectedId is null
            ? null
            : Takes.FirstOrDefault(t => t.Id == selectedId) ?? Takes.FirstOrDefault();
    }

    private void RefreshProposals()
    {
        Proposals.Clear();

        if (SelectedProject is not { } project)
        {
            return;
        }

        var proposals = SelectedTake is null
            ? _store.ListProposals(project.Id)
            : _store.ListProposals(project.Id).Where(p => p.TakeId == SelectedTake.Id).ToList();

        foreach (var proposal in proposals.OrderBy(p => p.Start))
        {
            Proposals.Add(new ProposalItem(proposal));
        }

        SelectedProposal = null;
    }

    private void RefreshChapters()
    {
        if (SelectedProject is not { } project || SelectedTake is not { } take)
        {
            ChaptersText = string.Empty;
            return;
        }

        try
        {
            var chapters = ExportService.PreviewChapters(_store, project.Id, take.Id);
            ChaptersText = chapters.Count == 0
                ? string.Empty
                : string.Join("\n", chapters.Select(c => $"{FormatTimestamp(c.At)}  {c.Title}"));
        }
        catch
        {
            ChaptersText = string.Empty;
        }
    }

    private void SetStatus(string message) => StatusMessage = message;

    private static void RaiseRecordingCommandsChanged() => CommandManager.InvalidateRequerySuggested();

    private static string DefaultRoot()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return string.IsNullOrEmpty(videos)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Clapper")
            : Path.Combine(videos, "Clapper");
    }

    private static string FormatTimestamp(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    // ---------------------------------------------------------------- INotifyPropertyChanged

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _elapsedTimer.Stop();

        // Closing the window mid-recording: stop gracefully so the current chunk is not lost.
        if (IsRecording && _recording is not null)
        {
            try
            {
                _recording.Stop(TimeSpan.FromSeconds(30));
                if (_recordingTakeId is { } takeId && SelectedProject is { } project)
                {
                    _recording.Finish(project.Id, takeId);
                }
            }
            catch
            {
                // Best effort on shutdown; chunks stay on disk either way.
            }
        }

        GC.SuppressFinalize(this);
    }
}

// ---------------------------------------------------------------- list items

public sealed class ProjectItem(string id, string name, int takeCount)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public int TakeCount { get; } = takeCount;

    public string Display => TakeCount == 1 ? $"{Name}  (1 take)" : $"{Name}  ({TakeCount} takes)";

    public override string ToString() => Display;
}

public sealed class TakeItem(string id, string title, double durationSeconds, TakeStatus status, bool hasVideo)
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    public double DurationSeconds { get; } = durationSeconds;
    public TakeStatus Status { get; } = status;
    public bool HasVideo { get; } = hasVideo;

    public string Display
    {
        get
        {
            var time = TimeSpan.FromSeconds(DurationSeconds);
            var duration = time.TotalHours >= 1 ? $"{(int)time.TotalHours}h {time.Minutes}m" : $"{time.Seconds:0.#}s";
            var video = HasVideo ? string.Empty : "  (no video)";
            return $"{Title}  ·  {duration}  ·  {Status}{video}";
        }
    }

    public override string ToString() => Display;
}

public sealed class ProposalItem(EditProposal proposal)
{
    public EditProposal Proposal { get; } = proposal;

    public string Id => Proposal.Id;
    public string Kind => Proposal.Kind.ToString();
    public string Status => Proposal.Status.ToString();
    public string Reason => Proposal.Reason;
    public string ProposedBy => Proposal.ProposedBy;

    public string Range => Proposal.Kind == EditKind.Chapter
        ? $"{Proposal.Start:0.0}s"
        : $"{Proposal.Start:0.0}–{Proposal.End:0.0}s";

    public string Display => $"{Id}  ·  {Kind}  ·  {Range}  ·  {Reason}";

    public override string ToString() => Display;
}