using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PatBaumgartner.Clapper.App.ViewModels;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;

namespace PatBaumgartner.Clapper.App.Views;

/// <summary>
/// Plays the take and, on request, plays it as the finished video: skips what is cut, speeds up,
/// zooms, covers and titles, all from the same render plan the export uses.
/// </summary>
public partial class PlayerView : UserControl
{
    /// <summary>Close enough to a cut to jump over it; also keeps a seek from landing just before it.</summary>
    private const double Epsilon = 0.02;

    private static readonly Brush CoverBrush = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93));

    private MainViewModel? _main;
    private string? _openPath;
    private bool _isPlaying;
    private double _pendingSeek;
    private double _position;

    public PlayerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        TimelineBar.Seek += (_, time) => SeekTo(time);
        TimelineBar.Picked += (_, item) => _main!.Review.Selected = item;
        TimelineBar.Moved += (_, move) => _main!.Review.Move(move.Item, move.Start, move.End);
        Unloaded += (_, _) => Pause();
    }

    private ReviewViewModel Review => _main!.Review;

    private double Duration => _main?.SelectedTake?.DurationSeconds ?? 0;

    private bool ShowsEdits => PreviewSwitch.IsChecked == true;

    private void Attach()
    {
        if (DataContext is not MainViewModel main || main == _main)
        {
            return;
        }

        _main = main;
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedTake))
            {
                Load();
            }
        };
        main.Review.PlanChanged += (_, _) => Refresh();
        main.Review.PropertyChanged += Review_PropertyChanged;
        main.Review.NewEdit.PropertyChanged += (_, _) => Refresh();
        Load();
    }

    private void Review_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Picking a card shows the moment it is about.
        if (e.PropertyName == nameof(ReviewViewModel.Selected) && Review.Selected is { } item && !_isPlaying)
        {
            var middle = item.Kind == EditKind.Chapter ? item.Start : (item.Start + item.Proposal.End) / 2;
            SeekTo(item.Kind is EditKind.Zoom or EditKind.Blur or EditKind.Title ? middle : item.Start);
        }
    }

    // ---------------------------------------------------------------- loading

    private void Load()
    {
        var take = _main?.SelectedTake;
        if (take?.VideoPath == _openPath && _openPath is not null)
        {
            Refresh();
            return;
        }

        Pause();
        Video.Close();
        CameraVideo.Close();
        _openPath = take?.VideoPath;
        _position = 0;
        _pendingSeek = 0;
        Problem.Visibility = Visibility.Collapsed;
        CameraVideo.Visibility = Visibility.Collapsed;
        LayoutStage();
        Refresh();

        if (_openPath is null)
        {
            Video.Source = null;
            CameraVideo.Source = null;
            return;
        }

        Video.Source = new Uri(_openPath);
        Video.Play();
        Video.Pause(); // opens the file and shows the first frame
        if (take?.CameraPath is { } camera)
        {
            CameraVideo.Source = new Uri(camera);
            CameraVideo.Visibility = Visibility.Visible;
            CameraVideo.Play();
            CameraVideo.Pause();
        }
    }

    private void Video_Opened(object sender, RoutedEventArgs e) => SeekTo(_pendingSeek);

    private void Video_Failed(object? sender, ExceptionRoutedEventArgs e)
    {
        Pause();
        Problem.Text = "Windows cannot play this file here. Editing and exporting still work.";
        Problem.Visibility = Visibility.Visible;
    }

    private void Video_Ended(object sender, RoutedEventArgs e) => Pause();

    // ---------------------------------------------------------------- playing

    public void TogglePlay()
    {
        if (_openPath is null)
        {
            return;
        }

        if (_isPlaying)
        {
            Pause();
            return;
        }

        var end = ShowsEdits && Review.Segments.Count > 0 ? Review.Segments[^1].SourceEnd : Duration;
        if (_position >= end - 0.1)
        {
            SeekTo(0);
        }

        _isPlaying = true;
        PlayButton.Content = "\uE769";
        Video.Play();
        CameraVideo.Play();
        CompositionTarget.Rendering += OnFrame;
    }

    private void Pause()
    {
        if (!_isPlaying)
        {
            return;
        }

        _isPlaying = false;
        PlayButton.Content = "\uE768";
        CompositionTarget.Rendering -= OnFrame;
        Video.Pause();
        CameraVideo.Pause();
    }

    public void Skip(double seconds) => SeekTo(_position + seconds);

    private void SeekTo(double time)
    {
        _position = Math.Clamp(time, 0, Math.Max(0, Duration));
        _pendingSeek = _position;
        Video.Position = TimeSpan.FromSeconds(_position);
        CameraVideo.Position = Video.Position;
        Refresh();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        _position = Video.Position.TotalSeconds;
        if (ShowsEdits && Review.Segments.Count > 0 && CurrentSegment() is null)
        {
            // Inside a cut: go on where the picture continues.
            var next = Review.Segments.Where(s => s.SourceStart > _position).Select(s => (double?)s.SourceStart).FirstOrDefault();
            if (next is null)
            {
                Pause();
            }
            else
            {
                SeekTo(next.Value + Epsilon / 2);
            }
        }

        Refresh();
    }

    private RenderSegment? CurrentSegment()
    {
        foreach (var segment in Review.Segments)
        {
            if (_position >= segment.SourceStart - Epsilon && _position < segment.SourceEnd - Epsilon)
            {
                return segment;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>Brings timeline, clock and picture in line with the playhead and the plan.</summary>
    private void Refresh()
    {
        if (_main is null)
        {
            return;
        }

        var draft = Review.NewEdit is { IsOpen: true } edit ? (edit.Start, edit.NeedsEnd ? edit.End : edit.Start) : ((double, double)?)null;
        TimelineBar.Show(Review.Items, Review.Selected, Duration, draft);
        TimelineBar.MoveTo(_position);
        Clock.Text = $"{Format.Clock(_position)} / {Format.Clock(Duration)}";

        var segment = ShowsEdits ? CurrentSegment() : null;
        var speed = segment?.Speed ?? 1;
        if (Math.Abs(Video.SpeedRatio - speed) > 0.001)
        {
            Video.SpeedRatio = speed;
            CameraVideo.SpeedRatio = speed;
        }

        // While the user places a frame, the picture has to stand still in full.
        var zoom = Review.NewEdit.ShowsRegion ? null : segment?.Zoom ?? SelectedRegion(EditKind.Zoom);
        ShowZoom(zoom, speed);
        ShowCovers(segment?.Blurs, SelectedRegion(EditKind.Blur));
        ShowTitle();
    }

    /// <summary>A waiting suggestion is shown too while it is selected and the playhead is on it.</summary>
    private ZoomWindow? SelectedRegion(EditKind kind) =>
        ShowsEdits && Review.Selected is { IsWaiting: true, Proposal: { Region: { } region } proposal }
        && proposal.Kind == kind && _position >= proposal.Start && _position <= proposal.End
            ? new ZoomWindow(region.Clamped(), proposal.Start, proposal.End)
            : null;

    private void ShowZoom(ZoomWindow? zoom, double speed)
    {
        if (zoom is null)
        {
            Picture.RenderTransform = Transform.Identity;
            return;
        }

        var progress = zoom.ProgressAt(_position, speed);
        var scale = 1 + (zoom.Strength - 1) * progress;
        var left = Math.Clamp(0.5 + (zoom.CenterX - 0.5) * progress - 0.5 / scale, 0, 1 - 1 / scale);
        var top = Math.Clamp(0.5 + (zoom.CenterY - 0.5) * progress - 0.5 / scale, 0, 1 - 1 / scale);
        Picture.RenderTransform = new MatrixTransform(scale, 0, 0, scale, -left * scale * Stage.ActualWidth, -top * scale * Stage.ActualHeight);
    }

    private void ShowCovers(IReadOnlyList<EditRegion>? blurs, ZoomWindow? waiting)
    {
        var regions = (blurs ?? []).ToList();
        if (waiting is not null)
        {
            regions.Add(waiting.Region);
        }

        if (regions.Count == 0 && Covers.Children.Count == 0)
        {
            return;
        }

        Covers.Children.Clear();
        foreach (var region in regions)
        {
            var cover = new Rectangle
            {
                Width = region.Width * Stage.ActualWidth,
                Height = region.Height * Stage.ActualHeight,
                Fill = CoverBrush,
            };
            Canvas.SetLeft(cover, region.X * Stage.ActualWidth);
            Canvas.SetTop(cover, region.Y * Stage.ActualHeight);
            Covers.Children.Add(cover);
        }
    }

    private void ShowTitle()
    {
        var title = ShowsEdits ? Review.Titles.FirstOrDefault(t => _position >= t.Start && _position < t.End) : null;
        TitleBox.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        TitleText.Text = title?.Text ?? string.Empty;
    }

    private void View_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutStage();
        if (_main is not null)
        {
            Refresh();
        }
    }

    /// <summary>Gives the stage the exact shape of the video, so regions are simple fractions of it.</summary>
    private void LayoutStage()
    {
        var controls = TimelineBar.Height + TimelineBar.Margin.Top + Transport.ActualHeight + Transport.Margin.Top;
        var available = ActualHeight - controls;
        if (_main?.SelectedTake is not { Width: > 0, Height: > 0 } take || ActualWidth <= 0 || available <= 0)
        {
            return;
        }

        var scale = Math.Min(ActualWidth / take.Width, available / take.Height);
        Stage.Width = take.Width * scale;
        Stage.Height = take.Height * scale;
        Frame.Height = Stage.Height;
        Frame.Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, Stage.Height), 14, 14);

        var bubble = Math.Min(Stage.Width, Stage.Height) * 0.24;
        CameraVideo.Width = bubble;
        CameraVideo.Height = bubble;
        CameraVideo.Margin = new Thickness(0, 0, bubble / 6, bubble / 6);
        CameraVideo.Clip = new EllipseGeometry(new Rect(0, 0, bubble, bubble));
        TitleText.FontSize = Math.Max(10, Stage.Height / 18);
        TitleBox.Margin = new Thickness(0, 0, 0, Stage.Height / 14);
    }

    // ---------------------------------------------------------------- input

    private void TogglePlay_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void Stage_Click(object sender, MouseButtonEventArgs e)
    {
        if (!Review.NewEdit.ShowsRegion)
        {
            TogglePlay();
        }
    }

    private void Preview_Changed(object sender, RoutedEventArgs e) => Refresh();

    private void AddEdit_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        Review.NewEdit.Open(_position, Duration);
    }

    public bool CancelDrag() => TimelineBar.CancelDrag();

    /// <summary>Moves an edge of the selected edit to the playhead: the keyboard's way to drag it.</summary>
    public void MoveSelectedEdge(bool start)
    {
        if (Review.Selected is { IsRejected: false } item)
        {
            var (from, to) = (item.Proposal.Start, item.Proposal.End);
            var isPoint = item.Kind == EditKind.Chapter;
            if (isPoint || (start ? _position < to : _position > from))
            {
                Review.Move(item, start || isPoint ? _position : from, start && !isPoint ? to : _position);
            }
        }
    }

    public void StartHere() => Review.NewEdit.StartHere(_position);

    public void EndHere() => Review.NewEdit.EndHere(_position);
}
