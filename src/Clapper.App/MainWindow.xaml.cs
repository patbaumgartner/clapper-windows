using System.Windows;
using Microsoft.Win32;

namespace Clapper.App;

/// <summary>
/// The one and only window: projects and takes on the left, record / review / export on the
/// right, status at the bottom. All behavior lives in <see cref="MainViewModel"/>; this file only
/// hosts the file dialog (UI concern) and disposes the view model on close.
/// </summary>
public partial class MainWindow : Window, IDisposable
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
    }

    private void ImportVideo_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import a video as a new take",
            Filter = "Video files|*.mp4;*.mov;*.mkv;*.avi;*.webm|All files|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.ImportVideo(dialog.FileName);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        // Closing mid-recording stops gracefully so the current chunk is not lost.
        Dispose();
        base.OnClosed(e);
    }

    public void Dispose()
    {
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }
}