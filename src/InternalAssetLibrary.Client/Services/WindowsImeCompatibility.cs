using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace InternalAssetLibrary.Client.Services;

internal static class WindowsImeCompatibility
{
    private static IDisposable? _focusRegistration;
    private sealed class SearchState { public int Generation; }
    private static readonly ConditionalWeakTable<TextBox,SearchState> Searches=new();
    public static void Initialize() => _focusRegistration ??= InputElement.GotFocusEvent.AddClassHandler<TextBox>(
        static (box, _) => InputMethod.SetIsInputMethodEnabled(box,true), RoutingStrategies.Bubble,handledEventsToo:true);
    // The platform owns composition/candidate/Enter. Do not synthesize input-language changes.
    public static bool IsComposing(TextBox box) => box.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));
    public static void DeferSearch(TextBox box,Action apply)
    {
        var state=Searches.GetValue(box,_=>new SearchState());var generation=++state.Generation;
        _ = ApplyAfterCommitAsync();
        async Task ApplyAfterCommitAsync()
        {
            try
            {
                await Task.Delay(180);
                while(state.Generation==generation && IsComposing(box)) await Task.Delay(50);
                if(state.Generation==generation && box.GetVisualRoot() is not null) apply();
            }
            catch(Exception error) { ClientDiagnostics.WriteException("search-composition",error,isFatal:false); }
        }
    }
}