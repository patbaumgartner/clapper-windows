using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>Tells the view when a property changed.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Stores a value and announces it, together with the properties that are derived from it.</summary>
    protected bool Set<T>(ref T field, T value, IEnumerable<string>? alsoChanged = null, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        foreach (var name in alsoChanged ?? [])
        {
            OnPropertyChanged(name);
        }

        // WPF asks commands again after mouse and keyboard input only. Voice control and screen
        // readers change values without either, and buttons would stay disabled for them.
        CommandManager.InvalidateRequerySuggested();
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
