using System.Windows;

namespace Clapper.App;

/// <summary>The Clapper desktop application: record, review, export — all local.</summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A crash must never die silently: show the message, keep the project files intact.
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"Clapper ran into a problem:\n\n{args.Exception.Message}\n\nYour projects are safe — everything is plain files on disk.",
                "Clapper", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
    }
}