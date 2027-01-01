#if ISOLATED_TEST_DISTRIBUTION
using System.Security.Cryptography;
using System.Text;

namespace InternalAssetLibrary.Core;

// Test profiles may live beside the EXE; recovery snapshots must stay outside that installation.
public static class IsolatedUpdateStorage
{
    public static string ProfileRoot(string installDirectory)
    {
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory)).ToUpperInvariant();
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..24];
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FengchenWD", "InternalAssetLibrary.R2TestUpdates", identity);
    }
}
#endif
