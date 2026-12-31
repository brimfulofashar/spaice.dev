using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace spaice.dev.App.Frame;

/// <summary>Lets the user choose a folder in the system's own window for it.</summary>
public static class FolderPicker
{
    /// <summary>Asks for a folder after a click; null when none was chosen.</summary>
    public static async Task<string?> Ask(RoutedEventArgs click, string title)
    {
        if (click.Source is not Control c || TopLevel.GetTopLevel(c) is not { } top) return null;
        var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked is [var folder, ..] ? folder.TryGetLocalPath() : null;
    }
}
