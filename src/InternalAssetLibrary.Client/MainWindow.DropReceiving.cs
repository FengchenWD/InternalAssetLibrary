using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private bool CanCreateCloudFolder() => _currentUser is not null &&
        (HasCurrentUserPermission("assets.upload") || HasCurrentUserPermission("assets.edit-own"));

    private void LocalBrowser_OnDragOver(object? sender,DragEventArgs e) =>
        LocalDropOver((Control)sender!,e,SelectedLocalFileImportTarget());
    private void LocalBrowser_OnDrop(object? sender,DragEventArgs e) =>
        ReceiveLocalDrop((Control)sender!,e,SelectedLocalFileImportTarget());
    private void CloudBrowser_OnDragOver(object? sender,DragEventArgs e) =>
        CloudDropOver((Control)sender!,e,_selectedCloudFolderId);
    private void CloudBrowser_OnDrop(object? sender,DragEventArgs e) =>
        ReceiveCloudDrop((Control)sender!,e,_selectedCloudFolderId);

    private void BrowserDrop_OnDragLeave(object? sender,DragEventArgs e)
    {
        if (sender == CloudContentsGrid) CloudDropOverlay.IsVisible = false;
        if(sender is Control control)control.Classes.Set("dragActive",false);
        // Child-to-child movement can raise Leave; the next Over restores the hint.
        if(sender is Control c && c.IsPointerOver)return;
        if(sender==LocalDropSurface)LocalSummaryText.Text="";
        if(sender==CloudContentsGrid)RestoreSharedSummary();
    }

    private void LocalDropOver(Control control,DragEventArgs e,LocalFolderNodeViewModel? target,bool foldersOnly=false)
    {
        var external=ContainsFileTransfer(e)&&!HasActiveCloudAssetDrag()&&!HasActiveLocalAssetDrag();
        var allowed=external&&(foldersOnly||target is null||CanImportIntoLocalFolder(target));
        control.Classes.Set("dragActive",allowed);e.DragEffects=allowed?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
        if(allowed)LocalSummaryText.Text=foldersOnly||target is null
            ? "释放后连接文件夹索引；素材文件需先选择具体目标目录"
            : $"释放后复制文件到 {target.NavigationPath}（不覆盖）；文件夹请拖到网格空白连接";
    }

    private void ReceiveLocalDrop(Control control,DragEventArgs e,LocalFolderNodeViewModel? target,bool foldersOnly=false,bool isNode=false)
    {
        control.Classes.Set("dragActive",false);e.Handled=true;e.DragEffects=DragDropEffects.None;
        if(HasActiveCloudAssetDrag()||HasActiveLocalAssetDrag()){
            OperationFeedback.Report(this,"内部素材请拖到明确的文件夹节点；未移动或复制。");return;
        }
        // Native transfer is read while Drop is alive; only arrays cross await/Post.
        var snapshot=SnapshotDroppedPaths(e);
        if(snapshot.Folders.Length>0){
            if(isNode||snapshot.Files.Length>0){OperationFeedback.Report(this,"请将文件夹单独拖到素材网格空白处连接索引，不嵌入已有目录。");return;}
            e.DragEffects=DragDropEffects.Copy;LocalSummaryText.Text="正在连接拖入的文件夹索引…";
            QueueLocalFolderDrop(null,snapshot.Folders);return;
        }
        if(foldersOnly){OperationFeedback.Report(this,"这里只连接文件夹；素材文件请拖到素材网格或具体目录。");return;}
        if(target is null||!CanImportIntoLocalFolder(target)){OperationFeedback.Report(this,"请先选择可用的本地目标目录，再拖入素材文件。未复制文件。");return;}
        if(!snapshot.Files.Any(path=>InternalAssetLibrary.Client.Core.LocalAssets.MediaExtensionClassifier.TryClassify(path,out _))){
            OperationFeedback.Report(this,"无法接收拖入内容：没有可读取的受支持素材文件，请使用选择文件入口。");return;
        }
        e.DragEffects=DragDropEffects.Copy;LocalSummaryText.Text=$"正在接收文件并复制到 {target.NavigationPath}…";
        QueueLocalFileDrop(target,snapshot.Files);
    }

    private void CloudDropOver(Control control,DragEventArgs e,Guid? folder)
    {
        var external=ContainsFileTransfer(e)&&!HasActiveCloudAssetDrag();
        var allowed=external&&_currentUser is not null&&HasCurrentUserPermission("assets.upload");
        control.Classes.Set("dragActive",allowed);e.DragEffects=allowed?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
        if (control == CloudContentsGrid)
        {
            CloudDropOverlay.IsVisible = allowed;
            if (allowed) UiLocalization.SetText(CloudDropLabel, "上传到 {0}", BuildCloudFolderBreadcrumb(folder));
        }
        if(external)CloudSummaryText.Text=allowed?$"释放后确认上传到 {BuildCloudFolderBreadcrumb(folder)}":"释放后检查权限；当前账号没有上传权限";
    }

    private void ReceiveCloudDrop(Control control,DragEventArgs e,Guid? folder)
    {
        CloudDropOverlay.IsVisible = false;
        control.Classes.Set("dragActive",false);e.Handled=true;e.DragEffects=DragDropEffects.None;
        if(_currentUser is null||!HasCurrentUserPermission("assets.upload")){OperationFeedback.Report(this,"权限不足：当前账号不能上传素材。");return;}
        if(HasActiveCloudAssetDrag()){
            OperationFeedback.Report(this,"内部云端素材请拖到文件夹节点移动，不重复上传同一素材。");return;
        }
        var snapshot=SnapshotDroppedPaths(e);var paths=snapshot.Files.Where(IsSupportedCloudUploadPath).ToArray();
        if(paths.Length==0&&snapshot.Folders.Length==0){OperationFeedback.Report(this,"无法接收拖入内容：没有可读取的素材或.cube文件。");return;}
        e.DragEffects=DragDropEffects.Copy;CloudSummaryText.Text=$"正在准备上传确认：{BuildCloudFolderBreadcrumb(folder)}…";
        if(snapshot.Files.Length!=paths.Length)OperationFeedback.Report(this,$"已跳过 {snapshot.Files.Length-paths.Length} 个不支持文件；其余文件仍需确认上传。");
        Dispatcher.UIThread.Post(()=>_ = snapshot.Folders.Length>0
            ? PrepareCloudFolderUploadSafelyAsync(snapshot.Folders,paths,folder)
            : PrepareDroppedCloudUploadSafelyAsync(paths,folder),DispatcherPriority.Background);
    }

    private async Task CompleteCloudMutationAsync(Func<Task> commit,Func<Task> refresh,string success,string failure)
    {
        try{await commit();}
        catch(Exception error){OperationFeedback.Report(this,$"{failure}：{UserMessage(error)}",ToastSeverity.Error);return;}
        try{
            var refreshMessages=await OperationFeedback.CaptureAsync(refresh);
            var warning=refreshMessages.FirstOrDefault(message=>ToastSemantics.Classify(message) is ToastSeverity.Error or ToastSeverity.Warning);
            OperationFeedback.Report(this,warning is null?success:$"{success}；警告：{warning}",warning is null?ToastSeverity.Success:ToastSeverity.Warning);
        }
        catch(Exception error){OperationFeedback.Report(this,$"{success}；警告：界面刷新未完成，请刷新核对。{UserMessage(error)}",ToastSeverity.Warning);}
    }
}
