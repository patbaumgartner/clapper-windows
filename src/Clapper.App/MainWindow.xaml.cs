using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PatBaumgartner.Clapper.App.ViewModels;
using PatBaumgartner.Clapper.App.Views;
using Microsoft.Win32;

namespace PatBaumgartner.Clapper.App;

/// <summary>
/// The one window. Behavior lives in the view models; this file does what only a window can:
/// dialogs, keyboard, drag and drop, and stepping aside while a recording runs.
/// </summary>
public partial class MainWindow : Window, IShell, IDisposable
{
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _clock;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _reload;
    private RecordingPill? _pill;

    public MainWindow()
    {
        InitializeComponent();
        _main = new MainViewModel(this);
        DataContext = _main;

        Player.Moved += (_, time) =>
        {
            if (_main.Review.MarkCurrent(time) is { } sentence && Player.IsPlaying && _main.Review.ShowsSentences)
            {
                TextList.ScrollIntoView(sentence);
            }
        };

        _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _clock.Tick += (_, _) => _main.Recording.Tick();
        _main.Recording.StateChanged += (_, _) => FollowRecording();

        SourceInitialized += (_, _) => ThemeManager.StyleTitleBar(this);
        Activated += (_, _) =>
        {
            if (IsLoaded && _main.Setup.IsVisible && !_main.IsBusy)
            {
                _main.Setup.Check(); // perhaps it was installed in the meantime
            }
        };
        Loaded += async (_, _) =>
        {
            await _main.StartAsync();
            WatchStore();
            if (!_main.HasProjects)
            {
                FirstProjectBox.Focus();
            }
        };
    }

    // ---------------------------------------------------------------- recording

    private void FollowRecording()
    {
        if (_main.Recording.IsRecording)
        {
            _clock.Start();
            _pill = new RecordingPill { DataContext = _main.Recording };
            _pill.Show();
            WindowState = WindowState.Minimized;
            return;
        }

        _clock.Stop();
        _pill?.Close();
        _pill = null;
        WindowState = WindowState.Normal;
        Activate();
    }

    private void OpenRecord_Click(object sender, RoutedEventArgs e)
    {
        _main.Export.IsOpen = false;
        _main.Recording.IsOpen = true;
        TakeTitleBox.Focus();
    }

    private void OpenExport_Click(object sender, RoutedEventArgs e)
    {
        _main.Recording.IsOpen = false;
        _main.Export.IsOpen = true;
        ProfileList.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void CloseSheets_Click(object sender, RoutedEventArgs e) => CloseSheets();

    private void CloseSheets()
    {
        _main.Recording.IsOpen = false;
        _main.Export.IsOpen = false;
    }

    // ---------------------------------------------------------------- the store on disk

    /// <summary>An agent or the CLI can change the project at any time; the window keeps up on its own.</summary>
    private void WatchStore()
    {
        Directory.CreateDirectory(_main.StoreRoot);
        _reload = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _reload.Tick += (_, _) =>
        {
            _reload.Stop();
            if (Keyboard.FocusedElement is not TextBox)
            {
                _main.RefreshFromDisk();
            }
        };

        _watcher = new FileSystemWatcher(_main.StoreRoot, "*.json") { IncludeSubdirectories = true, EnableRaisingEvents = true };
        _watcher.Changed += Schedule;
        _watcher.Renamed += Schedule;
        _watcher.Deleted += Schedule;

        void Schedule(object sender, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() =>
        {
            _reload.Stop();
            _reload.Start();
        });
    }

    // ---------------------------------------------------------------- keyboard, mouse, drag and drop

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (Player.CancelDrag() || Keyboard.FocusedElement is TextBox { DataContext: SentenceItem })
            {
                return;
            }

            CloseSheets();
            _main.IsNamingProject = false;
            _main.Review.NewEdit.IsOpen = false;
            return;
        }

