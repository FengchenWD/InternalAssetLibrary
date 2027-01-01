using Avalonia;
using Avalonia.Controls;
using InternalAssetLibrary.Client.Controls;

namespace InternalAssetLibrary.Client.Services;

internal static class OperationFeedback
{
    // Completed commands report here once, independently of page refresh text.
    private static readonly AsyncLocal<List<string>?> Captured=new();
    public static void Report(Window owner,string message,ToastSeverity? severity=null)
    {
        if(Captured.Value is { } pending)pending.Add(message);else ToastHost.Show(owner,message,severity);
    }
    // Scope follows this async operation, not unrelated UI commands on the same thread.
    public static async Task<IReadOnlyList<string>> CaptureAsync(Func<Task> action)
    {
        var previous=Captured.Value;var messages=new List<string>();Captured.Value=messages;
        try{await action();return messages;}finally{Captured.Value=previous;}
    }
    static bool initialized,updating;
    public static void Initialize()
    {
        if(initialized)return;initialized=true;
        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((target,_)=>
        {
            if(updating||target.Name is not { } name||!(name.EndsWith("StatusText")||name.EndsWith("SummaryText")||name=="DetailStatus"))return;
            var value=target.Text;
            if(string.IsNullOrWhiteSpace(value)||value.StartsWith("正在")||value.StartsWith("释放")||value.StartsWith("共 ")||value.StartsWith("已选")||value.StartsWith("未选择")||value.StartsWith("已登录"))return;
            if(!new[]{"成功","失败","完成","取消","无权限","没有权限","权限不足","不足","受限","已保存","已删除","已移动","已恢复","已下载","已上传","未重复上传","已创建","已重命名","已将","已索引","无法","未能","已有本地","请输入","密码","错误","异常"}.Any(value.Contains))return;
            if(TopLevel.GetTopLevel(target) is not Window window)return;
            Report(window,value);
            try{updating=true;target.Text="";}finally{updating=false;}
        });
    }
}
