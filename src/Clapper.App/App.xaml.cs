using System.Windows;

namespace PatBaumgartner.Clapper.App;

/// <summary>The Clapper desktop application: record, review, export, all on this PC.</summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A crash must never die silently: show the message, keep the project files intact.
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"Clapper ran into a problem:\n\n{args.Exception.Message}\n\nYour projects are safe. Everything is plain files on disk.",
                "Clapper", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        ThemeManager.Start(this);
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
