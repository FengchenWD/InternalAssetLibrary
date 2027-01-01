using Avalonia.Threading;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{


    private void ShowTransientNotification(string chineseFormat, params object?[] arguments)
    {
        var message = UiLocalization.Format(chineseFormat, arguments);
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowTransientNotification(message));
            return;
        }

        InternalAssetLibrary.Client.Controls.ToastHost.Show(this, message);
    }
}
