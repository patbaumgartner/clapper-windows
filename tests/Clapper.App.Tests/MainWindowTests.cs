using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PatBaumgartner.Clapper.App.Controls;
using PatBaumgartner.Clapper.App.ViewModels;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.App.Tests;

/// <summary>Opens the real window, outside of the screen, and does with it what a user does.</summary>
public sealed class MainWindowTests
{
    private static readonly string[] Themes = ["Light", "Styles"];

    [Fact]
    public void A_double_click_opens_a_sentence_for_correcting_and_enter_saves_it()
    {
        var root = Directory.CreateTempSubdirectory("clapper-window-").FullName;
        var before = Environment.GetEnvironmentVariable("CLAPPER_ROOT");
        Environment.SetEnvironmentVariable("CLAPPER_ROOT", root);
        try
        {
            var store = new ProjectStore(root);
            var project = store.CreateProject("Lecture");
            var take = store.CreateTake(project.Id, "Week 1");
            (take.DurationSeconds, take.HasAudio, take.VideoFile) = (20, true, "video.mp4");
            File.WriteAllText(Path.Combine(store.TakeDirectory(project.Id, take.Id), "video.mp4"), string.Empty);
            store.SaveTake(project.Id, take);
            store.SaveTranscript(project.Id, take.Id, new Transcript
            {
                Language = "de",
                Words = "Wir lernen scram. Das ist gut.".Split(' ').Select((w, i) => new TranscriptWord { Start = i, End = i + 0.8, Text = w }).ToList(),
            });

            InWindow(window =>
            {
                var main = (MainViewModel)window.DataContext;
                main.SelectTake(project.Id, take.Id);
                main.Review.ShowsText = true;
                Settle();

                var list = (ListBox)window.FindName("TextList");
                var text = Inside<SpokenText>(list).First();
                list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Control.MouseDoubleClickEvent,
                    Source = text.Inlines.FirstInline, // what the mouse is really over
                });
                Settle();

                var box = Assert.Single(Inside<TextBox>(list), b => b.IsVisible);
                Assert.Equal("Wir lernen scram.", box.Text);
                Assert.False(text.IsVisible);

                box.Text = "Wir lernen Scrum.";
                box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Settle();
                Assert.Equal("Wir lernen Scrum.", main.Review.SpokenSentences[0].Sentence.Text);
                Assert.DoesNotContain(Inside<TextBox>(list), b => b.IsVisible);

                main.Review.ListenAgainCommand.Execute(null);
                Settle();
                var languages = Inside<ComboBox>(window).Single(c => c.IsVisible && c.ItemsSource == main.Review.Languages);
                Assert.Contains(Inside<TextBlock>(languages), t => t.Text == main.Review.Languages.Single(l => l.Code == main.Review.SpokenLanguage).Name);
            });
            Assert.Equal("Scrum.", store.LoadTranscript(project.Id, take.Id)!.Words[2].Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAPPER_ROOT", before);
            Directory.Delete(root, recursive: true);
        }
    }

    private static void InWindow(Action<MainWindow> use)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Only the styles: the real App would open a window of its own as soon as messages are handled.
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                foreach (var theme in Themes)
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/Clapper.App;component/Themes/{theme}.xaml") });
                }

                using var window = new MainWindow { Left = -10_000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
                window.Show();
                Settle();
                use(window);
                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA); // WPF needs it
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the window hangs");
        Assert.True(failure is null, failure?.ToString());
    }

    /// <summary>Lets everything happen that is waiting: layout, bindings, focus.</summary>
    private static void Settle()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static IEnumerable<T> Inside<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var deeper in Inside<T>(child))
            {
                yield return deeper;
            }
        }
    }
}