        var sheetIsOpen = _main.Recording.IsOpen || _main.Export.IsOpen;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!sheetIsOpen && Keyboard.FocusedElement is not TextBox)
            {
                e.Handled = StepThroughChanges(e.Key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            }

            return;
        }

        var typing = Keyboard.FocusedElement is TextBox or Button or CheckBox or ComboBox;
        if (typing || !_main.HasVideo || sheetIsOpen)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Space:
                Player.TogglePlay();
                break;
            case Key.Left:
                Player.Skip(-1);
                break;
            case Key.Right:
                Player.Skip(1);
                break;
            case Key.I:
                Player.MoveSelectedEdge(start: true);
                break;
            case Key.O:
                Player.MoveSelectedEdge(start: false);
                break;
            case Key.F2 when _main.Review is { ShowsSentences: true, SelectedSentences: [var sentence] }:
                _main.Review.StartCorrecting(sentence);
                break;
            case Key.Delete when TextList.IsKeyboardFocusWithin:
                _main.Review.CutSentencesCommand.Execute(null);
                break;
            case Key.Enter or Key.Delete when EditList.IsKeyboardFocusWithin: // elsewhere, Delete could be meant for a take
                _main.Review.DecideSelected(accept: e.Key == Key.Enter);
                FocusSelectedEdit();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private bool StepThroughChanges(Key key, bool shift)
    {
        var command = key switch
        {
            Key.Z when !shift => _main.Review.StepBackCommand,
            Key.Z or Key.Y => _main.Review.StepForwardCommand,
            _ => null,
        };
        if (command?.CanExecute(null) != true)
        {
            return false;
        }

        command.Execute(null);
        return true;
    }

    /// <summary>The list was filled anew, which drops the focus; the arrow keys should go on from the same card.</summary>
    private void FocusSelectedEdit()
    {
        if (_main.Review.Selected is not { } item)
        {
            EditList.Focus();
            return;
        }

        EditList.ScrollIntoView(item);
        EditList.UpdateLayout();
        (EditList.ItemContainerGenerator.ContainerFromItem(item) as UIElement)?.Focus();
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        _main.IsNamingProject = !_main.IsNamingProject;
        ProjectNameBox.Focus();
    }

    private void ProjectName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _main.CreateProjectCommand.CanExecute(null))
        {
            _main.CreateProjectCommand.Execute(null);
        }
    }

    private void CardText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ((UIElement)sender).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); // leaving the box saves it
        }
    }

    private void TextList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _main.Review.SelectedSentences = TextList.SelectedItems.Cast<SentenceItem>().ToList();

    /// <summary>A click goes to the sentence. Selecting several with Shift or Ctrl leaves the playhead alone.</summary>
    private void TextList_Click(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && TextList.SelectedItems is [SentenceItem sentence]
            && e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(TextList, source) is ListBoxItem)
        {
            Player.SeekTo(sentence.Start);
        }
    }

    private void TextList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source and not TextBox
            && ItemsControl.ContainerFromElement(TextList, source) is ListBoxItem { DataContext: SentenceItem { IsCorrecting: false } sentence })
        {
            Player.Pause();
            _main.Review.StartCorrecting(sentence);
            e.Handled = true;
        }
    }

    private void Correction_Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } box)
        {
            // The box takes the focus only once it has been laid out.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                box.Focus();
                box.CaretIndex = box.Text.Length;
            });
        }
    }

    private void Correction_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape && sender is TextBox { DataContext: SentenceItem sentence })
        {
            e.Handled = true;
            var index = TextList.Items.IndexOf(sentence);
            _main.Review.FinishCorrecting(sentence, save: e.Key == Key.Enter);
            TextList.SelectedIndex = index;
            TextList.UpdateLayout();
            (TextList.ItemContainerGenerator.ContainerFromIndex(index) as UIElement)?.Focus(); // the arrow keys go on from here
        }
    }

    /// <summary>Clicking somewhere else keeps what was typed, as everywhere in the app.</summary>
    private void Correction_Left(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: SentenceItem { IsCorrecting: true } sentence })
        {
            _main.Review.FinishCorrecting(sentence, save: true);
        }
    }

    private void StartHere_Click(object sender, RoutedEventArgs e) => Player.StartHere();

    private void EndHere_Click(object sender, RoutedEventArgs e) => Player.EndHere();

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _main.HasProject && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files)
            {
                await _main.ImportAsync(file);
            }
        }
    }

    // ---------------------------------------------------------------- closing

    protected override void OnClosing(CancelEventArgs e)
    {
        Dispose();
        base.OnClosing(e);
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _pill?.Close();
        _main.Dispose();
        GC.SuppressFinalize(this);
    }

    // ---------------------------------------------------------------- IShell

    public bool Confirm(string question, string details, string action) =>
        MessageBox.Show(this, $"{question}\n\n{details}", $"{action}?", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    public string? PickVideo() => Pick("Import a video", "Videos|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.wmv|All files|*.*");

    public string? PickImage() => Pick("Choose a logo", "Images|*.png;*.jpg;*.jpeg|All files|*.*");

    private string? Pick(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public void ShowInFolder(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"");

    public void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another program holds the clipboard right now; pressing the button again works.
        }
    }

    public void OnUi(Action action) => Dispatcher.BeginInvoke(action);
}
