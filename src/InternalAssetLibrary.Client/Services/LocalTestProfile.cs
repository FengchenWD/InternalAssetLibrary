using InternalAssetLibrary.Client.Core.Auth;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Settings;

namespace InternalAssetLibrary.Client.Services;

// Only the explicitly built test distribution uses a separate profile and loopback-only transport.
internal static class LocalTestProfile
{
#if ISOLATED_TEST_DISTRIBUTION
    public static bool Enabled => true;
#else
    public static bool Enabled => false;
#endif
    public static Uri Server => new("http://127.0.0.1:53803/");
    public static bool Allows(Uri uri) => !Enabled || uri.IsLoopback && uri.Port == Server.Port;
    public static HttpClient CreateHttpClient() => new(Enabled ? new TestHttpHandler() : new HttpClientHandler()) { Timeout = TimeSpan.FromMinutes(30) };
    private sealed class TestHttpHandler : HttpClientHandler
    {
        public TestHttpHandler() { AllowAutoRedirect = false; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri is null || !Allows(request.RequestUri))
                throw new InvalidOperationException("隔离测试发行仅允许连接本机 53803 服务，不连接生产或 COS。");
            return base.SendAsync(request, token);
        }
    }
    public static ISessionTokenStore CreateTokenStore()
    {
        if (!Enabled) return SessionTokenStoreFactory.CreateDefault();
        return new IsolatedSessionTokenStore(AppPaths.RootDirectory);
    }
    public static IRememberedLoginPasswordStore CreatePasswordStore() => Enabled ? new IsolatedPasswordStore(Path.Combine(AppPaths.RootDirectory, "remembered-passwords")) : new RememberedLoginPasswordStore();
    public static async Task PrepareAsync()
    {
        if (!Enabled) return;
        Directory.CreateDirectory(AppPaths.RootDirectory);
        if (!File.Exists(AppPaths.SettingsFile))
            await new JsonClientSettingsStore(AppPaths.SettingsFile).SaveAsync(new ClientSettings
            {
                Theme = ThemePreference.Dark, FollowSystemAccent = false, SingleClickPreviewEnabled = true,
                ServerAddress = Server.AbsoluteUri, PersistentDownloadDirectory = Path.Combine(AppPaths.RootDirectory, "downloads"),
                AskOnClose = false, CloseAction = ApplicationCloseAction.ExitApplication, ReduceMotion = true
            });
        var media = Path.Combine(AppContext.BaseDirectory, "test-media");
        if (!File.Exists(AppPaths.CatalogFile) && Directory.Exists(media))
        {
            using var store = new JsonLocalAssetCatalogStore(AppPaths.CatalogFile);
            using var index = new LocalAssetIndexService(store);
            await index.IndexFolderAsync(media, false);
        }
    }
}
