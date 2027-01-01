using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Recording;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.App.ViewModels;

public sealed record ProjectItem(string Id, string Name, int TakeCount)
{
    public string Details => TakeCount switch
    {
        0 => "No takes yet",
        1 => "1 take",
        _ => $"{TakeCount} takes",
    };

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{Name}, {Details}";
}

public sealed record TakeItem(string Id, string Title, double DurationSeconds, TakeStatus Status, string? VideoPath, string? CameraPath, bool HasAudio, int Width, int Height)
{
    public string Details => VideoPath is null
        ? "Not finished"
        : $"{Format.Clock(DurationSeconds)}{(Status == TakeStatus.Exported ? "  ·  Exported" : string.Empty)}";

    public string Facts => $"{Format.Clock(DurationSeconds)}  ·  {Width} × {Height}{(HasAudio ? string.Empty : "  ·  No sound")}";

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{Title}, {Details}";
}

/// <summary>
/// Projects and takes, plus the two things only one part of the app can do at a time: show progress
/// and show a message. Everything goes through Clapper.Core, the same engines the CLI and the MCP
/// server use, so what works here works everywhere.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ProjectStore _store;
    private readonly FfmpegExporter _exporter;
    private readonly string _settingsPath;
    private CancellationTokenSource? _cancellation;

    public MainViewModel(IShell shell, ProjectStore? store = null, string? settingsPath = null, Func<RecordingService>? createRecorder = null,
        Func<MainViewModel, SetupViewModel>? createSetup = null)
    {
        Shell = shell;
        _store = store ?? new ProjectStore(ProjectStore.DefaultRoot);
        _exporter = new FfmpegExporter(new ProcessRunner());
        _settingsPath = settingsPath ?? AppSettings.DefaultPath;
        Settings = AppSettings.Load(_settingsPath);
        Setup = createSetup?.Invoke(this) ?? new SetupViewModel(this);
        Review = new ReviewViewModel(this, _store);
        Export = new ExportViewModel(this, _store, new ExportService(_exporter));
        Recording = new RecordingViewModel(this, _store, createRecorder);

        CreateProjectCommand = new RelayCommand(CreateProject, () => !string.IsNullOrWhiteSpace(NewProjectName));
        DeleteProjectCommand = new RelayCommand(DeleteProject, () => SelectedProject is not null && !IsBusy && !Recording.IsRecording);
        DeleteTakeCommand = new RelayCommand(DeleteTake, () => HasTake && !IsBusy && !Recording.IsRecording);
        ImportCommand = new RelayCommand(() => _ = ImportAsync(Shell.PickVideo()), () => SelectedProject is not null && !IsBusy);
        CancelCommand = new RelayCommand(() => _cancellation?.Cancel(), () => IsBusy);
        NoticeActionCommand = new RelayCommand(() => _noticeAction?.Invoke());
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
    }

    public IShell Shell { get; }

    public ReviewViewModel Review { get; }

    public ExportViewModel Export { get; }

    public RecordingViewModel Recording { get; }

    public SetupViewModel Setup { get; }

    public string StoreRoot => _store.RootDirectory;

    // ---------------------------------------------------------------- projects and takes

    public ObservableCollection<ProjectItem> Projects { get; } = [];

    public ObservableCollection<TakeItem> Takes { get; } = [];

    private ProjectItem? _selectedProject;
    public ProjectItem? SelectedProject
    {
        get => _selectedProject;
        set
        {
            if (_isFilling)
            {
                return;
            }

            if (Set(ref _selectedProject, value, [nameof(HasProject)]))
            {
                RefreshTakes();
            }
        }
    }

    private TakeItem? _selectedTake;
    public TakeItem? SelectedTake
    {
        get => _selectedTake;
        set
        {
            if (_isFilling)
            {
                return;
            }

            if (Set(ref _selectedTake, value, [nameof(HasTake), nameof(HasVideo)]))
            {
                Review.Refresh();
            }
        }
    }

    public bool HasProject => SelectedProject is not null;

    public bool HasProjects => Projects.Count > 0;

    public bool HasTake => SelectedTake is not null;

    public bool HasVideo => SelectedTake?.VideoPath is not null;

    private string _newProjectName = string.Empty;
    public string NewProjectName { get => _newProjectName; set => Set(ref _newProjectName, value); }

    private bool _isNamingProject;

    /// <summary>True while the sidebar shows the text box for a new project.</summary>
    public bool IsNamingProject { get => _isNamingProject; set => Set(ref _isNamingProject, value); }

    public ICommand CreateProjectCommand { get; }
    public ICommand DeleteProjectCommand { get; }
    public ICommand DeleteTakeCommand { get; }
    public ICommand ImportCommand { get; }

    /// <summary>First load: projects, tools, and recordings a crash left behind.</summary>
    public async Task StartAsync()
    {
        Setup.Check();
        RefreshProjects();
        SelectedProject ??= Projects.FirstOrDefault();
        await RecoverAsync();
        await Recording.LoadDevicesAsync();
    }

    public void RefreshProjects()
    {
        var selectedId = SelectedProject?.Id;
        Fill(Projects, _store.ListProjects().Select(p => new ProjectItem(p.Id, p.Name, p.TakeCount)).ToList());
        OnPropertyChanged(nameof(HasProjects));
        SelectedProject = Projects.FirstOrDefault(p => p.Id == selectedId) ?? Projects.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedProject)); // the list may have lost the row while it was filled
    }

    public void RefreshTakes()
    {
        var selectedId = SelectedTake?.Id;
        var takes = SelectedProject is { } project
            ? _store.ListTakes(project.Id).Reverse().Select(t => ToItem(project.Id, t)).ToList()
            : [];

        Fill(Takes, takes);
        SelectedTake = Takes.FirstOrDefault(t => t.Id == selectedId) ?? Takes.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedTake));
        Review.Refresh();
    }

    private bool _isFilling;

    /// <summary>
    /// Brings a list up to date and touches only what is different. A list box reports "nothing is
    /// selected" while its row is exchanged; taken seriously, that would close the video in the player
    /// and lose the playhead after every edit.
    /// </summary>
    private void Fill<T>(ObservableCollection<T> list, IReadOnlyList<T> items)
    {
        _isFilling = true;
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (i == list.Count)
                {
                    list.Add(items[i]);
                }
                else if (!Equals(list[i], items[i]))
                {
                    list[i] = items[i];
                }
            }

            while (list.Count > items.Count)
            {
                list.RemoveAt(list.Count - 1);
            }
        }
        finally
        {
            _isFilling = false;
        }
    }

    /// <summary>Reads the store again after something outside the app changed it.</summary>
    public void RefreshFromDisk()
    {
        if (!IsBusy && !Recording.IsRecording)
        {
            RefreshProjects();
            RefreshTakes();
        }
    }

    private TakeItem ToItem(string projectId, TakeMeta take)
    {
        var directory = _store.TakeDirectory(projectId, take.Id);
        return new TakeItem(take.Id, take.Title, take.DurationSeconds, take.Status,
            Existing(take.VideoFile), Existing(take.CameraFile), take.HasAudio, take.SourceWidth, take.SourceHeight);

        string? Existing(string? fileName)
        {
            var path = string.IsNullOrEmpty(fileName) ? null : Path.Combine(directory, fileName);
            return File.Exists(path) ? path : null;
        }
    }

    public void SelectTake(string projectId, string takeId)
    {
        RefreshProjects();
        SelectedProject = Projects.FirstOrDefault(p => p.Id == projectId) ?? SelectedProject;
        RefreshTakes();
        SelectedTake = Takes.FirstOrDefault(t => t.Id == takeId) ?? SelectedTake;
    }

    private void CreateProject() => Try(() =>
    {
        var project = _store.CreateProject(NewProjectName.Trim());
        NewProjectName = string.Empty;
        IsNamingProject = false;
        RefreshProjects();
        SelectedProject = Projects.FirstOrDefault(p => p.Id == project.Id);
    });

    private void DeleteProject()
    {
        if (SelectedProject is { } project
            && Shell.Confirm($"Delete “{project.Name}”?", "Its takes, edits and exports are deleted from your disk. This cannot be undone.", "Delete"))
        {
            DeleteFromDisk(() => _store.DeleteProject(project.Id));
        }
    }

    private void DeleteTake()
    {
        if (this is { SelectedProject: { } project, SelectedTake: { } take }
            && Shell.Confirm($"Delete “{take.Title}”?", "The recording and its edits are deleted from your disk. Exported videos stay. This cannot be undone.", "Delete"))
        {
            DeleteFromDisk(() => _store.DeleteTake(project.Id, take.Id));
        }
    }

    private void DeleteFromDisk(Action delete)
    {
        SelectedTake = null; // lets go of the video file the player has open
        Try(delete);
        RefreshProjects();
        RefreshTakes();
    }

    /// <summary>Copies a video into the project as a new take.</summary>
    public async Task ImportAsync(string? videoPath)
    {
        if (videoPath is null || SelectedProject is not { } project)
        {
            return;
        }

        TakeMeta? take = null;
        if (await RunAsync("Importing…", _ => take = TakeImporter.Import(_store, _exporter, project.Id, videoPath)))
        {
            SelectTake(project.Id, take!.Id);
        }
    }

    private async Task RecoverAsync()
    {
        var interrupted = Projects
            .SelectMany(p => RecordingService.FindInterrupted(_store, p.Id).Select(t => (ProjectId: p.Id, Take: t)))
            .ToList();
        if (interrupted.Count == 0)
        {
            return;
        }

        var recovered = 0;
        await RunAsync("Finishing a recording that was interrupted…", _ =>
        {
            using var service = new RecordingService(_store);
            recovered = interrupted.Count(i => service.Finish(i.ProjectId, i.Take.Id).Success);
        });

        if (recovered > 0)
        {
            var last = interrupted[^1];
            SelectTake(last.ProjectId, last.Take.Id);
            Notify(recovered == 1 ? $"“{last.Take.Title}” was interrupted last time. It is back." : $"{recovered} interrupted recordings are back.");
        }
    }

    // ---------------------------------------------------------------- settings

    public AppSettings Settings { get; private set; }

    public void SaveSettings(Func<AppSettings, AppSettings> change)
    {
        Settings = change(Settings);
        Settings.Save(_settingsPath);
    }

    // ---------------------------------------------------------------- one job at a time

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }

    private string _busyText = string.Empty;
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private bool _hasProgress;
    public bool HasProgress { get => _hasProgress; private set => Set(ref _hasProgress, value, [nameof(IsIndeterminate)]); }

    public bool IsIndeterminate => !HasProgress;

    public ICommand CancelCommand { get; }

    public void ReportProgress(string text, double share)
    {
        BusyText = text;
        Progress = share;
        HasProgress = true;
    }

    /// <summary>Progress of the running work under one text.</summary>
    public IProgress<double> ProgressOf(string text) => new DirectProgress(share => Shell.OnUi(() => ReportProgress(text, share)));

    private sealed class DirectProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>Runs work off the user interface thread. True when it finished; failures become a message.</summary>
    public async Task<bool> RunAsync(string text, Action<CancellationToken> work)
    {
        if (IsBusy)
        {
            return false;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        Notice = null;
        BusyText = text;
        HasProgress = false;
        IsBusy = true;
        try
        {
            await Task.Run(() => work(cancellation.Token), cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            Notify("Canceled. Nothing was changed.");
            return false;
        }
        catch (Exception ex)
        {
            Notify(ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
            _cancellation = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Runs something short right here; a failure becomes a message instead of a crash.</summary>
    public void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or InvalidDataException)
        {
            Notify(ex.Message);
        }
    }

    // ---------------------------------------------------------------- messages

    private Action? _noticeAction;

    private string? _notice;
    public string? Notice { get => _notice; private set => Set(ref _notice, value, [nameof(HasNotice)]); }

    public bool HasNotice => Notice is not null;

    private string? _noticeActionName;
    public string? NoticeActionName { get => _noticeActionName; private set => Set(ref _noticeActionName, value, [nameof(HasNoticeAction)]); }

    public bool HasNoticeAction => NoticeActionName is not null;

    public ICommand NoticeActionCommand { get; }
    public ICommand DismissNoticeCommand { get; }

    public void Notify(string message, string? actionName = null, Action? action = null)
    {
        _noticeAction = action;
        NoticeActionName = actionName;
        Notice = message;
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        Recording.Dispose();
    }
}
