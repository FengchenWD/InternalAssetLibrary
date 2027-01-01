using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace InternalAssetLibrary.Client.ViewModels;

// Publish a directory as one change instead of rebuilding layout/selection once per file.
public sealed class AssetCardCollection<T> : ObservableCollection<T>
{
    public bool ReplaceWith(IReadOnlyList<T> items)
    {
        if (this.SequenceEqual(items)) return false;
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        return true;
    }
}
