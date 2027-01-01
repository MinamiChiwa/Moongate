namespace MabiTool.Host.Extensions;

/// <summary>
/// 开发模式的扩展从开发目录的副本运行，运行中不占住作者的文件，可以随时重新编译；目录内容变化并安静下来后回调一次，由运行时重启扩展。
/// </summary>
internal sealed class ExtensionDevelopmentDirectory : IDisposable
{
    private const string CopyPrefix = "run-";
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "obj", "node_modules" };
    private readonly FileSystemWatcher watcher;
    private readonly ITimer timer;

    public ExtensionDevelopmentDirectory(string path, TimeProvider time, Action changed)
    {
        Path = path;
        timer = time.CreateTimer(_ => changed(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        watcher = new(path) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        watcher.Changed += (_, _) => Touch();
        watcher.Created += (_, _) => Touch();
        watcher.Deleted += (_, _) => Touch();
        watcher.Renamed += (_, _) => Touch();
        watcher.Error += (_, _) => Touch();
        watcher.EnableRaisingEvents = true;
    }

    /// <summary>最后一次变化之后等这么久再重启：编译会连续写多个文件。</summary>
    internal static TimeSpan Quiet { get; set; } = TimeSpan.FromMilliseconds(800);

    public string Path { get; }

    private void Touch()
    {
        try { timer.Change(Quiet, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        watcher.Dispose();
        timer.Dispose();
    }

    /// <summary>
    /// 把开发目录复制到扩展的临时目录并返回副本；上次的副本顺带删除（仍被占用的留到下次）。
    /// 目录超过扩展包的文件数或大小上限时返回空，由调用方直接从原目录运行。
    /// </summary>
    public static string? Copy(string source, string temporary)
    {
        var files = new List<(string From, string Relative)>();
        long bytes = 0;
        var pending = new Stack<string>([source]);
        while (pending.TryPop(out var directory))
        {
            foreach (var child in Directory.EnumerateDirectories(directory))
                if (System.IO.Path.GetFileName(child) is var name && !name.StartsWith('.') && !Skipped.Contains(name) &&
                    !File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint)) pending.Push(child);
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                files.Add((file, System.IO.Path.GetRelativePath(source, file)));
                bytes += new FileInfo(file).Length;
                if (files.Count > ExtensionPackageInspector.MaximumEntries || bytes > ExtensionPackageInspector.MaximumExpandedBytes) return null;
            }
        }
        Directory.CreateDirectory(temporary);
        foreach (var old in Directory.EnumerateDirectories(temporary, CopyPrefix + "*"))
            try { Directory.Delete(old, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        var target = System.IO.Path.Combine(temporary, CopyPrefix + Guid.NewGuid().ToString("N"));
        foreach (var (from, relative) in files)
        {
            var to = System.IO.Path.Combine(target, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
            File.Copy(from, to);
        }
        return target;
    }
}
