namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private async Task ApplyDownloadDestinationAsync(CloudDownloadDestination destination)
    {
        _settings = _settings with
        {
            PersistentDownloadDirectory = destination.SetAsDefault
                ? destination.DirectoryPath : _settings.PersistentDownloadDirectory,
            DownloadToDefaultDirectory = destination.UseDefaultForFuture
        };
        var wasLoading = _isLoading;
        try
        {
            _isLoading = true;
            // SaveSettingsAsync reads the controls: sync before saving, or the
            // old toggle silently replaces the user's just-confirmed choice.
            DownloadToDefaultDirectoryToggle.IsChecked = destination.UseDefaultForFuture;
            if (destination.SetAsDefault) DownloadDirectoryText.Text = destination.DirectoryPath;
        }
        finally { _isLoading = wasLoading; }
        await SaveSettingsAsync();
    }
}
