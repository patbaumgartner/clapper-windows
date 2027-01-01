using System.Windows.Input;
using PatBaumgartner.Clapper.Core.Setup;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>
/// The card at the top of the window when something is missing: ffmpeg, without which nothing works, or speech to
/// text, which is optional and can be put off for good. Both are one click away.
/// </summary>
public sealed class SetupViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Func<SetupPart, bool> _isInstalled;
    private readonly Action<SetupPart, IProgress<SetupProgress>, CancellationToken> _install;

    public SetupViewModel(
        MainViewModel main,
        Func<SetupPart, bool>? isInstalled = null,
        Action<SetupPart, IProgress<SetupProgress>, CancellationToken>? install = null)
    {
        _main = main;
        _isInstalled = isInstalled ?? ToolInstaller.IsInstalled;
        _install = install ?? ((part, progress, cancellation) => new ToolInstaller().Install(part, progress, cancellation));
        InstallCommand = new RelayCommand(() => _ = InstallAsync(), () => !_main.IsBusy && !_main.Recording.IsRecording);
        NotNowCommand = new RelayCommand(NotNow);
    }

    public ICommand InstallCommand { get; }

    public ICommand NotNowCommand { get; }

    private bool _isFfmpegMissing;
    public bool IsFfmpegMissing { get => _isFfmpegMissing; private set => Set(ref _isFfmpegMissing, value, Dependents); }

    private bool _isSpeechMissing;
    public bool IsSpeechMissing { get => _isSpeechMissing; private set => Set(ref _isSpeechMissing, value, Dependents); }

    private static readonly string[] Dependents = [nameof(IsVisible), nameof(CanWait), nameof(Title), nameof(Text)];

    public bool IsVisible => IsFfmpegMissing || (IsSpeechMissing && !_main.Settings.SkipSpeechSetup);

    /// <summary>Clapper is useful without speech to text, but not without ffmpeg.</summary>
    public bool CanWait => !IsFfmpegMissing;

    public string Title => IsFfmpegMissing ? "One thing is missing: ffmpeg" : "Let Clapper understand what you say";

    public string Text => IsFfmpegMissing
        ? $"Clapper records and exports with it. It is free and open source. The download has {Megabytes()} MB."
        : $"It finds filler words and pauses, and writes captions. Everything happens on this PC, your voice never leaves it. The download has {Megabytes()} MB.";

    /// <summary>Looks again. Called at start and whenever the window comes back to the front.</summary>
    public void Check()
    {
        var wasMissing = IsFfmpegMissing;
        IsFfmpegMissing = !_isInstalled(SetupPart.Ffmpeg);
        IsSpeechMissing = !_isInstalled(SetupPart.Whisper) || !_isInstalled(SetupPart.Model);
        if (wasMissing && !IsFfmpegMissing)
        {
            _main.Notify("ffmpeg is installed. You are ready to record.");
            _ = _main.Recording.LoadDevicesAsync();
        }
    }

    /// <summary>Installs what the card talks about. True when it is there afterwards.</summary>
    public Task<bool> InstallAsync() => InstallAsync(Missing());

    /// <summary>Installs speech to text, for the places in the app that would like to have it.</summary>
    public Task<bool> InstallSpeechAsync() => InstallAsync(MissingSpeech());

    private async Task<bool> InstallAsync(IReadOnlyList<SetupPart> parts)
    {
        var speech = !parts.Contains(SetupPart.Ffmpeg);
        var done = await _main.RunAsync("Connecting…", cancellation =>
        {
            foreach (var part in parts)
            {
                _install(part, new Reporter(_main), cancellation);
            }
        });
        Check();
        if (done && speech)
        {
            _main.Notify("Clapper can listen now. Press Suggest edits on a take.");
        }

        return done;
    }

    private void NotNow()
    {
        _main.SaveSettings(settings => settings with { SkipSpeechSetup = true });
        OnPropertyChanged(nameof(IsVisible));
        _main.Notify("All right. Suggest edits offers it again when it would help.");
    }

    private IReadOnlyList<SetupPart> Missing() => IsFfmpegMissing ? [SetupPart.Ffmpeg] : MissingSpeech();

    private IReadOnlyList<SetupPart> MissingSpeech() =>
        [.. new[] { SetupPart.Whisper, SetupPart.Model }.Where(part => !_isInstalled(part))];

    private long Megabytes() => Missing().Sum(part => ToolDownload.For(part)?.Bytes ?? 0) / 1_000_000;

    private sealed class Reporter(MainViewModel main) : IProgress<SetupProgress>
    {
        private int _last = -1;

        public void Report(SetupProgress value)
        {
            var percent = (int)(value.Share * 100);
            if (percent != _last)
            {
                _last = percent;
                main.Shell.OnUi(() => main.ReportProgress($"Downloading {value.Title}, {value.Bytes / 1_000_000} MB", value.Share));
            }
        }
    }
}
