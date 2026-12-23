using Windows.Storage;
using Windows.System;

namespace MediaMatch.App.Services;

internal static class FileExplorerService
{
    internal static async Task<bool> RevealAsync(string path)
    {
        var item = await StorageFile.GetFileFromPathAsync(path);
        var folder = await item.GetParentAsync();
        if (folder is null)
            return false;

        var options = new FolderLauncherOptions();
        options.ItemsToSelect.Add(item);
        return await Launcher.LaunchFolderAsync(folder, options);
    }
}
