using System.Windows.Input;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>A kind of edit the user can add by hand.</summary>
public sealed record EditChoice(EditKind Kind, string Name, string Hint)
{
    public override string ToString() => Name;
}

/// <summary>
/// The "add an edit" form: what, from when to when, and where in the picture. The times follow the
/// playhead, the place is drawn on the video.
/// </summary>
public sealed class NewEditViewModel : ObservableObject
{
    private const double DefaultLength = 3;
    private static readonly EditRegion DefaultRegion = new(0.3, 0.35, 0.4, 0.3);

    private readonly ReviewViewModel _review;
    private double _takeDuration;

    public NewEditViewModel(ReviewViewModel review)
    {
        _review = review;
        AddCommand = new RelayCommand(Add, () => CanAdd);
        CancelCommand = new RelayCommand(() => IsOpen = false);
    }

    public IReadOnlyList<EditChoice> Choices { get; } =
    [
        new(EditKind.Cut, "Cut", "Remove this part"),
        new(EditKind.SpeedUp, "Speed up", "Play this part four times faster"),
        new(EditKind.Zoom, "Zoom in", "Drag the frame on the video onto what matters"),
        new(EditKind.Blur, "Hide an area", "Drag the frame on the video over what nobody should read"),
        new(EditKind.Title, "Title", "Show a line of text at the bottom"),
        new(EditKind.Chapter, "Chapter", "Mark where a new topic starts"),
    ];

    private bool _isOpen;
    public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value, [nameof(ShowsRegion)]); }

    private EditChoice? _choice;
    public EditChoice? Choice
    {
        get => _choice;
        set => Set(ref _choice, value, [nameof(NeedsText), nameof(NeedsEnd), nameof(ShowsRegion), nameof(CanAdd)]);
    }

    public bool NeedsText => Choice?.Kind is EditKind.Title or EditKind.Chapter;

    public bool NeedsEnd => Choice?.Kind != EditKind.Chapter;

    /// <summary>True while the frame on the video is there to be dragged.</summary>
    public bool ShowsRegion => IsOpen && Choice is { Kind: EditKind.Zoom or EditKind.Blur };

    private double _start;
    public double Start { get => _start; private set => Set(ref _start, value, [nameof(StartText), nameof(CanAdd)]); }

    private double _end;
    public double End { get => _end; private set => Set(ref _end, value, [nameof(EndText), nameof(CanAdd)]); }

    public string StartText => Format.Clock(Start);

    public string EndText => Format.Clock(End);

    private string _text = string.Empty;
    public string Text { get => _text; set => Set(ref _text, value, [nameof(CanAdd)]); }

    private EditRegion _region = DefaultRegion;
    public EditRegion Region { get => _region; set => Set(ref _region, value.Clamped()); }

    public bool CanAdd => Choice is not null
        && (!NeedsEnd || End - Start >= 0.1)
        && (!NeedsText || !string.IsNullOrWhiteSpace(Text));

    public ICommand AddCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>Opens the form for the moment under the playhead.</summary>
    public void Open(double playhead, double takeDuration)
    {
        _takeDuration = takeDuration;
        Choice ??= Choices[0];
        Text = string.Empty;
        Region = DefaultRegion;
        Start = Math.Clamp(playhead, 0, Math.Max(0, takeDuration - 0.1));
        End = Math.Min(Start + DefaultLength, takeDuration);
        IsOpen = true;
    }

    /// <summary>Moves the start to the playhead; the end keeps its distance when it would be passed.</summary>
    public void StartHere(double playhead)
    {
        var length = Math.Max(End - Start, DefaultLength);
        Start = playhead;
        if (End <= Start)
        {
            End = Math.Min(Start + length, _takeDuration);
        }
    }

    public void EndHere(double playhead)
    {
        End = playhead;
        if (Start >= End)
        {
            Start = Math.Max(0, End - DefaultLength);
        }
    }

    private void Add()
    {
        var kind = Choice!.Kind;
        _review.Add(kind, Start, NeedsEnd ? End : Start, ShowsRegion ? Region : null, NeedsText ? Text.Trim() : null);
        IsOpen = false;
    }
}
