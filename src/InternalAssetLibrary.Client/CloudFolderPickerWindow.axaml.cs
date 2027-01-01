using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed record CloudFolderSelection(Guid? FolderId);

public sealed partial class CloudFolderPickerWindow : Window
{
    private readonly Func<Guid?, string, Task<ApiAssetFolder>>? _createFolderAsync;
    private bool _creating;
    public CloudFolderPickerWindow()
        : this([], null, new HashSet<Guid>())
    {
    }

    public CloudFolderPickerWindow(
        IReadOnlyList<ApiAssetFolder> folders,
        Guid? selectedFolderId,
        IReadOnlySet<Guid> excludedFolderIds,
        Func<Guid?, string, Task<ApiAssetFolder>>? createFolderAsync = null)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(excludedFolderIds);
        InitializeComponent();
        DataContext = this;
        _createFolderAsync = createFolderAsync;
        CreateFolderButton.IsVisible = createFolderAsync is not null;

        Choices.Add(new CloudFolderChoiceViewModel(null, UiLocalization.Text("根目录"), true));
        var availableFolders = folders
            .Where(folder => !excludedFolderIds.Contains(folder.Id))
            .ToArray();
        AddChildren(availableFolders, parentId: null, parentPath: string.Empty, new HashSet<Guid>(), Choices[0]);

        FolderList.SelectedItem = Flatten(Choices).FirstOrDefault(choice => choice.FolderId == selectedFolderId)
                                  ?? Choices[0];
        UiLocalization.Apply(this, UiLocalization.CurrentLanguage);
    }

    public ObservableCollection<CloudFolderChoiceViewModel> Choices { get; } = [];

    private void AddChildren(
        IReadOnlyList<ApiAssetFolder> folders,
        Guid? parentId,
        string parentPath,
        HashSet<Guid> visited, CloudFolderChoiceViewModel parent)
    {
        foreach (var folder in folders
                     .Where(item => item.ParentId == parentId)
                     .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!visited.Add(folder.Id))
            {
                continue;
            }

            var path = string.IsNullOrEmpty(parentPath)
                ? folder.Name
                : $"{parentPath} / {folder.Name}";
            var child = new CloudFolderChoiceViewModel(folder.Id, path, false);
            parent.Children.Add(child);
            AddChildren(folders, folder.Id, path, visited, child);
        }
    }

    private static IEnumerable<CloudFolderChoiceViewModel> Flatten(IEnumerable<CloudFolderChoiceViewModel> nodes) => nodes.SelectMany(node => new[]{node}.Concat(Flatten(node.Children)));
    private void FolderList_OnSelectionChanged(object? sender, SelectionChangedEventArgs eventArgs)
    {
        ConfirmButton.IsEnabled = !_creating && FolderList.SelectedItem is CloudFolderChoiceViewModel;
        SelectedPathText.Text = (FolderList.SelectedItem as CloudFolderChoiceViewModel)?.DisplayPath ?? "请选择目标";
        ToolTip.SetTip(SelectedPathText, SelectedPathText.Text);
    }

    private async void CreateFolder_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        if (_creating || _createFolderAsync is null || FolderList.SelectedItem is not CloudFolderChoiceViewModel parent)
            return;
        var name = await new TextPromptWindow("新建云端文件夹",
            UiLocalization.Format("在“{0}”下新建文件夹。", parent.DisplayPath)).ShowDialog<string?>(this);
        if (name is null) return;
        name = name.Trim();
        if (name.Length == 0)
        {
            StatusText.Text = UiLocalization.Text("文件夹名称不能为空。");
            return;
        }
        _creating = true;
        CreateFolderButton.IsEnabled = ConfirmButton.IsEnabled = FolderList.IsEnabled = false;
        StatusText.Text = string.Empty;
        try
        {
            var folder = await _createFolderAsync(parent.FolderId, name);
            var path = parent.IsRoot ? folder.Name : parent.DisplayPath + " / " + folder.Name;
            var child = new CloudFolderChoiceViewModel(folder.Id, path, false);
            parent.Children.Add(child);
            FolderList.SelectedItem = child;
        }
        catch (Exception exception)
        {
            StatusText.Text = UiLocalization.Format("创建文件夹失败：{0}", ApiErrorLocalization.Message(exception));
        }
        finally
        {
            _creating = false;
            CreateFolderButton.IsEnabled = FolderList.IsEnabled = true;
            ConfirmButton.IsEnabled = FolderList.SelectedItem is CloudFolderChoiceViewModel;
        }
    }

    private void FolderList_OnDoubleTapped(object? sender, TappedEventArgs eventArgs)
    {
        if (FolderList.SelectedItem is CloudFolderChoiceViewModel)
        {
            Confirm_OnClick(sender, new RoutedEventArgs());
        }
    }

    private void Confirm_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        if (!_creating && FolderList.SelectedItem is CloudFolderChoiceViewModel choice)
        {
            Close(new CloudFolderSelection(choice.FolderId));
        }
    }

    private void Cancel_OnClick(object? sender, RoutedEventArgs eventArgs) => Close(null);
}
