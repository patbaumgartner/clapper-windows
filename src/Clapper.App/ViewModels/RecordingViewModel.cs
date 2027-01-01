using System.Collections.ObjectModel;
using System.Windows.Input;
using Clapper.Core.Recording;
using Clapper.Core.Storage;

namespace Clapper.App.ViewModels;

/// <summary>What to record, and the recording while it runs.</summary>
public sealed class RecordingViewModel : ObservableObject, IDisposable
{
    public const string NoCamera = "No camera";
    public const string NoMicrophone = "No microphone";

    private readonly MainViewModel _main;
    private readonly ProjectStore _store;
    private readonly string _settingsPath;
    private readonly Func<RecordingService> _createService;
    private AppSettings _settings;
    private RecordingService? _service;
    private (string ProjectId, string TakeId) _take;
    private DateTime _startedAt;
    private int _chapterCount;

    public RecordingViewModel(MainViewModel main, ProjectStore store, string? settingsPath = null, Func<RecordingService>? createService = null)
    {
        _main = main;
        _store = store;
        _settingsPath = settingsPath ?? AppSettings.DefaultPath;
        _settings = AppSettings.Load(_settingsPath);
        _createService = createService ?? (() => new RecordingService(store));
        _systemSound = _settings.UseSystemSound;
        _followClicks = _settings.FollowClicks;
        _logActivity = _settings.LogActivity;

        StartCommand = new RelayCommand(() => _ = StartAsync(), () => !IsRecording && !_main.IsBusy && _main.SelectedProject is not null);
        StopCommand = new RelayCommand(() => _ = StopAsync(), () => IsRecording);
        ChapterCommand = new RelayCommand(MarkChapter, () => IsRecording);
        RetakeCommand = new RelayCommand(ToggleRetake, () => IsRecording);
    }

    /// <summary>Raised when recording starts or ends, so the windows can make room.</summary>
    public event EventHandler? StateChanged;

    public ObservableCollection<DisplayInfo> DisplayChoices { get; } = [];

    public ObservableCollection<string> Microphones { get; } = [];

    public ObservableCollection<string> Cameras { get; } = [];

    private DisplayInfo? _display;
    public DisplayInfo? Display { get => _display; set => Set(ref _display, value); }

    private string _microphone = NoMicrophone;
    public string Microphone { get => _microphone; set => Set(ref _microphone, value ?? NoMicrophone); }

    private string _camera = NoCamera;
    public string Camera { get => _camera; set => Set(ref _camera, value ?? NoCamera); }

    private bool _systemSound;
    public bool SystemSound { get => _systemSound; set => Set(ref _systemSound, value); }

    private bool _followClicks;
    public bool FollowClicks { get => _followClicks; set => Set(ref _followClicks, value); }

    private bool _logActivity;
    public bool LogActivity { get => _logActivity; set => Set(ref _logActivity, value); }

    private string _title = string.Empty;
    public string Title { get => _title; set => Set(ref _title, value); }

