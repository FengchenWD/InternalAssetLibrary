using System.ComponentModel;
namespace InternalAssetLibrary.Client;
public sealed partial class MainWindow
{
    private string? _cloudSelectionResultKey;
    private void CloudSelectionPropertyChanged(object? sender,PropertyChangedEventArgs args)
    {
        if(args.PropertyName=="IsSelected"&&!_isUpdatingCloudSelection)UpdateCloudSelectionState();
    }
}
