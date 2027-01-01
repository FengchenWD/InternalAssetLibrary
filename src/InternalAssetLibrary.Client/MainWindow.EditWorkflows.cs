using Avalonia.Interactivity;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Transfers;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private TaskCompletionSource<string?>? _editorWorkflowCompletion;
    private CancellationTokenSource? _editorWorkflowCancellation;
    private TransferExecution? _editorWorkflowTransfer;
    private bool _editorWorkflowExporting;
    private string? _editorWorkflowExportName;
    private Guid? _editorWorkflowUser;
    private Uri? _editorWorkflowServer;

    private ApiAssetCategory ResolveAudioUploadCategory() =>
        !HasCurrentUserPermission("assets.category.bgm") && HasCurrentUserPermission("assets.category.sound-effect")
            ? ApiAssetCategory.SoundEffect : ApiAssetCategory.Bgm;

    private bool CanEditCloudSource(ApiAsset asset) => asset.HasOriginal &&
        asset.Category is ApiAssetCategory.Bgm or ApiAssetCategory.SoundEffect or ApiAssetCategory.Video &&
        _currentUser is not null && (_currentUser.IsAdmin || _currentUser.Id == asset.UploadedBy.Id) &&
        HasCurrentUserPermission("assets.download") && HasCurrentUserPermission("assets.edit-own");

    private bool BeginEditingWorkflow()
    {
        if (_editorWorkflowCancellation is not null) { ShowTransientNotification("已有编辑任务，请先完成或取消。"); return false; }
        ToolbarUploadButton.IsEnabled = false;
        ArrangeCloudToolbar();
        _editorWorkflowCancellation = new CancellationTokenSource();
        _editorWorkflowUser = _currentUser?.Id;
        _editorWorkflowServer = _api?.BaseAddress;
        return true;
    }
    private void EnsureEditingWorkflowAccount()
    {
        _editorWorkflowCancellation!.Token.ThrowIfCancellationRequested();
        if (_currentUser?.Id != _editorWorkflowUser || _api?.BaseAddress != _editorWorkflowServer)
            throw new InvalidOperationException("账号或服务器已改变，本次编辑上传已停止。");
    }
    private void EndEditingWorkflow()
    {
        _editorWorkflowCompletion = null;
        _editorWorkflowExportName = null;
        _editorWorkflowTransfer = null;
        _editorWorkflowCancellation?.Dispose();_editorWorkflowCancellation = null;
        EditorWorkspace.WorkflowSourceLocked = false;
        EditorWorkspace.IsEnabled = true;
        EditorWorkflowToolbar.IsVisible = false;
        EditorWorkflowText.Text = "";
        ToolbarUploadButton.IsEnabled = true;
        ArrangeCloudToolbar();
    }
    private void CancelEditingWorkflow()
    {
        _editorWorkflowCancellation?.Cancel();
        _editorWorkflowTransfer?.Control.Cancel();
        _editorWorkflowCompletion?.TrySetResult(null);
    }
    private void CancelEditorWorkflow_OnClick(object? sender, RoutedEventArgs args) => CancelEditingWorkflow();

    private async Task<string?> RunEditorStepAsync(string source, string displayName, string context, string? exportName=null)
    {
        EnsureEditingWorkflowAccount();
        _editorWorkflowExportName = exportName ?? Path.GetFileName(source);
        NavigateTo("editor");
        EditorWorkspace.IsEnabled = false;
        EditorWorkspace.WorkflowSourceLocked = true;
        EditorWorkspace.SetWorkflowSourceInfo(displayName, context);
        EditorWorkflowText.Text = "正在加载…";
        EditorWorkflowToolbar.IsVisible = true;
        ConfirmEditorWorkflowButton.IsEnabled = false;
        if (!await EditorWorkspace.OpenForWorkspaceAsync(source, TimeSpan.Zero))
        {
            if (EditorWorkspace.LastOpenCancelled) throw new OperationCanceledException("已取消更换编辑源。");
            throw new InvalidDataException("无法加载编辑源，未上传原文件。");
        }
        EnsureEditingWorkflowAccount();
        EditorWorkspace.IsEnabled = true;
        EditorWorkspace.WorkflowSourceLocked = true;
        EditorWorkspace.SetWorkflowSourceInfo(displayName, context);
        EditorWorkflowText.Text = "";
        EditorWorkflowToolbar.IsVisible = true;
        ConfirmEditorWorkflowButton.IsEnabled = true;
        _editorWorkflowCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return await _editorWorkflowCompletion.Task; }
        finally { _editorWorkflowCompletion = null; }
    }
    private async void ConfirmEditorWorkflow_OnClick(object? sender, RoutedEventArgs args)
    {
        if (_editorWorkflowCompletion is not { } completion || _editorWorkflowExporting) return;
        _editorWorkflowExporting = true;ConfirmEditorWorkflowButton.IsEnabled = false;EditorWorkspace.IsEnabled = false;
        try
        {
            EnsureEditingWorkflowAccount();
            EditorWorkflowText.Text = "正在导出并验证编辑结果…";
            var output = await EditorWorkspace.ExportWorkingCopyAsync(
                WorkflowExportFiles.CreateDirectory(Path.Combine(AppPaths.EditorDirectory,"workflows"),_editorWorkflowExportName!), _editorWorkflowCancellation!.Token,_editorWorkflowExportName);
            EnsureEditingWorkflowAccount();
            completion.TrySetResult(output);
        }
        catch (OperationCanceledException) { completion.TrySetResult(null); }
        catch (Exception error) { EditorWorkflowText.Text = "导出失败，未上传：" + UserMessage(error) + "；可重试或取消。"; }
        finally { _editorWorkflowExporting = false;ConfirmEditorWorkflowButton.IsEnabled = !completion.Task.IsCompleted;if (!completion.Task.IsCompleted) EditorWorkspace.IsEnabled = true; }
    }

    private async Task<TransferResult> AwaitTransferAttemptAsync(TransferExecution job)
    {
        // The normal durable queue intentionally waits for manual retry on failure.
        // A sequential edit session must report that attempt and move on, leaving
        // the failed task available in Transfers rather than silently retrying it.
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed() { if (job.Control.State == TransferTaskState.Failed) failed.TrySetResult(job.Control.Error ?? "传输失败"); }
        job.Control.Changed += Changed;
        try
        {
            Changed();
            if (await Task.WhenAny(job.Work, failed.Task) == job.Work) return await job.Work;
            if (job.Record.Upload && job.Record.Asset is { HasOriginal: true } committed)
                return new TransferResult(Asset: committed, PreviewWarning: true);
            if (_editorWorkflowCancellation?.IsCancellationRequested == true) throw new OperationCanceledException();
            throw new IOException((await failed.Task) + "；任务已保留在传输列表，需手动重试。");
        }
        finally { job.Control.Changed -= Changed; }
    }

    private async Task<CloudMediaBatchUploadResult> RunEditedUploadBatchAsync(
        IReadOnlyList<string> paths, UploadBatchOptions options, Guid? folder,
        IReadOnlyDictionary<string, Guid?>? targets)
    {
        if (!BeginEditingWorkflow()) return new(0, 0, 0, 0, paths.Count);
        var succeeded = 0;var skipped = 0;var failed = 0;var warnings = 0;var cancelled = 0;
        try
        {
            for (var i = 0; i < paths.Count; i++)
            {
                if (_editorWorkflowCancellation!.IsCancellationRequested) { cancelled += paths.Count - i;break; }
                try
                {
                    EnsureEditingWorkflowAccount();
                    if (!HasCurrentUserPermission("assets.upload")) throw new InvalidOperationException("当前账号没有上传权限。");
                    var path = paths[i];
                    if (!MediaExtensionClassifier.TryClassify(path, out var kind)) throw new InvalidDataException("不支持的文件类型。");
                    var uploadPath = path;
                    if (kind is LocalMediaType.Audio or LocalMediaType.Video)
                    {
                        uploadPath = await RunEditorStepAsync(path, Path.GetFileName(path), $"上传前编辑 · {i+1}/{paths.Count}");
                        if (uploadPath is null) { cancelled += paths.Count-i;break; }
                    }
                    EnsureEditingWorkflowAccount();
                    var category = kind switch { LocalMediaType.Audio => ResolveAudioUploadCategory(), LocalMediaType.Video => ApiAssetCategory.Video, _ => ApiAssetCategory.Image };
                    var target = targets is not null && targets.TryGetValue(path, out var selected) ? selected : folder;
                    ConfirmEditorWorkflowButton.IsEnabled = false;
                    EditorWorkflowText.Text = $"正在上传 {i+1}/{paths.Count} · {Path.GetFileName(path)}";
                    _editorWorkflowTransfer = QueueUpload(uploadPath, category, options.Notes, options.Tags, target);
                    var result = await AwaitTransferAttemptAsync(_editorWorkflowTransfer);
                    if (result.Duplicate) skipped++; else succeeded++;
                    if (result.PreviewWarning) warnings++;
                    if (uploadPath!=path && result.Asset is { HasOriginal:true } committed) await CleanupWorkflowExportAsync(uploadPath,committed);
                }
                catch (OperationCanceledException) { cancelled += paths.Count-i;break; }
                catch (Exception error) { failed++;EditorWorkflowText.Text = $"第 {i+1} 项失败，原文件未改动：{UserMessage(error)}"; }
                finally { _editorWorkflowTransfer = null; }
            }
        }
        finally { EndEditingWorkflow(); }
        var summary = $"编辑上传结果：成功 {succeeded}，重复 {skipped}，失败 {failed}，取消 {cancelled}；预览警告 {warnings}。原始文件未覆盖。";
        CloudSummaryText.Text = summary;
        await new MessageDialogWindow("编辑上传结果", summary).ShowDialog(this);
        return new(succeeded, skipped, failed, warnings, cancelled);
    }

    private async Task EditCloudSourceWorkflowAsync(CloudAssetCardViewModel card)
    {
        var source = card.Asset;
        if (!CanEditCloudSource(source) || _api is null || !BeginEditingWorkflow()) return;
        try
        {
            var local = await EnsureCloudAssetDownloadedAsync(source, cancellationToken: _editorWorkflowCancellation!.Token);
            if (local is null) return;
            var output = await RunEditorStepAsync(local, source.Name, $"云端素材 · 原版本 v{source.Version}",source.OriginalFileName);
            if (output is null) return;
            EnsureEditingWorkflowAccount();
            var current = await _api.GetAssetAsync(source.Id, _editorWorkflowCancellation.Token);
            if (!CanEditCloudSource(current) || current.CurrentVersionId != source.CurrentVersionId)
                throw new InvalidOperationException("云端版本或权限已变化，未替换。请刷新后重新编辑。");
            EditorWorkflowText.Text = "导出完成 · 等待确认替换云端版本；本地导出保留";
            var accepted = await new MessageDialogWindow("替换云端原文件",
                $"素材：{source.Name}\n当前版本：{source.Version}\n编辑输出：{Path.GetFileName(output)}\n将上传并验证新文件，成功后提交新版本。素材身份不变，旧原件按服务器版本保留期限保存；若云端版本已变化，本次提交会被拒绝。失败不会先删除原文件。",
                "替换云端原文件", "取消").ShowDialog<bool?>(this);
            if (accepted != true) return;
            EnsureEditingWorkflowAccount();
            current = await _api.GetAssetAsync(source.Id, _editorWorkflowCancellation.Token);
            if (!CanEditCloudSource(current) || current.CurrentVersionId != source.CurrentVersionId)
                throw new InvalidOperationException("确认期间云端版本或权限已变化，未替换。");
            EditorWorkflowText.Text = "正在上传并提交云端新版本…";
            _editorWorkflowTransfer = QueueReplacement(output, current);
            var result = await AwaitTransferAttemptAsync(_editorWorkflowTransfer);
            EnsureEditingWorkflowAccount();
            if (result.Asset is null) throw new InvalidDataException("未收到已提交版本信息，请刷新核对，勿重复提交。");
            await CleanupWorkflowExportAsync(output,result.Asset);
            await RefreshCloudAssetsAsync();
            ShowTransientNotification("云端新版本已提交；旧原件按服务器版本保留期限保存。");
        }
        catch (OperationCanceledException) { ShowTransientNotification("已取消云端编辑；若提交响应中断，请刷新核对版本。"); }
        catch (Exception error)
        {
            await new MessageDialogWindow("云端编辑未确认完成", UserMessage(error)+"\n不会先删除云端原文件。若网络在提交响应阶段中断，请刷新核对版本后再操作。").ShowDialog(this);
        }
        finally { EndEditingWorkflow(); }
    }
    private async Task CleanupWorkflowExportAsync(string output,ApiAsset uploaded)
    {
        try
        {
            var current=await _api!.GetAssetAsync(uploaded.Id);
            if(!current.HasOriginal||current.CurrentVersionId!=uploaded.CurrentVersionId||current.ContentHash!=uploaded.ContentHash)
                throw new IOException("提交后的云端版本尚未确认；本地导出保留。");
            if(!WorkflowExportFiles.TryCleanup(Path.Combine(AppPaths.EditorDirectory,"workflows"),output))
                ShowTransientNotification("上传成功；本地临时文件清理未完成，请查看诊断记录。");
        }
        catch(Exception error)
        {
            ClientDiagnostics.WriteException("workflow-export-confirm-cleanup",error,isFatal:false);
            ShowTransientNotification("上传已提交；暂未清理本地导出文件，请刷新核对。");
        }
    }
}
