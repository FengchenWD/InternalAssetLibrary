using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using InternalAssetLibrary.Client.Core.Auth;

namespace InternalAssetLibrary.Client.Services;

// Test distribution only. Never calls Credential Manager or the production target prefix.
internal sealed class IsolatedPasswordStore(string directory) : IRememberedLoginPasswordStore
{
    public SessionTokenStorageScope StorageScope => SessionTokenStorageScope.OperatingSystemUserVault;
    private (string Path, byte[] Entropy) Key(Uri origin, Guid user)
    {
        if (!origin.IsLoopback || origin.Port != LocalTestProfile.Server.Port || user == Guid.Empty)
            throw new InvalidOperationException("测试凭据仅支持本机测试账号。");
        var context = Encoding.UTF8.GetBytes("YTWQ.Isolated.Password.v1|" + Path.GetFullPath(directory) + "|" + origin.GetLeftPart(UriPartial.Authority).ToLowerInvariant() + "|" + user.ToString("N"));
        return (Path.Combine(directory, Convert.ToHexString(SHA256.HashData(context)) + ".dpapi"), context);
    }
    public async ValueTask<string?> GetAsync(Uri origin, Guid user, CancellationToken token = default)
    {
        var key=Key(origin,user);if(!File.Exists(key.Path))return null;
        var plain=Transform(await File.ReadAllBytesAsync(key.Path,token),key.Entropy,false);
        try{return Encoding.UTF8.GetString(plain);}finally{CryptographicOperations.ZeroMemory(plain);}
    }
    public async ValueTask SaveAsync(Uri origin, Guid user, string password, CancellationToken token = default)
    {
        var key=Key(origin,user);var plain=Encoding.UTF8.GetBytes(password);
        byte[] encrypted;try{encrypted=Transform(plain,key.Entropy,true);}finally{CryptographicOperations.ZeroMemory(plain);}
        Directory.CreateDirectory(directory);var temp=key.Path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{await File.WriteAllBytesAsync(temp,encrypted,token);File.Move(temp,key.Path,true);}finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public ValueTask DeleteAsync(Uri origin, Guid user, CancellationToken token = default){token.ThrowIfCancellationRequested();var path=Key(origin,user).Path;if(File.Exists(path))File.Delete(path);return ValueTask.CompletedTask;}
    [StructLayout(LayoutKind.Sequential)] private struct Blob{public int Length;public IntPtr Data;}
    [DllImport("crypt32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CryptProtectData(ref Blob input,IntPtr description,ref Blob entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CryptUnprotectData(ref Blob input,IntPtr description,ref Blob entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    private static byte[] Transform(byte[] value,byte[] entropy,bool protect)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("隔离密码保存需要Windows DPAPI。");
        var a=new Blob{Length=value.Length,Data=Marshal.AllocHGlobal(value.Length)};var b=new Blob{Length=entropy.Length,Data=Marshal.AllocHGlobal(entropy.Length)};
        Blob result=default;
        try{Marshal.Copy(value,0,a.Data,a.Length);Marshal.Copy(entropy,0,b.Data,b.Length);var ok=protect?CryptProtectData(ref a,IntPtr.Zero,ref b,IntPtr.Zero,IntPtr.Zero,1,out result):CryptUnprotectData(ref a,IntPtr.Zero,ref b,IntPtr.Zero,IntPtr.Zero,1,out result);if(!ok)throw new CryptographicException("无法访问当前Windows用户的隔离加密凭据。");var output=new byte[result.Length];Marshal.Copy(result.Data,output,0,output.Length);return output;}
        finally{for(var i=0;i<a.Length;i++)Marshal.WriteByte(a.Data,i,0);Marshal.FreeHGlobal(a.Data);Marshal.FreeHGlobal(b.Data);if(result.Data!=IntPtr.Zero)LocalFree(result.Data);}
    }
}
