using Avalonia.Platform.Storage;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Infrastructure;

/// <summary>
/// 把导出内容写到用户在保存对话框里选定的位置（诊断页的排查包与启动记录、表格的导出 CSV 共用）。
/// 本机路径先在同一文件夹写临时文件并刷新到磁盘，再改名为目标文件；任一步失败都删除临时文件后把原异常抛给调用方，
/// 已有的同名文件在改名前保持原样，所选位置不会留下写了一半的文件。非本机位置写入失败时删除已建的文件。
/// 失败原因的界面文字见 <see cref="CodeText.SaveError"/>。
/// </summary>
public static class ExportFileWriter
{
    /// <summary>弹出系统保存对话框并写出文件；返回保存后的文件名，用户取消时为空。文件类型按建议文件名的扩展名。</summary>
    public static async Task<string?> SaveWithPickerAsync(IStorageProvider? storage, string suggestedName, byte[] content)
    {
        if (storage is not { CanSave: true }) throw new InvalidOperationException("没有可用的保存对话框");
        var (type, extension) = FileType(suggestedName);
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [type]
        });
        if (file is null) return null;
        await WriteAsync(file, content);
        return file.Name;
    }

    public static async Task WriteAsync(IStorageFile file, byte[] content)
    {
        if (file.TryGetLocalPath() is { } path)
        {
            await WriteAsync(path, content);
            return;
        }
        try
        {
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await stream.WriteAsync(content);
        }
        catch
        {
            try { await file.DeleteAsync(); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) { }
            throw;
        }
    }

    public static async Task WriteAsync(string path, byte[] content)
    {
        var target = Path.GetFullPath(path);
        var temporary = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(content);
                await stream.FlushAsync();
                stream.Flush(true);
            }
            File.Move(temporary, target, true);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    // 保存对话框的文件类型与默认扩展名：排查包是 gzip 压缩的 JSON（.json.gz），启动记录是文本，表格是 CSV。
    private static (FilePickerFileType Type, string Extension) FileType(string name) =>
        name.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase)
            ? (new FilePickerFileType(UiText.Pick("gzip 压缩的 JSON", "gzip 壓縮的 JSON")) { Patterns = ["*.json.gz"] }, "gz")
        : name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            ? (new FilePickerFileType(UiText.Pick("文本文件", "文字檔")) { Patterns = ["*.txt"] }, "txt")
        : name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
            ? (new FilePickerFileType("CSV") { Patterns = ["*.csv"] }, "csv")
            : (new FilePickerFileType("JSON") { Patterns = ["*.json"] }, "json");
}
