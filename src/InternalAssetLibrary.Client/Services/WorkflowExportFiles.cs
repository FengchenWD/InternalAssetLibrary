using System.Text.Json;

namespace InternalAssetLibrary.Client.Services;

internal static class WorkflowExportFiles
{
    private const string Marker=".ytwq-export.json";
    public static bool IsOwnedExport(string root,string output)
    {
        try
        {
            var directory=Path.GetDirectoryName(Path.GetFullPath(output))!;
            if(!string.Equals(Path.GetDirectoryName(directory),Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)||
                !Guid.TryParseExact(Path.GetFileName(directory),"N",out _))return false;
            var record=JsonSerializer.Deserialize<ExportRecord>(File.ReadAllText(Path.Combine(directory,Marker)));
            return record?.FileName==Path.GetFileName(output)&&File.Exists(output);
        }
        catch{return false;}
    }
    public static string CreateDirectory(string root,string fileName)
    {
        if(fileName!=Path.GetFileName(fileName)||string.IsNullOrWhiteSpace(fileName))throw new InvalidDataException("无效的导出文件名。");
        var directory=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,Marker),JsonSerializer.Serialize(new ExportRecord(fileName,DateTimeOffset.UtcNow)));
        return directory;
    }
    public static bool TryCleanup(string root,string output)
    {
        try
        {
            var directory=Path.GetDirectoryName(Path.GetFullPath(output))!;
            var rootPath=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            if(!string.Equals(Path.GetDirectoryName(directory),rootPath,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)||
               !Guid.TryParseExact(Path.GetFileName(directory),"N",out _))throw new InvalidDataException("拒绝清理非本任务导出目录。");
            for(var current=new DirectoryInfo(directory);current is not null;current=current.Parent)
                if((current.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("拒绝清理链接目录。");
            var marker=Path.Combine(directory,Marker);
            var record=JsonSerializer.Deserialize<ExportRecord>(File.ReadAllText(marker))??throw new InvalidDataException("缺少导出归属记录。");
            if(record.FileName!=Path.GetFileName(output))throw new InvalidDataException("导出归属不匹配。");
            File.Delete(output); // exact known output only; never recursive or wildcard deletion
            if(Directory.EnumerateFileSystemEntries(directory).All(path=>Path.GetFileName(path)==Marker))
            {File.Delete(marker);Directory.Delete(directory,recursive:false);}
            return true;
        }
        catch(Exception error){ClientDiagnostics.WriteException("workflow-export-cleanup",error,isFatal:false);return false;}
    }
    private sealed record ExportRecord(string FileName,DateTimeOffset CreatedAt);
}
