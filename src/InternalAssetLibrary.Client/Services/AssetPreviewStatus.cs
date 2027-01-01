using Avalonia.Threading;
using InternalAssetLibrary.Client.Core.LocalAssets;

namespace InternalAssetLibrary.Client.Services;

internal enum PreviewCondition { Ready, Loading, Failed, Missing }
internal sealed record PreviewAttempt(string Key, string Revision, long Sequence, PreviewCondition Previous);

// Session-only preview capability, separate from the persisted file availability/index.
internal static class AssetPreviewStatus
{
    private sealed record Entry(string Revision, long Sequence, PreviewCondition State, PreviewCondition Previous);
    private static readonly Dictionary<string, Entry> Entries = [];
    private static readonly object Gate = new();
    private static long _sequence;
    public static event Action<string>? Changed;
    public static string Revision(LocalAsset asset) => $"{asset.SizeBytes}:{asset.LastWriteTimeUtc.UtcTicks}";
    public static string Label(string key, string revision, string fallback)
    {
        lock (Gate)
            return Entries.TryGetValue(key, out var e) && e.Revision == revision
                ? e.State switch { PreviewCondition.Loading => "加载中", PreviewCondition.Failed => "预览失败", PreviewCondition.Missing => "文件丢失", _ => fallback }
                : fallback;
    }
    public static PreviewAttempt Begin(string key, string revision)
    {
        PreviewAttempt attempt;
        lock (Gate)
        {
            var prior = Entries.TryGetValue(key, out var e) && e.Revision == revision
                ? e.State == PreviewCondition.Loading ? e.Previous : e.State : PreviewCondition.Ready;
            attempt = new(key, revision, ++_sequence, prior);
            Entries[key] = new(revision, attempt.Sequence, PreviewCondition.Loading, prior);
        }
        Notify(key); return attempt;
    }
    public static void Complete(PreviewAttempt attempt, PreviewCondition state)
    {
        lock (Gate)
        {
            if (!Entries.TryGetValue(attempt.Key, out var e) || e.Sequence != attempt.Sequence || e.Revision != attempt.Revision) return;
            if (e.State == state) return;
            if (state == PreviewCondition.Ready) Entries.Remove(attempt.Key);
            else Entries[attempt.Key] = e with { State = state };
        }
        Notify(attempt.Key);
    }
    public static void Cancel(PreviewAttempt attempt)
    {
        lock (Gate)
            if (!Entries.TryGetValue(attempt.Key, out var e) || e.Sequence != attempt.Sequence || e.State != PreviewCondition.Loading) return;
        Complete(attempt, attempt.Previous);
    }
    public static void Fail(PreviewAttempt attempt, string path)
    {
        var condition = PreviewCondition.Failed;
        try { _ = File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { condition = PreviewCondition.Missing; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        Complete(attempt, condition);
    }
    private static void Notify(string key)
    {
        if (Dispatcher.UIThread.CheckAccess()) Changed?.Invoke(key);
        else Dispatcher.UIThread.Post(() => Changed?.Invoke(key));
    }
}
