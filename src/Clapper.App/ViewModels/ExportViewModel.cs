using System.Windows.Input;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>A destination the user can tick.</summary>
public sealed class ProfileChoice(ExportProfile profile, bool isSelected) : ObservableObject
{
    public ExportProfile Profile { get; } = profile;

    public string Name => Profile.Id switch
    {
        "youtube" => "YouTube",
        "shorts" => "Shorts, TikTok, Reels",
        "linkedin" => "LinkedIn",
        "x" => "X",
        _ => "GIF",
    };

    public string Details => $"{Profile.Width} × {Profile.Height}{(Profile.IsGif ? ", silent" : string.Empty)}";

    private bool _isSelected = isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

/// <summary>A value with a name for a drop-down.</summary>
public sealed record Choice<T>(string Name, T Value)
{
    public override string ToString() => Name;
}

/// <summary>Where the video goes and how it is finished.</summary>
public sealed class ExportViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ProjectStore _store;
    private readonly ExportService _service;

    public ExportViewModel(MainViewModel main, ProjectStore store, ExportService service)
    {
        _main = main;
        _store = store;
        _service = service;
        Profiles = ExportProfile.All.Select(p => new ProfileChoice(p, isSelected: p == ExportProfile.YouTube)).ToList();
        _captions = CaptionChoices[0];
        _camera = CameraChoices[0];
        _video = VideoChoices[0];
        main.Takes.CollectionChanged += (_, _) => OnTakesChanged();
        main.Review.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReviewViewModel.Summary))
            {
                OnPropertyChanged(nameof(Summary));
            }
            else if (e.PropertyName == nameof(ReviewViewModel.HasTranscript))
            {
                OnPropertyChanged(nameof(CanWriteHandout));
            }
        };
        ExportCommand = new RelayCommand(() => _ = ExportAsync(), () => _main.HasVideo && !_main.IsBusy && (WritesHandout || Profiles.Any(p => p.IsSelected)));
    }

    public IReadOnlyList<ProfileChoice> Profiles { get; }

    /// <summary>What the video is made of; true joins every take.</summary>
    public IReadOnlyList<Choice<bool>> VideoChoices { get; } =
    [
        new("This take", false),
        new("All takes, in order", true),
    ];

    public IReadOnlyList<Choice<CaptionMode>> CaptionChoices { get; } =
    [
        new("No captions", CaptionMode.Off),
        new("As a file (.srt)", CaptionMode.Srt),
        new("In the picture", CaptionMode.Burn),
    ];

    public IReadOnlyList<Choice<CameraPosition>> CameraChoices { get; } =
    [
        new("Bottom right", CameraPosition.BottomRight),
        new("Bottom left", CameraPosition.BottomLeft),
        new("Top right", CameraPosition.TopRight),
        new("Top left", CameraPosition.TopLeft),
        new("Hidden", CameraPosition.Off),
    ];

    private Choice<bool> _video;
    public Choice<bool> Video { get => _video; set => Set(ref _video, value, [nameof(JoinsTakes), nameof(Summary), nameof(CanWriteHandout)]); }

    public bool HasSeveralTakes => _main.Takes.Count(t => t.VideoPath is not null) > 1;

    /// <summary>The choice counts only while there is something to join.</summary>
    public bool JoinsTakes => HasSeveralTakes && Video.Value;

    public string Summary => JoinsTakes
        ? $"{_main.Takes.Count(t => t.VideoPath is not null)} takes, one after the other, each with its own edits"
        : _main.Review.Summary;

    private void OnTakesChanged()
    {
        OnPropertyChanged(nameof(HasSeveralTakes));
        OnPropertyChanged(nameof(JoinsTakes));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(CanWriteHandout));
    }

    private Choice<CaptionMode> _captions;
    public Choice<CaptionMode> Captions { get => _captions; set => Set(ref _captions, value); }

    private Choice<CameraPosition> _camera;
    public Choice<CameraPosition> Camera { get => _camera; set => Set(ref _camera, value); }

    private bool _softBackground = true;
    public bool SoftBackground { get => _softBackground; set => Set(ref _softBackground, value); }

    private bool _cleanVoice;
    public bool CleanVoice { get => _cleanVoice; set => Set(ref _cleanVoice, value); }

    private bool _handout;

    /// <summary>A page to read, next to the videos or without any.</summary>
    public bool Handout { get => _handout; set => Set(ref _handout, value); }

    /// <summary>It is made of what was said, so there has to be a text.</summary>
    public bool CanWriteHandout => JoinsTakes || _main.Review.HasTranscript;

    private bool WritesHandout => Handout && CanWriteHandout;

    private bool _isOpen;
    public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }

    public ICommand ExportCommand { get; }

    public async Task ExportAsync()
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        IsOpen = false;
        var joinsTakes = JoinsTakes;
        var writesHandout = WritesHandout;
        var profiles = Profiles.Where(p => p.IsSelected).ToList();
        var options = new ExportOptions
        {
            Captions = Captions.Value,
            Camera = Camera.Value,
            Background = SoftBackground ? FrameBackground.Blur : FrameBackground.Solid,
            CleanVoice = CleanVoice,
        };

        string? path = null;
        var warnings = new List<string>();
        var done = await _main.RunAsync("Exporting…", cancellation =>
        {
            for (var i = 0; i < profiles.Count; i++)
            {
                var index = i;
                var overall = _main.ProgressOf($"Exporting for {profiles[index].Name}…");
                var progress = new Share(overall, index, profiles.Count);

                var last = joinsTakes
                    ? _service.ExportJoined(_store, project.Id, takeIds: null, profiles[i].Profile, options: options, progress: progress, cancellationToken: cancellation)
                    : _service.Export(_store, project.Id, take.Id, profiles[i].Profile, options: options, progress: progress, cancellationToken: cancellation);
                warnings.AddRange(last.Warnings);
                if (!last.Success)
                {
                    throw new InvalidOperationException(last.Error);
                }

                path = last.OutputPath;
            }

            if (writesHandout)
            {
                var handout = new HandoutService(_service.Exporter).Write(
                    _store, project.Id, joinsTakes ? null : [take.Id], progress: _main.ProgressOf("Writing the handout…"), cancellationToken: cancellation);
                warnings.AddRange(handout.Warnings);
                path ??= handout.OutputPath;
            }
        });

        _main.RefreshTakes();
        if (done && path is not null)
        {
            var message = (profiles.Count, writesHandout) switch
            {
                (0, _) => "Your handout is ready.",
                (1, true) => "Your video and the handout are ready.",
                (1, false) => "Your video is ready.",
                (_, true) => $"{profiles.Count} videos and the handout are ready.",
                _ => $"{profiles.Count} videos are ready.",
            };
            _main.Notify(string.Join(' ', warnings.Prepend(message)), "Show in folder", () => _main.Shell.ShowInFolder(path));
        }
    }

    /// <summary>One of several exports as a part of the whole.</summary>
    private sealed class Share(IProgress<double> overall, int index, int count) : IProgress<double>
    {
        public void Report(double value) => overall.Report((index + value) / count);
    }
}
