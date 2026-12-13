using System.IO;

namespace LogExtractor.Services;

/// <summary>一条扫描排除记录（被跳过的目录或文件 + 排除原因）。</summary>
public sealed class ScanExclusion
{
    public string Path { get; init; } = string.Empty;

    /// <summary>是否为目录。</summary>
    public bool IsDirectory { get; init; }

    /// <summary>排除原因。</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>该目录下被一并跳过的 bfi*.log 数量（目录记录使用）。</summary>
    public int SkippedLogFiles { get; init; }

    public string KindText => IsDirectory ? "目录" : "文件";

    public string DisplayText => $"[{KindText}] {Path}";
}

/// <summary>
/// 一次扫描的范围快照：参与扫描的日志文件清单 + 排除清单 + 输出根目录重叠提示。
/// 扫描阶段统一走这里，保证检索、边界索引、自检三处口径一致，避免把工具自身输出（提取副本）当日志源。
/// </summary>
public sealed class ScanScope
{
    /// <summary>输出根目录落在日志扫描范围内时的标准警告文案。</summary>
    public const string OutputInsideWarning = LogScanScope.OutputInsideWarning;

    public string RootDirectory { get; init; } = string.Empty;

    public string OutputRootDirectory { get; init; } = string.Empty;

    /// <summary>输出根目录是否位于日志根目录之内（含与日志根目录完全相同）。</summary>
    public bool OutputRootInsideRoot { get; set; }

    /// <summary>输出根目录与日志根目录完全相同。</summary>
    public bool OutputRootEqualsRoot { get; set; }

    /// <summary>参与扫描的日志文件（bfi*.log，绝对路径，已排序）。</summary>
    public List<string> LogFiles { get; } = new();

    /// <summary>排除清单（目录优先，其次文件）。</summary>
    public List<ScanExclusion> Exclusions { get; } = new();

    /// <summary>扫描过程中的提示信息。</summary>
    public List<string> Notes { get; } = new();

    /// <summary>排除前递归发现的 bfi*.log 总数。</summary>
    public int DiscoveredLogFiles { get; set; }

    /// <summary>跳过的非日志文件数量（csv / md / 非 bfi 前缀 log 等）。</summary>
    public int SkippedNonLogFiles { get; set; }

    /// <summary>被排除的 bfi*.log 数量。</summary>
    public int ExcludedLogFiles => Math.Max(DiscoveredLogFiles - LogFiles.Count, 0);

    public int ExcludedDirectoryCount => Exclusions.Count(e => e.IsDirectory);

    public int ExcludedFileCount => Exclusions.Count(e => !e.IsDirectory);

    /// <summary>一句话摘要，用于状态栏。</summary>
    public string Summary => $"扫描 {LogFiles.Count} 个日志文件；排除 {ExcludedDirectoryCount} 个目录 / {ExcludedFileCount} 个文件";
}

/// <summary>
/// 扫描范围构建：递归枚举日志根目录下的 bfi*.log，同时跳过工具自身产物：
/// ① 目录名匹配 *_故障日志_* 的提取输出目录；② 位于日志根之内的输出根目录及其全部子目录；③ 索引类非日志文件。
/// 真实备份日志（如 2026-11-26\bfi-2026-11-26.0.log）不受影响。
/// </summary>
public static class LogScanScope
{
    /// <summary>输出根目录落在日志扫描范围内时的标准警告文案（界面、自检与扫描提示共用）。</summary>
    public const string OutputInsideWarning = "输出目录位于日志扫描范围内，虽已自动排除，仍建议改到其他位置";

    private const string ProductDirToken = "_故障日志_";

