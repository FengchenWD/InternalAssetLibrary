using System.Text.RegularExpressions;

namespace InternalAssetLibrary.Client.Services;

public enum ToastSeverity { Information, Success, Warning, Error }

public static class ToastSemantics
{
    public static ToastSeverity Classify(string message)
    {
        // Summary counters are facts, not error keywords: "失败 0 个" is successful.
        var failures = Count(message, @"(?:失败|错误)\s*[:：]?\s*([\d,]+)\s*(?:个|项|份)?");
        var successes = Count(message, @"成功\s*[:：]?\s*([\d,]+)");
        var warnings = Count(message, @"(?:预览警告|警告|取消|重复跳过|跳过)\s*[:：]?\s*([\d,]+)");
        if (failures > 0) return successes > 0 ? ToastSeverity.Warning : ToastSeverity.Error;
        if(message.Contains("；警告："))return ToastSeverity.Warning;
        if(message.Contains("已上传") && new[]{"失败","未完整","不完整"}.Any(message.Contains))return ToastSeverity.Warning;
        var text = Regex.Replace(message, @"(?:失败|错误|预览警告|警告|取消|重复跳过|跳过)\s*[:：]?\s*0\s*(?:个|项|份)?", "");
        if (new[]{"失败","错误","异常","没有权限","无权限","权限不足","受限","无法","未能"}.Any(text.Contains)) return ToastSeverity.Error;
        if (warnings > 0 || new[]{"取消","注意","请先","部分","跳过","警告","未完成","暂未","待清理","待重试","已有本地"}.Any(text.Contains)) return ToastSeverity.Warning;
        return new[]{"成功","完成","已保存","已更新","已移动","已删除","已恢复","已提交","已下载","已上传","已创建","已重命名","已将","已索引"}.Any(text.Contains) ? ToastSeverity.Success : ToastSeverity.Information;
    }
    private static int Count(string message,string pattern) => Regex.Matches(message,pattern)
        .Select(match => int.TryParse(match.Groups[1].Value.Replace(",",""),out var n) ? n : 0).DefaultIfEmpty().Max();
}
