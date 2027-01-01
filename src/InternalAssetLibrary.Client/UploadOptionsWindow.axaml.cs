using Avalonia.Controls;
using Avalonia.Interactivity;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Tags;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed record UploadBatchOptions(ApiAssetCategory AudioCategory, string? Notes, IReadOnlyList<string> Tags, Guid? TargetFolderId = null, bool EditBeforeUpload = false);

public sealed partial class UploadOptionsWindow : Window
{
    private readonly List<string> _availableTags = [];
    private readonly List<string> _selectedTags = [];
    private Func<string, Task<string>>? _createTagAsync;
    private IReadOnlyList<ApiAssetFolder> _folders = [];
    private Guid? _targetFolderId;
    private Func<Guid?, string, Task<ApiAssetFolder>>? _createFolderAsync;

    public UploadOptionsWindow()
    {
        InitializeComponent();
        Services.UiLocalization.Apply(this, Services.UiLocalization.CurrentLanguage);
    }

    public UploadOptionsWindow(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<string>? initialTags = null,
        IReadOnlyList<string>? availableTags = null,
        Func<string, Task<string>>? createTagAsync = null,
        IReadOnlyList<ApiAssetFolder>? folders = null, Guid? initialFolderId = null,
        Func<Guid?, string, Task<ApiAssetFolder>>? createFolderAsync = null,
        IReadOnlyList<string>? folderPaths = null, int skipped = 0)
        : this()
    {
        _folders = folders ?? [];
        _targetFolderId = initialFolderId;
        _createFolderAsync = createFolderAsync;
        TargetFolderText.Text = FolderPath(initialFolderId);
        EditBeforeUploadToggle.IsEnabled = filePaths.Any(path => MediaExtensionClassifier.TryClassify(path, out var type) && type is LocalMediaType.Audio or LocalMediaType.Video);
        var summary = UiLocalization.Format("{0:N0} 个文件", filePaths.Count);
        if (folderPaths is { Count: > 0 })
        {
            FolderPreview.IsVisible = true;
            FolderPreview.Header = UiLocalization.Format("文件夹结构 · {0:N0} 个目录", folderPaths.Count);
            FolderPreviewText.Text = string.Join(Environment.NewLine, folderPaths.Take(12)) +
                (folderPaths.Count > 12 ? Environment.NewLine + "…" : "");
        }
        if (skipped > 0) summary += " · " + UiLocalization.Format("跳过 {0:N0} 个不支持的文件", skipped);
        FileSummaryText.Text = summary;
        Opened += async (_, _) =>
        {
            try
            {
                var bytes = await Task.Run(() => filePaths.Sum(path => new FileInfo(path).Length));
                FileSummaryText.Text = summary + " · " + ViewModels.CloudAssetCardViewModel.FormatSize(bytes);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 不可访问的文件仍由上传流程逐项处理。
            }
        };
        _selectedTags.AddRange(TagRules.NormalizeLibrary(initialTags));
        _availableTags.AddRange(TagRules.NormalizeLibrary(
            (availableTags ?? []).Concat(_selectedTags)));
        _createTagAsync = createTagAsync;
        UpdateTagSelectionText();
        if (initialTags is not null)
        {
            TagsLabel.Text = UiLocalization.Text("本地标签（随素材上传）");
        }
    }

    private async void SelectTags_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        var picker = new TagPickerWindow(
            UiLocalization.Text("选择上传标签"),
            UiLocalization.Text(""),
            _availableTags,
            _selectedTags,
            _createTagAsync);
        var result = await picker.ShowDialog<TagPickerResult?>(this);
        if (result is null)
        {
            return;
        }

        _selectedTags.Clear();
        _selectedTags.AddRange(result.Tags);
        foreach (var tag in result.Tags)
        {
            if (!_availableTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                _availableTags.Add(tag);
            }
        }

        UpdateTagSelectionText();
    }

    private void Confirm_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        string[] tags;
        try
        {
            tags = TagRules.NormalizeSelection(_selectedTags);
        }
        catch (ArgumentException exception)
        {
            StatusText.Text = exception.Message;
            return;
        }

        Close(new UploadBatchOptions(
            ApiAssetCategory.Bgm, // Wire compatibility: UI groups both legacy audio categories as 音频.
            string.IsNullOrWhiteSpace(NotesBox.Text) ? null : NotesBox.Text.Trim(),
            tags, _targetFolderId, EditBeforeUploadToggle.IsChecked == true));
    }

    private async void SelectFolder_OnClick(object? sender, RoutedEventArgs args)
    {
        var selected = await new CloudFolderPickerWindow(_folders, _targetFolderId, new HashSet<Guid>(),
            _createFolderAsync is null ? null : CreateFolderForUploadAsync).ShowDialog<CloudFolderSelection?>(this);
        if (selected is null) return;
        _targetFolderId = selected.FolderId;
        TargetFolderText.Text = FolderPath(_targetFolderId);
    }
    private async Task<ApiAssetFolder> CreateFolderForUploadAsync(Guid? parentId, string name)
    {
        var created = await _createFolderAsync!(parentId, name);
        _folders = _folders.Where(folder => folder.Id != created.Id).Append(created).ToArray();
        return created;
    }
    private string FolderPath(Guid? id)
    {
        var names = new List<string>();var visited = new HashSet<Guid>();
        while (id is { } key && visited.Add(key))
        {
            var folder = _folders.FirstOrDefault(item => item.Id == key);
            if (folder is null) break;
            names.Insert(0, folder.Name);id = folder.ParentId;
        }
        return UiLocalization.Text("根目录") + (names.Count == 0 ? "" : " / " + string.Join(" / ", names));
    }

    private void UpdateTagSelectionText()
    {
        TagSelectionText.Text = _selectedTags.Count == 0
            ? UiLocalization.Text("选择已有标签")
            : _selectedTags.Count <= 3
                ? string.Join("  ·  ", _selectedTags)
                : UiLocalization.Format("已选 {0:N0} 个标签", _selectedTags.Count);
    }

    private void Cancel_OnClick(object? sender, RoutedEventArgs eventArgs) => Close(null);
}
