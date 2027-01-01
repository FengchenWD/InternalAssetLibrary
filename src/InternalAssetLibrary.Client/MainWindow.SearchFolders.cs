using InternalAssetLibrary.Client.Core.LocalAssets;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private IReadOnlyList<AssetSearchFolder>? _cachedSearchFolders;
    private IReadOnlyList<AssetSearchFolder> SearchFoldersAsync() => _cachedSearchFolders ??= BuildSearchFolders();

    private IReadOnlyList<AssetSearchFolder> BuildSearchFolders()
    {
        var choices = new List<AssetSearchFolder> { AssetSearchFolder.All };
        foreach (var root in _catalog.Folders.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root.Path));
            var directories = _catalog.Directories.Where(d => d.FolderId == root.Id).Select(d => d.RelativePath)
                .Concat(_catalog.Assets.Where(a => a.FolderId == root.Id).Select(a => Path.GetDirectoryName(a.RelativePath) ?? ""))
                .Append("").Select(NormalizeSearchDirectory).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
            foreach (var directory in directories)
                choices.Add(new("local:" + root.Id.ToString("N") + ":" + directory,
                    "本地 / " + name + (directory.Length > 0 ? "/" + directory : ""), root.Id, directory));
        }
        if (_currentUser is not null && HasCurrentUserPermission("assets.browse"))
        {
            choices.Add(new("cloud:root", "云端 / 根目录", null, null, true, true));
            var byId = _cloudFolders.ToDictionary(f => f.Id);
            choices.AddRange(_cloudFolders.Select(f => new AssetSearchFolder("cloud:" + f.Id.ToString("N"),
                "云端 / " + BuildCloudFolderRelativePath(f.Id, byId), f.Id, null, Cloud: true))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase));
        }
        return choices;
    }

    private static string NormalizeSearchDirectory(string? path) => string.IsNullOrEmpty(path) || path == "."
        ? "" : path.Replace('\\', '/').Trim('/');

    private LocalAssetCatalog? _searchFolderCatalog;

    private void NotifySearchFoldersChanged(bool cloud)
    {
        if (!cloud)
        {
            if (ReferenceEquals(_searchFolderCatalog, _catalog)) return;
            _searchFolderCatalog = _catalog;
        }
        _cachedSearchFolders = null;
        _assetSearchWindow?.FoldersChanged(cloud);
    }
}