    private bool _isOpen;
    public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }

    private bool _isRecording;
    public bool IsRecording { get => _isRecording; private set => Set(ref _isRecording, value); }

    private string _elapsed = "0:00";
    public string Elapsed { get => _elapsed; private set => Set(ref _elapsed, value); }

    private bool _isRetake;

    /// <summary>True between "that went wrong" and "I start over"; the part in between becomes a cut suggestion.</summary>
    public bool IsRetake { get => _isRetake; private set => Set(ref _isRetake, value); }

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ChapterCommand { get; }
    public ICommand RetakeCommand { get; }

    /// <summary>Looks for monitors, microphones and cameras and picks what was used last time.</summary>
    public async Task LoadDevicesAsync()
    {
        IReadOnlyList<CaptureDevice> devices = [];
        try
        {
            devices = await Task.Run(() =>
            {
                using var service = _createService();
                return service.ListDevices();
            });
        }
        catch (InvalidOperationException)
        {
            // No ffmpeg yet; the banner at the top says so and how to get it.
        }

        Fill(DisplayChoices, Displays.All());
        Fill(Microphones, [NoMicrophone, .. devices.Where(d => !d.IsVideo).Select(d => d.Name)]);
        Fill(Cameras, [NoCamera, .. devices.Where(d => d.IsVideo).Select(d => d.Name)]);

        Display = DisplayChoices.FirstOrDefault(d => d.Number == _settings.Display) ?? DisplayChoices.FirstOrDefault();
        Microphone = !_settings.UseMicrophone ? NoMicrophone
            : Microphones.FirstOrDefault(m => m == _settings.Microphone) ?? Microphones.Skip(1).FirstOrDefault() ?? NoMicrophone;
        Camera = Cameras.FirstOrDefault(c => c == _settings.Camera) ?? NoCamera;
    }

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private RecordingSpec BuildSpec() => new()
    {
        Region = Display?.Region,
        RecordMic = Microphone != NoMicrophone,
        MicDevice = Microphone == NoMicrophone ? null : Microphone,
        RecordSystemSound = SystemSound,
        RecordCamera = Camera != NoCamera,
        CameraDevice = Camera == NoCamera ? null : Camera,
        LogActivity = LogActivity,
        LogClickPositions = FollowClicks,
    };

    public async Task StartAsync(RecordingSpec? spec = null)
    {
        if (_main.SelectedProject is not { } project || IsRecording)
        {
            return;
        }

        IsOpen = false;
        SaveChoices();
        spec ??= BuildSpec();
        var title = string.IsNullOrWhiteSpace(Title) ? $"Take {project.TakeCount + 1}" : Title.Trim();
        var service = _createService();

        var started = await _main.RunAsync("Getting ready…", _ => _take = (project.Id, service.Start(spec, project.Id, title)));
        if (!started)
        {
            service.Dispose();
            return;
        }

        _service = service;
        _startedAt = DateTime.UtcNow;
        _chapterCount = 0;
        Title = string.Empty;
        Elapsed = "0:00";
        IsRetake = false;
        IsRecording = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Called a few times per second: moves the clock and notices when ffmpeg gave up.</summary>
    public void Tick()
    {
        if (!IsRecording)
        {
            return;
        }

        Elapsed = Format.Clock((DateTime.UtcNow - _startedAt).TotalSeconds);
        if (_service is { IsRecording: false })
        {
            _ = StopAsync(endedByItself: true);
        }
    }

    public async Task StopAsync(bool endedByItself = false)
    {
        if (!IsRecording || _service is not { } service)
        {
            return;
        }

        var (projectId, takeId) = _take; // the user may have clicked another project in the meantime
        IsRecording = false;
        _service = null;
        if (IsRetake)
        {
            ToggleRetakeMark(service, projectId, takeId);
        }

        StateChanged?.Invoke(this, EventArgs.Empty); // the window comes back at once and shows the progress itself

        RecordingOutcome? outcome = null;
        var ingested = 0;
        var done = await _main.RunAsync("Saving your take…", _ =>
        {
            service.Stop();
            outcome = service.Finish(projectId, takeId);
            if (outcome.Success)
            {
                ingested = EventIngest.Run(_store, projectId, _store.LoadTake(projectId, takeId)!).Added;
            }
        });

        service.Dispose();
        if (!done)
        {
            return;
        }

        if (outcome is not { Success: true })
        {
            _main.Notify($"The recording could not be saved: {outcome?.Error}");
            return;
        }

        _main.SelectTake(projectId, takeId);
        var events = ingested > 0 ? $" {ingested} events from your shell and editor came along." : string.Empty;
        var warning = outcome.Warning is null ? string.Empty : $" {outcome.Warning}";
        _main.Notify(endedByItself
            ? $"The recording stopped on its own after {Format.Length(outcome.DurationSeconds)}. What was recorded is safe.{events}{warning}"
            : $"Recorded {Format.Length(outcome.DurationSeconds)}.{events}{warning}");
    }

    private void MarkChapter()
    {
        _chapterCount++;
        _main.Try(() => _service?.Mark(_take.ProjectId, _take.TakeId, "chapter", $"Chapter {_chapterCount}"));
    }

    private void ToggleRetake()
    {
        if (_service is { } service)
        {
            ToggleRetakeMark(service, _take.ProjectId, _take.TakeId);
        }
    }

    private void ToggleRetakeMark(RecordingService service, string projectId, string takeId)
    {
        _main.Try(() => service.Mark(projectId, takeId, "retake", IsRetake ? "end" : "start"));
        IsRetake = !IsRetake;
    }

    private void SaveChoices()
    {
        _settings = new AppSettings
        {
            Display = Display?.Number ?? 1,
            UseMicrophone = Microphone != NoMicrophone,
            Microphone = Microphone == NoMicrophone ? _settings.Microphone : Microphone,
            Camera = Camera == NoCamera ? null : Camera,
            UseSystemSound = SystemSound,
            FollowClicks = FollowClicks,
            LogActivity = LogActivity,
        };
        _settings.Save(_settingsPath);
    }

    /// <summary>Closing the app in the middle of a recording still saves the take.</summary>
    public void Dispose()
    {
        if (_service is { } service && IsRecording)
        {
            IsRecording = false;
            try
            {
                service.Stop(TimeSpan.FromSeconds(30));
                service.Finish(_take.ProjectId, _take.TakeId);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
            {
                // The chunks stay on disk and are offered for recovery at the next start.
            }
        }

        _service?.Dispose();
        _service = null;
    }
}
