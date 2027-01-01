using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
namespace InternalAssetLibrary.Client.Services;

// Same shell file payload and Copy semantics for the accepted browser cards and search results.
internal static class FileDragService
{
    public static bool PastThreshold(Point start,Point current) => Math.Abs(current.X-start.X)>=4 || Math.Abs(current.Y-start.Y)>=4;
    public static DataTransfer CreateData(IReadOnlyList<IStorageFile> files)
    {
        if(files.Count==0)throw new InvalidOperationException("没有可拖出的文件。");
        var data=new DataTransfer();foreach(var file in files)data.Add(DataTransferItem.CreateFile(file));return data;
    }
    public static async Task<IStorageFile> ResolveAsync(TopLevel owner,string path,CancellationToken token=default)
    {
        if(!File.Exists(path))throw new FileNotFoundException("素材文件不存在或当前不可读取。",path);
        return await owner.StorageProvider.TryGetFileFromPathAsync(new Uri(Path.GetFullPath(path))).WaitAsync(token)
            ?? throw new IOException("无法取得Windows文件拖放对象。");
    }
    public static Task<DragDropEffects> RunAsync(PointerEventArgs pointer,DataTransfer data)=>DragDrop.DoDragDropAsync(pointer,data,DragDropEffects.Copy);
}
