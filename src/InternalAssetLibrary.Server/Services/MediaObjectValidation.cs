using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using InternalAssetLibrary.Server.Data;
using InternalAssetLibrary.Server.Security;

namespace InternalAssetLibrary.Server.Services;

internal static class MediaObjectValidation
{
    // Read back the committed object, not a client-supplied duration or the previous source.
    public static async Task<double?> ValidateAsync(IObjectStore objects,string key,long size,string sha256,
        string category,IConfiguration config,CancellationToken cancellationToken,ILogger? logger=null)
    {
        var media=category is AssetCategories.Bgm or AssetCategories.SoundEffect or AssetCategories.Video;
        string? temporary=null;
        try
        {
            if(media)
            {
                var root=Path.GetFullPath(config["MediaValidation:TemporaryPath"] ?? Path.Combine(Path.GetTempPath(),"Ytwq.MediaValidation"));
                Directory.CreateDirectory(root);
                temporary=Path.Combine(root,Guid.NewGuid().ToString("N")+".media");
            }
            await using(var input=await objects.OpenReadAsync(key,cancellationToken)
                ?? throw Invalid("新文件不能读取，原素材未替换。"))
            await using(var output=temporary is null ? Stream.Null : new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer=new byte[65536];long bytes=0;
                while(true)
                {
                    var count=await input.ReadAsync(buffer,cancellationToken);if(count==0)break;
                    bytes+=count;if(bytes>size)throw Invalid("新对象长度不匹配，未提交。") ;
                    hash.AppendData(buffer,0,count);if(media)await output.WriteAsync(buffer.AsMemory(0,count),cancellationToken);
                }
                if(bytes!=size||!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256,StringComparison.OrdinalIgnoreCase))
                    throw Invalid("新对象读回校验失败，未提交。") ;
            }
            if(!media)return null;
            using var process=new Process{StartInfo=new ProcessStartInfo(config["MediaValidation:FfprobePath"]??"ffprobe")
                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true}};
            foreach(var arg in new[]{"-v","error","-protocol_whitelist","file,pipe","-show_entries","format=duration:stream=duration","-of","json",temporary!})process.StartInfo.ArgumentList.Add(arg);
            try{process.Start();}
            catch(System.ComponentModel.Win32Exception){throw new ApiException(503,"media_probe_unavailable","服务器无法启动FFprobe，未提交新文件。") ;}
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var stdout=process.StandardOutput.ReadToEndAsync(timeout.Token);var stderr=process.StandardError.ReadToEndAsync(timeout.Token);
            try{await process.WaitForExitAsync(timeout.Token);await stderr;}
            catch{if(!process.HasExited)process.Kill(entireProcessTree:true);throw;}
            if(process.ExitCode!=0)throw Invalid("新媒体无法解析，未提交。") ;
            using var json=JsonDocument.Parse(await stdout);
            var durations=new List<double>();
            void Add(JsonElement element)
            {
                if(element.TryGetProperty("duration",out var value)&&double.TryParse(value.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)&&n>0)durations.Add(n);
            }
            if(json.RootElement.TryGetProperty("format",out var format))Add(format);
            if(json.RootElement.TryGetProperty("streams",out var streams))foreach(var stream in streams.EnumerateArray())Add(stream);
            return durations.Count>0?durations.Max():throw Invalid("新媒体没有有效时长，未提交。") ;
        }
        finally
        {
            if(temporary is not null)try{File.Delete(temporary);}catch(Exception error){logger?.LogWarning(error,"Could not remove validation staging file {Path}",temporary);}
        }
    }
    private static ApiException Invalid(string text)=>new(400,"invalid_uploaded_media",text);
}
