namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>What the view models need from the window around them. Tests put a fake in its place.</summary>
public interface IShell
{
    /// <summary>Asks before something that cannot be undone.</summary>
    bool Confirm(string question, string details, string action);

    /// <summary>Lets the user pick a video; null when they changed their mind.</summary>
    string? PickVideo();

    /// <summary>Lets the user pick an image; null when they changed their mind.</summary>
    string? PickImage();

    /// <summary>Opens the folder of a file with the file selected.</summary>
    void ShowInFolder(string path);

    void CopyText(string text);

    /// <summary>Runs an action on the user interface thread.</summary>
    void OnUi(Action action);
}
