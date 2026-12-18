using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>一个解压出的文件。</summary>
public sealed class ExtractedFile
{
    public string FullPath { get; init; } = string.Empty;

    public string RelativePath { get; init; } = string.Empty;

    public string FileName { get; init; } = string.Empty;

    public long Bytes { get; init; }

    /// <summary>是否以 .log（不区分大小写）结尾，只有 .log 参与补采。</summary>
    public bool IsLog => FileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
}

/// <summary>解压结果。</summary>
public sealed class ExtractResult
{
    /// <summary>本次使用的解压根目录（程序目录下的 extract 目录）。</summary>
    public string ExtractRoot { get; init; } = string.Empty;

    /// <summary>本次实际使用的解压子目录（带时间戳，防覆盖）。</summary>
    public string ExtractDir { get; init; } = string.Empty;

    public string ArchivePath { get; init; } = string.Empty;

    public string ArchiveFileName { get; init; } = string.Empty;

    public List<ExtractedFile> Files { get; init; } = new();

    public List<string> Messages { get; init; } = new();

    public IEnumerable<ExtractedFile> LogFiles => Files.Where(f => f.IsLog);
}

/// <summary>
/// 压缩包解压器：仅支持 zip / tar.gz / tgz / gz。
/// 解压产物一律落在程序自身内部的固定临时目录「&lt;程序目录&gt;\.extract\&lt;压缩包名_时间戳&gt;」，
/// 位置由程序内部决定、不是配置项；绝不写入日志源目录，也绝不写入 logs / output 等兄弟目录。
/// </summary>
public static class ArchiveExtractor
{
    /// <summary>支持的文件选择框过滤串。</summary>
    public const string DialogFilter =
        "压缩包 (*.zip;*.tar.gz;*.tgz;*.gz)|*.zip;*.tar.gz;*.tgz;*.gz|ZIP 包 (*.zip)|*.zip|TAR.GZ / TGZ (*.tar.gz;*.tgz)|*.tar.gz;*.tgz|GZip 单文件 (*.gz)|*.gz|所有文件 (*.*)|*.*";

    /// <summary>
    /// 程序内部固定解压目录名：解压产物只落在这里，不作为配置项对外暴露，用户无需关心。
    /// </summary>
    public const string ExtractDirectoryName = ".extract";

    /// <summary>禁止解压写入的目录前缀（保护生产日志目录）。</summary>
    private static readonly string[] ForbiddenRoots = { @"D:\PMIWork" };

    /// <summary>判断路径是否为受支持的压缩包格式。</summary>
    public static bool IsSupported(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return GetFormat(path) != ArchiveFormat.Unsupported;
    }

    /// <summary>判断给定文件名的格式类型。</summary>
    public static ArchiveFormat GetFormat(string path)
    {
        string name = Path.GetFileName(path ?? string.Empty);
        if (name.Length == 0)
        {
            return ArchiveFormat.Unsupported;
        }

        if (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            return ArchiveFormat.TarGz;
        }

        if (name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
        {
            return ArchiveFormat.TarGz;
        }

        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return ArchiveFormat.Zip;
        }

        if (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            return ArchiveFormat.GZip;
        }

        return ArchiveFormat.Unsupported;
    }

