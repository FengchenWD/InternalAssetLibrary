namespace InternalAssetLibrary.Client.Core.LocalAssets;

/// <summary>Automatic folder discovery excludes OS-managed files and linked trees, not ordinary hidden media.</summary>
public static class MediaFileDiscovery
{
    public const FileAttributes ExcludedAttributes = FileAttributes.System | FileAttributes.ReparsePoint;
}