    /// <summary>构建扫描范围。outputRootDirectory 可为相对路径（以程序所在目录为基准）或空。</summary>
    public static ScanScope Build(string rootDirectory, string? outputRootDirectory)
    {
        var scope = new ScanScope
        {
            RootDirectory = NormalizePath(rootDirectory),
            OutputRootDirectory = NormalizePath(outputRootDirectory)
        };

        if (scope.RootDirectory.Length == 0 || !Directory.Exists(scope.RootDirectory))
        {
            if (scope.RootDirectory.Length > 0)
            {
                scope.Notes.Add($"日志目录不存在：{scope.RootDirectory}");
            }

            return scope;
        }

        string rootFull = scope.RootDirectory;
        string outputFull = scope.OutputRootDirectory;

        if (outputFull.Length > 0 && IsSameOrInside(outputFull, rootFull))
        {
            scope.OutputRootInsideRoot = true;
            if (IsSamePath(outputFull, rootFull))
            {
                scope.OutputRootEqualsRoot = true;
                scope.Notes.Add($"输出根目录与日志根目录相同，仅按目录命名规则排除 *{ProductDirToken}* 目录，建议把输出目录改到其他位置。");
            }
            else
            {
                scope.Notes.Add($"{OutputInsideWarning}（输出根目录：{outputFull}）");
            }
        }

        var pending = new Stack<string>();
        pending.Push(rootFull);

        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            List<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir).ToList();
            }
            catch (Exception ex)
            {
                scope.Notes.Add($"目录无法枚举，已跳过：{dir}（{ex.GetType().Name}）");
                continue;
            }

            entries.Sort(StringComparer.OrdinalIgnoreCase);

            foreach (string entry in entries)
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception)
                {
                    continue;
                }

                bool isDirectory = attributes.HasFlag(FileAttributes.Directory);

                if (!isDirectory)
                {
                    if (attributes.HasFlag(FileAttributes.System))
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(entry);
                    if (IsLogFileName(fileName))
                    {
                        scope.DiscoveredLogFiles++;
                        scope.LogFiles.Add(entry);
                    }
                    else
                    {
                        scope.SkippedNonLogFiles++;
                        if (IsToolArtifactFileName(fileName))
                        {
                            scope.Exclusions.Add(new ScanExclusion
                            {
                                Path = entry,
                                IsDirectory = false,
                                Reason = "非日志文件（提取索引 / 报表等工具产物），不参与日志扫描"
                            });
                        }
                    }

                    continue;
                }

                string? reason = ResolveDirectoryExclusion(entry, attributes, scope, outputFull);
                if (reason != null)
                {
                    ExcludeDirectory(scope, entry, reason);
                    continue;
                }

                pending.Push(entry);
            }
        }

        scope.LogFiles.Sort(StringComparer.OrdinalIgnoreCase);
        scope.Exclusions.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
            {
                return a.IsDirectory ? -1 : 1;
            }

            return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        });

        return scope;
    }

    /// <summary>输出根目录是否落在日志扫描范围内（纯路径判定，供界面在检索前预检）。</summary>
    public static bool IsOutputRootInScanRange(string rootDirectory, string? outputRootDirectory)
    {
        string rootFull = NormalizePath(rootDirectory);
        string outputFull = NormalizePath(outputRootDirectory);
        if (rootFull.Length == 0 || outputFull.Length == 0)
        {
            return false;
        }

        return IsSameOrInside(outputFull, rootFull);
    }

    /// <summary>规范化为绝对路径（支持相对路径与 %VAR%，以程序所在目录为基准）。</summary>
    public static string NormalizePath(string? path)
    {
        string text = (path ?? string.Empty).Trim().Trim('"');
        if (text.Length == 0)
        {
            return string.Empty;
        }

        text = Environment.ExpandEnvironmentVariables(text);
        try
        {
            if (!Path.IsPathRooted(text))
            {
                text = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, text));
            }
            else
            {
                text = Path.GetFullPath(text);
            }
        }
        catch (Exception)
        {
            return text;
        }

        if (text.Length <= 3)
        {
            return text;
        }

        return text.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>candidate 是否等于 parent 或位于 parent 之下（不区分大小写）。</summary>
    public static bool IsSameOrInside(string candidateFull, string parentFull)
    {
        string candidate = NormalizePath(candidateFull);
        string parent = NormalizePath(parentFull);
        if (candidate.Length == 0 || parent.Length == 0)
        {
            return false;
        }

        if (string.Equals(candidate, parent, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string prefix = parent.EndsWith(Path.DirectorySeparatorChar) || parent.EndsWith(Path.AltDirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;

        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSamePath(string left, string right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>日志文件名规则与原有枚举一致：bfi*.log。</summary>
    private static bool IsLogFileName(string fileName)
        => fileName.StartsWith("bfi", StringComparison.OrdinalIgnoreCase)
           && fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase);

    /// <summary>提取索引 / 报表等工具产物的文件名规则。</summary>
    private static bool IsToolArtifactFileName(string fileName)
        => fileName.StartsWith("extraction_index", StringComparison.OrdinalIgnoreCase)
           || fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveDirectoryExclusion(string dir, FileAttributes attributes, ScanScope scope, string outputFull)
    {
        string name = Path.GetFileName(dir);

        if (name.Contains(ProductDirToken, StringComparison.OrdinalIgnoreCase))
        {
            return $"工具自身提取输出目录（目录名匹配 *{ProductDirToken}*），不参与日志扫描";
        }

        if (outputFull.Length > 0 && !scope.OutputRootEqualsRoot)
        {
            if (IsSamePath(NormalizePath(dir), outputFull))
            {
                return "输出根目录位于日志扫描范围内，已整体排除（含其全部子目录）";
            }

            if (IsSameOrInside(dir, outputFull))
            {
                return "位于输出根目录内（工具产物目录），不参与日志扫描";
            }
        }

        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return "链接 / 挂载点目录，已跳过以避免循环扫描";
        }

        return null;
    }

    private static void ExcludeDirectory(ScanScope scope, string dir, string reason)
    {
        var logFiles = new List<string>();
        int nonLog = 0;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
            MatchCasing = MatchCasing.CaseInsensitive
        };

        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*", options))
            {
                if (IsLogFileName(Path.GetFileName(file)))
                {
                    logFiles.Add(file);
                }
                else
                {
                    nonLog++;
                }
            }
        }
        catch (Exception)
        {
            // 已排除目录的内部枚举失败不影响主流程
        }

        scope.DiscoveredLogFiles += logFiles.Count;
        scope.SkippedNonLogFiles += nonLog;

        scope.Exclusions.Add(new ScanExclusion
        {
            Path = dir,
            IsDirectory = true,
            Reason = reason,
            SkippedLogFiles = logFiles.Count
        });

        logFiles.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (string file in logFiles)
        {
            scope.Exclusions.Add(new ScanExclusion
            {
                Path = file,
                IsDirectory = false,
                Reason = "位于已排除目录内：" + reason
            });
        }
    }
}