    /// <summary>
    /// 解析程序内部固定解压根目录：&lt;程序目录&gt;\.extract。
    /// 不接受任何外部 / 配置输入，仅做程序目录范围校验与受保护路径校验。
    /// </summary>
    public static string ResolveExtractRoot()
    {
        string baseDir = Path.GetFullPath(AppContext.BaseDirectory);
        string root = Path.GetFullPath(Path.Combine(baseDir, ExtractDirectoryName));

        if (root.TrimEnd('\\', '/').Equals(baseDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            || !IsUnderDirectory(root, baseDir))
        {
            throw new InvalidOperationException("内部解压目录解析异常（必须位于程序目录内）：" + root);
        }

        foreach (string forbidden in ForbiddenRoots)
        {
            if (IsUnderDirectory(root, Path.GetFullPath(forbidden)))
            {
                throw new InvalidOperationException(
                    $"内部解压目录「{root}」位于受保护路径 {forbidden} 下，已停止。");
            }
        }

        return root;
    }

    /// <summary>是否位于指定目录之下（含等于）。</summary>
    public static bool IsUnderDirectory(string candidate, string directory)
    {
        string a = Path.GetFullPath(candidate).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string b = Path.GetFullPath(directory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 解压压缩包到「extractRoot/压缩包名_时间戳」子目录，返回解压出的文件清单。
    /// 只读取源压缩包，绝不修改、移动、删除源目录内任何文件。
    /// </summary>
    public static async Task<ExtractResult> ExtractAsync(
        string archivePath,
        string extractRoot,
        IProgress<string>? progress,
        CancellationToken token)
    {
        string fullArchive = Path.GetFullPath(archivePath);
        if (!File.Exists(fullArchive))
        {
            throw new FileNotFoundException("压缩包不存在：" + fullArchive, fullArchive);
        }

        ArchiveFormat format = GetFormat(fullArchive);
        if (format == ArchiveFormat.Unsupported)
        {
            throw new NotSupportedException(
                "不支持的压缩格式：" + Path.GetFileName(fullArchive) + "（仅支持 zip / tar.gz / tgz / gz）");
        }

        foreach (string forbidden in ForbiddenRoots)
        {
            if (IsUnderDirectory(extractRoot, Path.GetFullPath(forbidden)))
            {
                throw new InvalidOperationException(
                    $"解压目录「{extractRoot}」位于受保护路径 {forbidden} 下，已停止。");
            }
        }

        Directory.CreateDirectory(extractRoot);

        string archiveFileName = Path.GetFileName(fullArchive);
        string baseName = StripArchiveExtension(archiveFileName);
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string dir = Path.Combine(extractRoot, $"{SanitizeName(baseName)}_{stamp}");
        int suffix = 2;
        while (Directory.Exists(dir))
        {
            dir = Path.Combine(extractRoot, $"{SanitizeName(baseName)}_{stamp}_{suffix}");
            suffix++;
        }

        Directory.CreateDirectory(dir);
        var messages = new List<string>
        {
            $"解压目标目录：{dir}"
        };

        progress?.Report("正在解压…");

        switch (format)
        {
            case ArchiveFormat.Zip:
                await Task.Run(() => ZipFile.ExtractToDirectory(fullArchive, dir, overwriteFiles: false), token)
                    .ConfigureAwait(false);
                break;

            case ArchiveFormat.TarGz:
                await Task.Run(() => TarFile.ExtractToDirectory(fullArchive, dir, overwriteFiles: false), token)
                    .ConfigureAwait(false);
                break;

            case ArchiveFormat.GZip:
            {
                string inner = StripGZipExtension(Path.GetFileName(fullArchive));
                string target = Path.Combine(dir, SanitizeName(inner));
                await using (FileStream input = File.OpenRead(fullArchive))
                await using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                await using (FileStream output = File.Create(target))
                {
                    await gzip.CopyToAsync(output, 81920, token).ConfigureAwait(false);
                }

                messages.Add($"gzip 单文件已解出：{Path.GetFileName(target)}");
                break;
            }
        }

        token.ThrowIfCancellationRequested();

        var files = new List<ExtractedFile>();
        foreach (string path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(path);
            files.Add(new ExtractedFile
            {
                FullPath = path,
                RelativePath = Path.GetRelativePath(dir, path),
                FileName = info.Name,
                Bytes = info.Length
            });
        }

        files.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        messages.Add($"解压完成：共 {files.Count} 个文件，其中 .log {files.Count(f => f.IsLog)} 个");

        return new ExtractResult
        {
            ExtractRoot = extractRoot,
            ExtractDir = dir,
            ArchivePath = fullArchive,
            ArchiveFileName = archiveFileName,
            Files = files,
            Messages = messages
        };
    }

    /// <summary>判断文件名是否为 .log（不区分大小写）。</summary>
    public static bool IsLogFileName(string? name)
        => !string.IsNullOrWhiteSpace(name)
           && name.EndsWith(".log", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 把单个 .gz 文件解压成同名去 .gz 的文件（压缩包内嵌 .log.gz 时使用）。
    /// 只读取 gzPath，写入 targetDirectory，返回解压后的绝对路径；同名文件已存在时自动加序号。
    /// </summary>
    public static async Task<string> InflateGZipFileAsync(string gzPath, string targetDirectory, CancellationToken token)
    {
        string fullGz = Path.GetFullPath(gzPath);
        if (!File.Exists(fullGz))
        {
            throw new FileNotFoundException("gz 文件不存在：" + fullGz, fullGz);
        }

        string targetDir = Path.GetFullPath(targetDirectory);
        Directory.CreateDirectory(targetDir);

        string inner = SanitizeName(StripGZipExtension(Path.GetFileName(fullGz)));
        string target = Path.Combine(targetDir, inner);
        int suffix = 2;
        while (File.Exists(target))
        {
            target = Path.Combine(targetDir, $"{Path.GetFileNameWithoutExtension(inner)}_{suffix}{Path.GetExtension(inner)}");
            suffix++;
        }

        await using (FileStream input = File.OpenRead(fullGz))
        await using (var gzip = new GZipStream(input, CompressionMode.Decompress))
        await using (FileStream output = File.Create(target))
        {
            await gzip.CopyToAsync(output, 81920, token).ConfigureAwait(false);
        }

        return target;
    }

    /// <summary>去掉压缩包扩展名，得到基础名（xxx.tar.gz → xxx）。</summary>
    public static string StripArchiveExtension(string fileName)
    {
        string name = fileName ?? string.Empty;
        foreach (string ext in new[] { ".tar.gz", ".tgz", ".zip", ".gz" })
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return name.Substring(0, name.Length - ext.Length);
            }
        }

        return Path.GetFileNameWithoutExtension(name);
    }

    private static string StripGZipExtension(string fileName)
    {
        if (fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            string inner = fileName.Substring(0, fileName.Length - 3);
            return inner.Length == 0 ? fileName + ".out" : inner;
        }

        return fileName + ".out";
    }

    private static string SanitizeName(string name)
    {
        string value = (name ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return "archive";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new System.Text.StringBuilder(value.Length);
        foreach (char c in value)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        string result = sb.ToString().Trim();
        return result.Length == 0 ? "archive" : result;
    }
}

/// <summary>压缩包格式。</summary>
public enum ArchiveFormat
{
    Unsupported = 0,
    Zip = 1,
    TarGz = 2,
    GZip = 3
}
